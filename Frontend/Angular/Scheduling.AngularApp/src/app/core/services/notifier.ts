import { Injectable, inject } from '@angular/core';
import { MessageService } from 'primeng/api';

/** Toasts (PrimeNG MessageService); `<p-toast>` lives in the app shell. */
@Injectable()
export class Notifier {
  private messages = inject(MessageService);

  success(detail: string): void {
    this.messages.add({ severity: 'success', summary: 'Done', detail, life: 3000 });
  }

  error(detail: string): void {
    this.messages.add({ severity: 'error', summary: 'Failed', detail, life: 6000 });
  }
}
