import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ButtonModule } from 'primeng/button';
import { DatePickerModule } from 'primeng/datepicker';
import { InputTextModule } from 'primeng/inputtext';
import { FormComponent } from '@core/forms/form-component';
import { createOnlySource } from '@core/forms/form-source';
import { CreatePatientRequest } from '@core/models/patient.model';
import { PatientApi } from '@core/services/patient-api';
import { FormErrors } from '@shared/components/form-errors/form-errors';

@Component({
  selector: 'app-create-patient',
  imports: [ReactiveFormsModule, RouterLink, ButtonModule, DatePickerModule, InputTextModule, FormErrors],
  templateUrl: './create-patient.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CreatePatient extends FormComponent<null, CreatePatientRequest> {
  private fb = inject(FormBuilder);
  private api = inject(PatientApi);
  private router = inject(Router);

  protected readonly today = new Date();
  protected readonly form = this.fb.nonNullable.group({
    firstName: ['', Validators.required],
    lastName: ['', Validators.required],
    email: ['', [Validators.required, Validators.email]],
    dateOfBirth: this.fb.control<Date | null>(null, Validators.required),
    status: ['Active'],
  });
  protected readonly source = createOnlySource((request: CreatePatientRequest) => this.api.create(request));
  protected readonly savedMessage = 'Patient created.';

  // The API takes the date of birth as yyyy-MM-dd.
  protected override toPayload(): CreatePatientRequest {
    const { dateOfBirth, ...rest } = super.toPayload() as unknown as Omit<CreatePatientRequest, 'dateOfBirth'> & { dateOfBirth: Date };
    return { ...rest, dateOfBirth: toIsoDate(dateOfBirth) };
  }

  // Mark saved before navigating, so the leave guard does not ask about the patient that was just created.
  protected override afterSave(): void {
    this.markSaved();
    this.notifier.success(this.savedMessage);
    void this.router.navigate(['/patients']);
  }
}

/** The calendar date as picked, in local time: toISOString() would shift it a day back east of UTC. */
function toIsoDate(date: Date): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}
