export const PATIENT_STATUSES = ['Active', 'Suspended', 'Deleted'] as const;

/** The p-tag severity per patient status, the same in the list and on the detail page. */
export function patientStatusSeverity(status: string): 'success' | 'warn' | 'danger' | 'secondary' {
  switch (status) {
    case 'Active':
      return 'success';
    case 'Suspended':
      return 'warn';
    case 'Deleted':
      return 'danger';
    default:
      return 'secondary';
  }
}
