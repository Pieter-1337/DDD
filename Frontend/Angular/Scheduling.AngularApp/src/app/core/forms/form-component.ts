import { DestroyRef, Directive, Injector, OnInit, Signal, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable, toSignal } from '@angular/core/rxjs-interop';
import { AbstractControl, ControlEvent } from '@angular/forms';
import { ConfirmationService } from 'primeng/api';
import { Subscription } from 'rxjs';
import { apiErrorMessages, failedCommandMessages } from '@core/services/api-error';
import { Notifier } from '@core/services/notifier';
import { DISCARD_CHANGES, confirmDanger } from './confirm';
import { FormSource } from './form-source';
import { UnsavedChanges } from './unsaved-changes';

/**
 * Base for every component that edits one form. A subclass declares `form`, `source` and `savedMessage`;
 * the base loads through the source, fills the form, validates, saves, shows API errors (apiErrorMessages) and
 * tracks unsaved changes by value. Override a hook only where a form differs from the default:
 *
 * - `fill(model)`: default `form.reset(model)`. Override for FormArrays (reset adds no rows) and lookups.
 * - `toPayload()`: default the raw form value with every string trimmed.
 * - `validateBeforeSave()`: checks the validators cannot express; the messages are shown as errors.
 * - `afterSave(result)`: default a success toast and a reload, so server state (new ids) is shown.
 *
 * One form per component: a screen with two forms is two components.
 */
@Directive()
export abstract class FormComponent<TModel, TPayload = TModel> extends UnsavedChanges implements OnInit {
  protected readonly notifier = inject(Notifier);
  private readonly confirmation = inject(ConfirmationService);
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);

  protected abstract readonly form: AbstractControl;
  protected abstract readonly source: FormSource<TModel, TPayload>;
  protected abstract readonly savedMessage: string;

  /** True until the first load finished, and again when the source key changes. A reload after saving keeps the form on screen. */
  protected readonly loading = signal(true);
  protected readonly isSubmitting = signal(false);
  protected readonly errors = signal<string[]>([]);

  private events?: Signal<ControlEvent | null>;
  private savedValue?: string;
  /** False while the current source key has not loaded: the form may still hold the previous entity. */
  private loaded = false;
  private loadSubscription?: Subscription;
  private saveSubscription?: Subscription;

  constructor() {
    super();
    // A response that arrives after the component is gone must not fill, toast or navigate.
    this.destroyRef.onDestroy(() => {
      this.loadSubscription?.unsubscribe();
      this.saveSubscription?.unsubscribe();
    });
  }

  // Subclass fields (form, source) exist only after the constructors ran, so the setup waits for ngOnInit.
  // A subclass that needs its own ngOnInit must call super.ngOnInit().
  ngOnInit(): void {
    this.events = toSignal(this.form.events, { initialValue: null, injector: this.injector });
    const key = this.source.key;
    if (key) {
      toObservable(key, { injector: this.injector })
        .pipe(takeUntilDestroyed(this.destroyRef))
        .subscribe(() => this.reload(true));
    } else {
      this.reload(true);
    }
  }

  submit(): void {
    if (!this.loaded) {
      return;
    }
    this.errors.set([]);
    const problems = this.validateBeforeSave();
    if (this.form.invalid || problems.length > 0) {
      this.form.markAllAsTouched();
      this.errors.set(problems);
      return;
    }
    this.isSubmitting.set(true);
    this.saveSubscription = this.source.save(this.toPayload()).subscribe({
      next: (result) => {
        this.isSubmitting.set(false);
        if (isFailedCommand(result)) {
          this.errors.set(failedCommandMessages(result));
          return;
        }
        this.afterSave(result);
      },
      error: (error: unknown) => {
        this.isSubmitting.set(false);
        this.errors.set(apiErrorMessages(error));
      },
    });
  }

  hasUnsavedChanges(): boolean {
    return this.savedValue !== undefined && this.serialize() !== this.savedValue;
  }

  confirmLeave(proceed: () => void, stay?: () => void): void {
    if (!this.hasUnsavedChanges()) {
      proceed();
      return;
    }
    confirmDanger(this.confirmation, DISCARD_CHANGES, proceed, stay);
  }

  /** Whether to show a control's validation error: invalid and touched or edited. Reactive under OnPush. */
  protected invalid(control: AbstractControl): boolean {
    this.trackForm();
    return control.invalid && (control.touched || control.dirty);
  }

  /** Read this in a template-bound method that depends on form values, so OnPush re-runs it on every change. */
  protected trackForm(): void {
    this.events?.();
  }

  protected fill(model: TModel): void {
    this.form.reset(model ?? undefined);
  }

  protected toPayload(): TPayload {
    return trimStrings(this.form.getRawValue()) as TPayload;
  }

  protected validateBeforeSave(): string[] {
    return [];
  }

  // Mark saved first: the leave guard must not ask while the reload runs, or when it fails.
  protected afterSave(_result: unknown): void {
    this.markSaved();
    this.notifier.success(this.savedMessage);
    this.reload();
  }

  /** Load from the source and fill the form; the filled value becomes the saved state. `submit()` is blocked until a load succeeded. */
  protected reload(showLoading = false): void {
    this.loadSubscription?.unsubscribe();
    if (showLoading) {
      // A new key: a save still running for the previous entity must not mark or reload the new one.
      this.saveSubscription?.unsubscribe();
      this.isSubmitting.set(false);
      this.loading.set(true);
      this.errors.set([]);
      this.loaded = false;
    }
    this.loadSubscription = this.source.load().subscribe({
      next: (model) => {
        this.fill(model);
        this.markSaved();
        this.loaded = true;
        this.loading.set(false);
      },
      error: (error: unknown) => {
        this.loading.set(false);
        this.errors.set(apiErrorMessages(error));
      },
    });
  }

  /** The current value counts as saved: no unsaved changes until it differs again. */
  protected markSaved(): void {
    this.form.markAsPristine();
    this.savedValue = this.serialize();
  }

  private serialize(): string {
    return JSON.stringify(this.form.getRawValue());
  }
}

function isFailedCommand(result: unknown): boolean {
  return typeof result === 'object' && result !== null && (result as { success?: unknown }).success === false;
}

function trimStrings(value: unknown): unknown {
  if (typeof value === 'string') {
    return value.trim();
  }
  if (Array.isArray(value)) {
    return value.map(trimStrings);
  }
  // Only plain objects: a Date (or any other class instance) passes through untouched.
  if (value !== null && typeof value === 'object' && [Object.prototype, null].includes(Object.getPrototypeOf(value))) {
    return Object.fromEntries(Object.entries(value).map(([k, v]) => [k, trimStrings(v)]));
  }
  return value;
}
