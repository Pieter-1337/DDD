export const FALLBACK_ERROR_MESSAGE = 'Something went wrong. Please try again.';
export const NETWORK_ERROR_MESSAGE = 'The server cannot be reached. Check your connection and try again.';

/**
 * UI texts for API error codes (ValidationErrorWrapper `errors[].code`), where the server message is not
 * fit for the screen. A code without an entry shows the server's own message.
 */
export const API_ERROR_MESSAGES: Readonly<Record<string, string>> = {
  ERR_FORBIDDEN: 'You do not have permission to do this.',
};
