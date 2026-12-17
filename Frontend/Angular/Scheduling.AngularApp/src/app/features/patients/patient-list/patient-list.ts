import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ButtonModule } from 'primeng/button';
import { SelectModule } from 'primeng/select';
import { TableModule } from 'primeng/table';
import { TagModule } from 'primeng/tag';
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
    this.load();
  }

  protected filter(status: string): void {
    this.status.set(status);
    this.load();
  }

  private load(): void {
    this.loading.set(true);
    this.errors.set([]);
    this.api.getAll({ status: this.status() || undefined }).subscribe({
      next: (patients) => {
        this.patients.set(patients);
        this.loading.set(false);
      },
      error: (error: unknown) => {
        this.loading.set(false);
        this.errors.set(apiErrorMessages(error));
      },
    });
  }
}
