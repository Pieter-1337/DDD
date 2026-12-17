import { Routes } from '@angular/router';
import { unsavedChangesGuard } from '@core/forms/unsaved-changes';
import { authGuard } from '@core/guards/auth.guard';

export const routes: Routes = [
  {
    path: '',
    loadComponent: () => import('@core/layout/app-layout/app-layout').then((m) => m.AppLayout),
    children: [
      { path: '', redirectTo: 'patients', pathMatch: 'full' },
      {
        path: 'patients',
        title: 'Patients',
        canActivate: [authGuard],
        loadComponent: () => import('./features/patients/patient-list/patient-list').then((m) => m.PatientList),
      },
      {
        path: 'patients/create',
        title: 'Create patient',
        canActivate: [authGuard],
        canDeactivate: [unsavedChangesGuard],
        loadComponent: () => import('./features/patients/create-patient/create-patient').then((m) => m.CreatePatient),
      },
      {
        path: 'patients/:id',
        title: 'Patient',
        canActivate: [authGuard],
        loadComponent: () => import('./features/patients/patient-detail/patient-detail').then((m) => m.PatientDetail),
      },
      {
        path: 'forbidden',
        title: 'Access denied',
        loadComponent: () => import('./features/forbidden/forbidden').then((m) => m.Forbidden),
      },
    ],
  },
  { path: '**', redirectTo: '' },
];
