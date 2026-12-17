import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { ConfirmationService, MessageService } from 'primeng/api';
import { of } from 'rxjs';
import { AuthService } from '@core/services/auth';
import { Notifier } from '@core/services/notifier';
import { PatientApi } from '@core/services/patient-api';
import { badRequest } from '@core/testing/http-errors';
import { PatientDetail } from './patient-detail';

describe('PatientDetail', () => {
  const patient = { id: 'p1', firstName: 'Leon', lastName: 'Bracke', email: 'leon@test.com', dateOfBirth: '2020-01-01', status: 'Active' };
  const ok = () => of({ success: true, message: 'Done.' });
  let api: Record<'getById' | 'suspend' | 'activate' | 'delete', ReturnType<typeof vi.fn>>;
  let roles: string[];
  let confirmation: { confirm: ReturnType<typeof vi.fn> };
  let notifier: { success: ReturnType<typeof vi.fn>; error: ReturnType<typeof vi.fn> };

  interface Internals {
    toggleSuspension(p: unknown): void;
    confirmDelete(p: unknown): void;
  }

  async function create() {
    const fixture = TestBed.createComponent(PatientDetail);
    fixture.componentRef.setInput('id', 'p1');
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement, cmp: fixture.componentInstance as unknown as Internals };
  }

  beforeEach(() => {
    roles = ['Admin'];
    api = { getById: vi.fn(() => of(patient)), suspend: vi.fn(ok), activate: vi.fn(ok), delete: vi.fn(ok) };
    confirmation = { confirm: vi.fn((c: { accept: () => void }) => c.accept()) };
    notifier = { success: vi.fn(), error: vi.fn() };
    TestBed.configureTestingModule({
      imports: [PatientDetail],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        MessageService,
        { provide: Notifier, useValue: notifier },
        { provide: ConfirmationService, useValue: confirmation },
        { provide: PatientApi, useValue: api },
        { provide: AuthService, useValue: { hasRole: (r: string) => roles.includes(r) } },
      ],
    });
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  });

  it('loads the patient from the route id', async () => {
    const { el } = await create();
    expect(api.getById).toHaveBeenCalledWith('p1');
    expect(el.textContent).toContain('Leon Bracke');
    expect(el.textContent).toContain('leon@test.com');
  });

  it('suspends an active patient and reloads it', async () => {
    const { cmp } = await create();
    cmp.toggleSuspension(patient);
    expect(api.suspend).toHaveBeenCalledWith('p1');
    expect(notifier.success).toHaveBeenCalledWith('Done.');
    expect(api.getById).toHaveBeenCalledTimes(2);
  });

  it('asks before deleting, then returns to the list', async () => {
    const { cmp } = await create();
    cmp.confirmDelete(patient);
    expect(confirmation.confirm).toHaveBeenCalledTimes(1);
    expect(api.delete).toHaveBeenCalledWith('p1');
    expect(TestBed.inject(Router).navigate).toHaveBeenCalledWith(['/patients']);
  });

  it('shows a failed command as an error toast', async () => {
    api.suspend.mockReturnValue(badRequest('ERR_FORBIDDEN'));
    const { cmp } = await create();
    cmp.toggleSuspension(patient);
    expect(notifier.error).toHaveBeenCalledWith('You do not have permission to do this.');
  });

  it('hides delete and suspend for a user without those roles', async () => {
    roles = ['Nurse'];
    const { el } = await create();
    expect(el.textContent).not.toContain('Delete');
    expect(el.textContent).not.toContain('Suspend');
  });
});
