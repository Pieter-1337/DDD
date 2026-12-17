import { ChangeDetectionStrategy, Component, input } from '@angular/core';

@Component({
  selector: 'app-form-errors',
  template: `
    @if (messages().length > 0) {
      <div role="alert">
        <ul class="flex flex-col gap-1 rounded-xl border border-red-200 bg-red-50 p-3 text-sm text-red-700">
          @for (message of messages(); track message) {
            <li>{{ message }}</li>
          }
        </ul>
      </div>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class FormErrors {
  readonly messages = input<string[]>([]);
}
