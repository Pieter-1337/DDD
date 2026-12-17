import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { ConfirmationService, MessageService } from 'primeng/api';
import { of } from 'rxjs';
import { unsavedChangesGuard } from '@core/forms/unsaved-changes';
import { Notifier } from '@core/services/notifier';
import { PatientApi } from '@core/services/patient-api';
import { badRequest } from '@core/testing/http-errors';
import { CreatePatient } from './create-patient';

describe('CreatePatient', () => {
  let api: { create: ReturnType<typeof vi.fn> };

  interface Internals {
    form: { controls: Record<'firstName' | 'lastName' | 'email' | 'dateOfBirth', { setValue(v: unknown): void }> };
    submit(): void;
    hasUnsavedChanges(): boolean;
  }

  async function create() {
    const fixture = TestBed.createComponent(CreatePatient);
    await fixture.whenStable();
    return { fixture, el: fixture.nativeElement as HTMLElement, cmp: fixture.componentInstance as unknown as Internals };
  }

  function fillValid(cmp: Internals): void {
    cmp.form.controls.firstName.setValue(' Leon ');
    cmp.form.controls.lastName.setValue('Bracke');
    cmp.form.controls.email.setValue('leon@test.com');
    cmp.form.controls.dateOfBirth.setValue(new Date(2020, 0, 1));
  }

  beforeEach(() => {
    api = { create: vi.fn(() => of({ success: true, message: 'Patient successfully created', patientId: 'p1' })) };
    TestBed.configureTestingModule({
      imports: [CreatePatient],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        MessageService,
        Notifier,
        ConfirmationService,
        { provide: PatientApi, useValue: api },
      ],
    });
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  });

  it('shows the field errors and does not save an empty form', async () => {
    const { cmp, fixture, el } = await create();
    cmp.submit();
    await fixture.whenStable();
    expect(api.create).not.toHaveBeenCalled();
    expect(el.textContent).toContain('First name is required');
    expect(el.textContent).toContain('Date of birth is required');
  });

  it('creates the patient with trimmed names and the picked calendar date, then returns to the list', async () => {
    const { cmp } = await create();
    fillValid(cmp);
    cmp.submit();
    expect(api.create).toHaveBeenCalledWith({
      firstName: 'Leon',
      lastName: 'Bracke',
      email: 'leon@test.com',
      dateOfBirth: '2020-01-01',
      status: 'Active',
    });
    expect(TestBed.inject(Router).navigate).toHaveBeenCalledWith(['/patients']);
  });

  it('shows the API validation error instead of only logging it', async () => {
    api.create.mockReturnValue(badRequest('ERR_EMAIL_TAKEN'));
    const { cmp, fixture, el } = await create();
    fillValid(cmp);
    cmp.submit();
    await fixture.whenStable();
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('English message');
  });

  it('shows the message of a command that answered success false', async () => {
    api.create.mockReturnValue(of({ success: false, message: 'A patient with this email already exists.', patientId: '' }));
    const { cmp, fixture, el } = await create();
    fillValid(cmp);
    cmp.submit();
    await fixture.whenStable();
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('A patient with this email already exists.');
    expect(TestBed.inject(Router).navigate).not.toHaveBeenCalled();
  });

  it('asks before leaving with unsaved input, but not right after creating', async () => {
    const confirm = vi.spyOn(TestBed.inject(ConfirmationService), 'confirm');
    const { fixture, cmp } = await create();
    const guard = () => TestBed.runInInjectionContext(() => unsavedChangesGuard(fixture.componentInstance, null!, null!, null!));
    expect(await guard()).toBe(true);
    fillValid(cmp);
    void guard();
    expect(confirm).toHaveBeenCalledTimes(1);
    cmp.submit();
    expect(await guard()).toBe(true);
    expect(confirm).toHaveBeenCalledTimes(1);
  });
});
