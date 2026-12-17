import { ConfirmationService } from 'primeng/api';
import { FORM_TEXTS } from '@core/constants/form-texts';

export interface DangerConfirmation {
  header: string;
  message: string;
  acceptLabel: string;
  rejectLabel?: string;
}

/** The one confirm dialog for destructive actions (delete, discard changes): red accept, plain cancel. */
export function confirmDanger(
  confirmation: ConfirmationService,
  options: DangerConfirmation,
  accept: () => void,
  reject?: () => void,
): void {
  confirmation.confirm({
    header: options.header,
    message: options.message,
    acceptLabel: options.acceptLabel,
    rejectLabel: options.rejectLabel ?? FORM_TEXTS.cancel,
    acceptButtonProps: { severity: 'danger' },
    rejectButtonProps: { severity: 'secondary', text: true },
    accept,
    reject,
  });
}

export const DISCARD_CHANGES: DangerConfirmation = FORM_TEXTS.discardChanges;
