import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { Router, RouterLink } from '@angular/router';
import { ConfirmationService } from 'primeng/api';
import { ButtonModule } from 'primeng/button';
import { ProgressSpinnerModule } from 'primeng/progressspinner';
import { TagModule } from 'primeng/tag';
import { EMPTY, Observable, Subject, catchError, merge, switchMap, tap } from 'rxjs';
import { AppRoles } from '@core/constants/approles';
import { patientStatusSeverity } from '@core/constants/patient-status';
import { confirmDanger } from '@core/forms/confirm';
import { Patient } from '@core/models/patient.model';
import { apiErrorMessages } from '@core/services/api-error';
import { AuthService } from '@core/services/auth';
import { Notifier } from '@core/services/notifier';
import { PatientApi } from '@core/services/patient-api';
import { FormErrors } from '@shared/components/form-errors/form-errors';
import { SuccessOrFailureResponse } from '@shared/models/success-or-failure-response.model';

@Component({
  selector: 'app-patient-detail',
  imports: [DatePipe, RouterLink, ButtonModule, ProgressSpinnerModule, TagModule, FormErrors],
  templateUrl: './patient-detail.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PatientDetail {
  private api = inject(PatientApi);
  private router = inject(Router);
  private notifier = inject(Notifier);
  private confirmation = inject(ConfirmationService);
  private authService = inject(AuthService);
  private destroyRef = inject(DestroyRef);

  /** Route parameter `:id` (withComponentInputBinding). */
  readonly id = input.required<string>();

  protected readonly patient = signal<Patient | null>(null);
  protected readonly loading = signal(true);
  protected readonly errors = signal<string[]>([]);
  /** A command is in flight: the action buttons are disabled so a double click cannot send it twice. */
  protected readonly busy = signal(false);
  private readonly reloads = new Subject<string>();
  protected readonly severity = patientStatusSeverity;

  protected readonly isSuspended = computed(() => this.patient()?.status === 'Suspended');
  protected readonly isDeleted = computed(() => this.patient()?.status === 'Deleted');
  protected readonly canDelete = computed(() => this.authService.hasRole(AppRoles.Admin));
  protected readonly canSuspend = computed(() => this.authService.hasRole(AppRoles.Doctor) || this.authService.hasRole(AppRoles.Admin));

  constructor() {
    // switchMap: a new id (or a reload) cancels the previous request, so a slower one cannot show the wrong patient.
    merge(toObservable(this.id), this.reloads)
      .pipe(
        tap(() => {
          this.patient.set(null);
          this.loading.set(true);
          this.errors.set([]);
        }),
        switchMap((id) =>
          this.api.getById(id).pipe(
            catchError((error: unknown) => {
              this.errors.set(apiErrorMessages(error));
              this.loading.set(false);
              return EMPTY;
            }),
          ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((patient) => {
        this.patient.set(patient);
        this.loading.set(false);
      });
  }

  protected toggleSuspension(patient: Patient): void {
    const request = this.isSuspended() ? this.api.activate(patient.id) : this.api.suspend(patient.id);
    this.run(request, () => this.reloads.next(patient.id));
  }

  protected confirmDelete(patient: Patient): void {
    confirmDanger(
      this.confirmation,
      { header: 'Delete patient', message: `Delete ${patient.firstName} ${patient.lastName}?`, acceptLabel: 'Delete' },
      () => this.run(this.api.delete(patient.id), () => void this.router.navigate(['/patients'])),
    );
  }

  /** Runs a patient command: toast its message, then `done`; a failure shows as a toast. */
  private run(request: Observable<SuccessOrFailureResponse>, done: () => void): void {
    this.busy.set(true);
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (response) => {
        this.busy.set(false);
        if (response.success) {
          this.notifier.success(response.message);
          done();
        } else {
          this.notifier.error(response.message);
        }
      },
      error: (error: unknown) => {
        this.busy.set(false);
        this.notifier.error(apiErrorMessages(error).join(' '));
      },
    });
  }
}
