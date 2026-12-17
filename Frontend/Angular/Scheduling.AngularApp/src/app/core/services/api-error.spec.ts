import { HttpErrorResponse } from '@angular/common/http';
import { API_ERROR_MESSAGES, FALLBACK_ERROR_MESSAGE, NETWORK_ERROR_MESSAGE } from '@core/constants/api-error-messages';
import { apiErrorMessages } from './api-error';

function response(status: number, errors?: { code: string; message: string }[]) {
  return new HttpErrorResponse({ status, error: errors ? { errors, warnings: [] } : null });
}

describe('apiErrorMessages', () => {
  it('shows the server message for a code without a UI text', () => {
    expect(apiErrorMessages(response(400, [{ code: 'ERR_EMAIL_TAKEN', message: 'Email is already in use.' }]))).toEqual(['Email is already in use.']);
  });

  it('uses the UI text for a mapped code, also on 403', () => {
    expect(apiErrorMessages(response(403, [{ code: 'ERR_FORBIDDEN', message: 'x' }]))).toEqual([API_ERROR_MESSAGES['ERR_FORBIDDEN']]);
  });

  it('falls back for a server error without a body', () => {
    expect(apiErrorMessages(response(500))).toEqual([FALLBACK_ERROR_MESSAGE]);
  });

  it('reports an unreachable server', () => {
    expect(apiErrorMessages(response(0))).toEqual([NETWORK_ERROR_MESSAGE]);
  });
});
