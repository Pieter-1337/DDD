import { HttpErrorResponse } from '@angular/common/http';
import { throwError } from 'rxjs';

/** A ValidationErrorWrapper response with these codes and the given status. */
export function apiError(status: number, ...codes: string[]) {
  const errors = codes.map((code) => ({ code, message: 'English message' }));
  return throwError(() => new HttpErrorResponse({ status, error: { errors, warnings: [] } }));
}

export function badRequest(...codes: string[]) {
  return apiError(400, ...codes);
}

/** The 403 the server sends for ERR_FORBIDDEN (a failed UserValidator role rule). */
export function forbidden() {
  return apiError(403, 'ERR_FORBIDDEN');
}
