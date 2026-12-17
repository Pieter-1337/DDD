import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { ConfirmDialogModule } from 'primeng/confirmdialog';
import { ToastModule } from 'primeng/toast';
import { Navbar } from '@core/layout/navbar/navbar';

/** The shell around every page, lazy-loaded (as Planner's SettingsLayout) so PrimeNG stays out of the initial bundle. */
@Component({
  selector: 'app-layout',
  imports: [RouterOutlet, Navbar, ToastModule, ConfirmDialogModule],
  template: `
    <app-navbar />
    <main class="mx-auto w-full max-w-5xl px-4 py-6 md:px-6">
      <router-outlet />
    </main>
    <p-toast position="top-center" />
    <p-confirmdialog />
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AppLayout {}
