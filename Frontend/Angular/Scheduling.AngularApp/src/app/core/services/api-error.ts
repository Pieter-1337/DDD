import { HttpErrorResponse } from '@angular/common/http';
import { API_ERROR_MESSAGES, FALLBACK_ERROR_MESSAGE, NETWORK_ERROR_MESSAGE } from '@core/constants/api-error-messages';

/** One entry of ValidationErrorWrapper's `errors` (400, or 403 for ERR_FORBIDDEN). */
export interface ApiErrorItem {
  code: string;
  message: string;
}

/** The wrapper's errors, recognised by the body's shape rather than by status code. */
export function apiErrorItems(error: unknown): ApiErrorItem[] {
  if (!(error instanceof HttpErrorResponse)) {
    return [];
  }
  const items = (error.error as { errors?: ApiErrorItem[] } | null)?.errors;
  return Array.isArray(items) ? items : [];
}

/** The messages for a command that answered 200 with `success: false`: its own message, else a fallback. */
export function failedCommandMessages(result: unknown): string[] {
  const message = (result as { message?: unknown } | null)?.message;
  return [typeof message === 'string' && message ? message : FALLBACK_ERROR_MESSAGE];
}

/** The messages to show for a failed request: the UI text per code, else the server message, else a fallback. */
export function apiErrorMessages(error: unknown): string[] {
  if (error instanceof HttpErrorResponse && error.status === 0) {
    return [NETWORK_ERROR_MESSAGE];
  }
  const items = apiErrorItems(error);
  if (items.length === 0) {
    return [FALLBACK_ERROR_MESSAGE];
  }
  return [...new Set(items.map((i) => API_ERROR_MESSAGES[i.code] ?? (i.message || FALLBACK_ERROR_MESSAGE)))];
}
