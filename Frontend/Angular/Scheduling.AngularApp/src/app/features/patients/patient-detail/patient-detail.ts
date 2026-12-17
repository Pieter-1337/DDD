import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { ConfirmationService } from 'primeng/api';
import { ButtonModule } from 'primeng/button';
import { ProgressSpinnerModule } from 'primeng/progressspinner';
import { TagModule } from 'primeng/tag';
import { Observable } from 'rxjs';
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

  /** Route parameter `:id` (withComponentInputBinding). */
  readonly id = input.required<string>();

  protected readonly patient = signal<Patient | null>(null);
  protected readonly loading = signal(true);
  protected readonly errors = signal<string[]>([]);
  protected readonly severity = patientStatusSeverity;

  protected readonly isSuspended = computed(() => this.patient()?.status === 'Suspended');
  protected readonly isDeleted = computed(() => this.patient()?.status === 'Deleted');
  protected readonly canDelete = computed(() => this.authService.hasRole(AppRoles.Admin));
  protected readonly canSuspend = computed(() => this.authService.hasRole(AppRoles.Doctor) || this.authService.hasRole(AppRoles.Admin));

  constructor() {
    effect(() => {
      const id = this.id();
      untracked(() => this.load(id));
    });
  }

  protected toggleSuspension(patient: Patient): void {
    const request = this.isSuspended() ? this.api.activate(patient.id) : this.api.suspend(patient.id);
    this.run(request, () => this.load(patient.id));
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
    request.subscribe({
      next: (response) => {
        if (response.success) {
          this.notifier.success(response.message);
          done();
        } else {
          this.notifier.error(response.message);
        }
      },
      error: (error: unknown) => this.notifier.error(apiErrorMessages(error).join(' ')),
    });
  }

  private load(id: string): void {
    this.loading.set(true);
    this.errors.set([]);
    this.api.getById(id).subscribe({
      next: (patient) => {
        this.patient.set(patient);
        this.loading.set(false);
      },
      error: (error: unknown) => {
        this.loading.set(false);
        this.errors.set(apiErrorMessages(error));
      },
    });
  }
}
