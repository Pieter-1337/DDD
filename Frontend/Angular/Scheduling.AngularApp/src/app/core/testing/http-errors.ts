import { HttpErrorResponse } from '@angular/common/http';
import { throwError } from 'rxjs';

export function badRequest(...codes: string[]) {
  const errors = codes.map((code) => ({ code, message: 'English message' }));
  return throwError(() => new HttpErrorResponse({ status: 400, error: { errors, warnings: [] } }));
}
