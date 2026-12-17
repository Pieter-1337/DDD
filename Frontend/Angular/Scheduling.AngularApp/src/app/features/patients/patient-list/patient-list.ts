import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ButtonModule } from 'primeng/button';
import { SelectModule } from 'primeng/select';
import { TableModule } from 'primeng/table';
import { TagModule } from 'primeng/tag';
import { EMPTY, catchError, switchMap, tap } from 'rxjs';
import { PATIENT_STATUSES, patientStatusSeverity } from '@core/constants/patient-status';
import { Patient } from '@core/models/patient.model';
import { apiErrorMessages } from '@core/services/api-error';
import { PatientApi } from '@core/services/patient-api';
import { FormErrors } from '@shared/components/form-errors/form-errors';

@Component({
  selector: 'app-patient-list',
  imports: [FormsModule, RouterLink, ButtonModule, SelectModule, TableModule, TagModule, FormErrors],
  templateUrl: './patient-list.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PatientList {
  private api = inject(PatientApi);

  protected readonly patients = signal<Patient[]>([]);
  protected readonly loading = signal(true);
  protected readonly errors = signal<string[]>([]);
  protected readonly status = signal('');
  protected readonly statusOptions = [{ label: 'All', value: '' }, ...PATIENT_STATUSES.map((s) => ({ label: s, value: s }))];
  protected readonly severity = patientStatusSeverity;

  constructor() {
    // switchMap: a new filter cancels the previous request, so a slow older response cannot win.
    toObservable(this.status)
      .pipe(
        tap(() => {
          this.loading.set(true);
          this.errors.set([]);
        }),
        switchMap((status) =>
          this.api.getAll({ status: status || undefined }).pipe(
            catchError((error: unknown) => {
              this.patients.set([]);
              this.errors.set(apiErrorMessages(error));
              this.loading.set(false);
              return EMPTY;
            }),
          ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((patients) => {
        this.patients.set(patients);
        this.loading.set(false);
      });
  }

  protected filter(status: string): void {
    this.status.set(status);
  }
}
