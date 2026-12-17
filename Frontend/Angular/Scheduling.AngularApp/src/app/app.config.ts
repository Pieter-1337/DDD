import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { ApplicationConfig, inject, provideAppInitializer, provideBrowserGlobalErrorListeners, provideZonelessChangeDetection } from '@angular/core';
import { provideRouter, withComponentInputBinding } from '@angular/router';
import { ConfirmationService, MessageService } from 'primeng/api';
import { providePrimeNG } from 'primeng/config';
import { authInterceptor } from '@core/interceptors/auth.interceptor';
import { AuthService } from '@core/services/auth';
import { Notifier } from '@core/services/notifier';
import { SchedulingPreset } from '@core/theme/scheduling-preset';
import { routes } from './app.routes';

export const appConfig: ApplicationConfig = {
  providers: [
    provideZonelessChangeDetection(),
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes, withComponentInputBinding()),
    provideHttpClient(withInterceptors([authInterceptor])),
    providePrimeNG({
      ripple: true,
      theme: {
        preset: SchedulingPreset,
        options: {
          darkModeSelector: '.app-dark',
          cssLayer: { name: 'primeng', order: 'theme, base, primeng' },
        },
      },
    }),
    // Toasts and confirm dialogs: <p-toast> and <p-confirmdialog> are in core/layout/app-layout.
    MessageService,
    ConfirmationService,
    Notifier,
    // Check auth state on startup — if no valid cookie, the interceptor catches the 401 and redirects to login immediately
    provideAppInitializer(() => inject(AuthService).checkAuth()),
  ],
};
