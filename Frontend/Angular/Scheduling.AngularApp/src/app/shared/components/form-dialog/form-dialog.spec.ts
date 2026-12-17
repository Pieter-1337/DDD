import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { Dialog } from 'primeng/dialog';
import { ViewportService } from '@core/services/viewport';
import { FormDialog } from './form-dialog';

describe('FormDialog', () => {
  const isMobile = signal(false);

  async function create() {
    TestBed.configureTestingModule({
      imports: [FormDialog],
      providers: [provideZonelessChangeDetection(), { provide: ViewportService, useValue: { isMobile } }],
    });
    const fixture = TestBed.createComponent(FormDialog);
    fixture.componentRef.setInput('header', 'Title');
    await fixture.whenStable();
    return { fixture, dialog: fixture.debugElement.query(By.directive(Dialog)).componentInstance as Dialog };
  }

  beforeEach(() => isMobile.set(false));

  it('is centred on desktop and a bottom sheet on a phone', async () => {
    const { fixture, dialog } = await create();
    expect(dialog.position).toBe('center');
    isMobile.set(true);
    await fixture.whenStable();
    expect(dialog.position).toBe('bottom');
  });

  it('emits closed when the dialog is dismissed', async () => {
    const { fixture, dialog } = await create();
    let closed = 0;
    fixture.componentInstance.closed.subscribe(() => closed++);
    dialog.visibleChange.emit(false);
    expect(closed).toBe(1);
  });
});
