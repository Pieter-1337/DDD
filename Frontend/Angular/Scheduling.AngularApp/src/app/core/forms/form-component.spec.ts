import { ChangeDetectionStrategy, Component, inject, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { ConfirmationService, MessageService } from 'primeng/api';
import { Observable, Subject, of } from 'rxjs';
import { apiErrorMessages, failedCommandMessages } from '@core/services/api-error';
import { Notifier } from '@core/services/notifier';
import { badRequest } from '@core/testing/http-errors';
import { FormComponent } from './form-component';
import { FormSource } from './form-source';
import { unsavedChangesGuard } from './unsaved-changes';

interface Thing {
  name: string;
  tags: string[];
  on: Date | null;
}

const load = vi.fn<() => Observable<Thing>>();
const save = vi.fn<(payload: Thing) => Observable<unknown>>();
const key = signal('a');

@Component({
  selector: 'app-thing-form',
  imports: [ReactiveFormsModule],
  template: `<form [formGroup]="form"><input formControlName="name" [class.bad]="invalid(form.controls.name)" /></form>`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
class ThingForm extends FormComponent<Thing> {
  private fb = inject(FormBuilder);
  readonly form = this.fb.nonNullable.group({
    name: ['', Validators.required],
    tags: this.fb.nonNullable.control<string[]>([]),
    on: this.fb.control<Date | null>(null),
  });
  readonly source: FormSource<Thing, Thing> = { key, load: () => load(), save: (p) => save(p) };
  readonly savedMessage = 'Opgeslagen.';
  extraCheck: string[] = [];

  protected override validateBeforeSave(): string[] {
    return this.extraCheck;
  }

  // Expose protected state to the test.
  state() {
    return { loading: this.loading(), errors: this.errors(), isSubmitting: this.isSubmitting() };
  }
}

function duplicateNameMessages(): string[] {
  let messages: string[] = [];
  badRequest('ERR_DUPLICATE_NAME').subscribe({ error: (e: unknown) => (messages = apiErrorMessages(e)) });
  return messages;
}

describe('FormComponent', () => {
  let confirmation: { confirm: ReturnType<typeof vi.fn> };

  async function create() {
    const fixture = TestBed.createComponent(ThingForm);
    await fixture.whenStable();
    return { fixture, cmp: fixture.componentInstance, el: fixture.nativeElement as HTMLElement };
  }

  beforeEach(() => {
    key.set('a');
    load.mockReset().mockReturnValue(of({ name: 'Pizza', tags: ['snel'], on: null }));
    save.mockReset().mockReturnValue(of({ success: true, message: 'ok' }));
    confirmation = { confirm: vi.fn() };
    TestBed.configureTestingModule({
      imports: [ThingForm],
      providers: [provideZonelessChangeDetection(), MessageService, Notifier, { provide: ConfirmationService, useValue: confirmation }],
    });
  });

  it('loads through the source on init and fills the form', async () => {
    const { cmp } = await create();
    expect(load).toHaveBeenCalledTimes(1);
    expect(cmp.form.getRawValue()).toEqual({ name: 'Pizza', tags: ['snel'], on: null });
    expect(cmp.state().loading).toBe(false);
    expect(cmp.hasUnsavedChanges()).toBe(false);
  });

  it('shows the load error through apiErrorMessages', async () => {
    load.mockReturnValue(badRequest('ERR_DUPLICATE_NAME'));
    const { cmp } = await create();
    expect(cmp.state().errors).toEqual(duplicateNameMessages());
    expect(cmp.state().loading).toBe(false);
  });

  it('loads again when the source key changes', async () => {
    const { fixture, cmp } = await create();
    load.mockReturnValue(of({ name: 'Pasta', tags: [], on: null }));
    key.set('b');
    await fixture.whenStable();
    expect(load).toHaveBeenCalledTimes(2);
    expect(cmp.form.controls.name.value).toBe('Pasta');
  });

  it('saves the raw value with every string trimmed and dates untouched, then reloads', async () => {
    const { cmp } = await create();
    const on = new Date(2026, 11, 24);
    cmp.form.setValue({ name: '  Lasagne ', tags: [' oven ', 'snel'], on });
    cmp.submit();
    expect(save).toHaveBeenCalledWith({ name: 'Lasagne', tags: ['oven', 'snel'], on });
    expect(save.mock.calls[0][0].on).toBeInstanceOf(Date);
    expect(load).toHaveBeenCalledTimes(2);
  });

  it('does not save an invalid form and shows the control error', async () => {
    const { fixture, cmp, el } = await create();
    cmp.form.controls.name.setValue('');
    cmp.submit();
    await fixture.whenStable();
    expect(save).not.toHaveBeenCalled();
    expect(el.querySelector('input')?.classList).toContain('bad');
  });

  it('shows the messages of validateBeforeSave and does not save', async () => {
    const { cmp } = await create();
    cmp.extraCheck = ['Minstens één tag.'];
    cmp.submit();
    expect(save).not.toHaveBeenCalled();
    expect(cmp.state().errors).toEqual(['Minstens één tag.']);
  });

  it('treats a command result with success false as a failure', async () => {
    save.mockReturnValue(of({ success: false, message: 'nope' }));
    const { cmp } = await create();
    cmp.submit();
    expect(cmp.state().errors).toEqual(failedCommandMessages({ success: false, message: 'nope' }));
    expect(load).toHaveBeenCalledTimes(1);
  });

  it('shows API save errors through apiErrorMessages and keeps the edits', async () => {
    save.mockReturnValue(badRequest('ERR_DUPLICATE_NAME'));
    const { cmp } = await create();
    cmp.form.controls.name.setValue('Pizza 2');
    cmp.submit();
    expect(cmp.state().errors).toEqual(duplicateNameMessages());
    expect(cmp.state().isSubmitting).toBe(false);
    expect(cmp.hasUnsavedChanges()).toBe(true);
  });

  it('blocks submit when the load for a new key failed, so the previous entity cannot be saved under it', async () => {
    const { fixture, cmp } = await create();
    load.mockReturnValue(badRequest('ERR_NOT_FOUND'));
    key.set('b');
    await fixture.whenStable();
    expect(cmp.form.controls.name.value).toBe('Pizza');
    cmp.submit();
    expect(save).not.toHaveBeenCalled();
  });

  it('ignores a save response that arrives after the component is destroyed', async () => {
    const response = new Subject<unknown>();
    save.mockReturnValue(response);
    const { fixture, cmp } = await create();
    cmp.submit();
    fixture.destroy();
    response.next({ success: true, message: 'ok' });
    expect(load).toHaveBeenCalledTimes(1);
  });

  it('drops a save still running for the previous key when the key changes', async () => {
    const response = new Subject<unknown>();
    save.mockReturnValue(response);
    const { fixture, cmp } = await create();
    cmp.submit();
    load.mockReturnValue(of({ name: 'Pasta', tags: [], on: null }));
    key.set('b');
    await fixture.whenStable();
    cmp.form.controls.name.setValue('Pasta al forno');
    response.next({ success: true, message: 'ok' });
    expect(cmp.form.controls.name.value).toBe('Pasta al forno');
    expect(cmp.hasUnsavedChanges()).toBe(true);
    expect(cmp.state().isSubmitting).toBe(false);
  });

  it('has no unsaved changes after a save whose reload fails', async () => {
    const { cmp } = await create();
    cmp.form.controls.name.setValue('Pasta');
    load.mockReturnValue(badRequest('ERR_NOT_FOUND'));
    cmp.submit();
    expect(cmp.hasUnsavedChanges()).toBe(false);
  });

  it('counts a change undone by hand as no change', async () => {
    const { cmp } = await create();
    cmp.form.controls.name.setValue('Pasta');
    expect(cmp.hasUnsavedChanges()).toBe(true);
    cmp.form.controls.name.setValue('Pizza');
    expect(cmp.hasUnsavedChanges()).toBe(false);
  });

  it('lets the leave guard pass without asking when nothing changed', async () => {
    const { cmp } = await create();
    const allowed = await TestBed.runInInjectionContext(() => unsavedChangesGuard(cmp, null!, null!, null!));
    expect(allowed).toBe(true);
    expect(confirmation.confirm).not.toHaveBeenCalled();
  });

  it('makes the leave guard ask, and stay when the user cancels', async () => {
    const { cmp } = await create();
    cmp.form.controls.name.setValue('Pasta');
    const allowed = TestBed.runInInjectionContext(() => unsavedChangesGuard(cmp, null!, null!, null!)) as Promise<boolean>;
    expect(confirmation.confirm).toHaveBeenCalledTimes(1);
    confirmation.confirm.mock.calls[0][0].reject();
    expect(await allowed).toBe(false);
  });
});
