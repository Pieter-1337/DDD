import { ChangeDetectionStrategy, Component, inject, input, output } from '@angular/core';
import { DialogModule } from 'primeng/dialog';
import { ViewportService } from '@core/services/viewport';

/** The dialog frame for a DialogFormComponent: bottom sheet on mobile, centred on desktop. Open while rendered. */
@Component({
  selector: 'app-form-dialog',
  imports: [DialogModule],
  template: `
    <p-dialog
      [header]="header()"
      [modal]="true"
      [dismissableMask]="true"
      [draggable]="false"
      [resizable]="false"
      [position]="viewport.isMobile() ? 'bottom' : 'center'"
      [style]="{ width: viewport.isMobile() ? '100vw' : '28rem', margin: 0 }"
      [visible]="true"
      (visibleChange)="$event || closed.emit()"
    >
      <ng-content />
    </p-dialog>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class FormDialog {
  protected viewport = inject(ViewportService);

  readonly header = input.required<string>();
  readonly closed = output<void>();
}
