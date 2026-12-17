import { Directive, output } from '@angular/core';
import { FormComponent } from './form-component';

/**
 * A FormComponent shown in a dialog over a list: after saving it tells the parent (`saved`), which closes
 * the dialog and reloads its list, instead of reloading the form itself. `closed` is cancel.
 */
@Directive()
export abstract class DialogFormComponent<TModel, TPayload = TModel> extends FormComponent<TModel, TPayload> {
  readonly saved = output<void>();
  readonly closed = output<void>();

  protected override afterSave(): void {
    this.markSaved();
    this.notifier.success(this.savedMessage);
    this.saved.emit();
  }
}
