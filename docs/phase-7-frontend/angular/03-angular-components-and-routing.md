# Angular Components and Routing

> **Track:** Angular frontend track.

This document covers Angular's component model, routing configuration, and page implementations for the Patient management UI. It demonstrates standalone components (Angular 17+ default), signal-based reactivity, lazy-loaded routes, and PrimeNG components styled with Tailwind classes.

---

## Angular Component Model

Angular components are self-contained units consisting of a TypeScript class (`.ts`) and an HTML template (`.html`). Angular 17+ defaults to **standalone components**, eliminating the need for NgModules. This project uses no component stylesheets: layout comes from Tailwind classes in the template, and the global styles are in `src/styles.css` (see doc 01).

### Component Anatomy

```typescript
import { ChangeDetectionStrategy, Component, signal } from '@angular/core';

@Component({
  selector: 'app-example',
  imports: [],
  templateUrl: './example.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Example {
  protected readonly title = signal('Hello Angular');   // Signal-based reactive state
}
```

**example.html**:
```html
<h1 class="text-2xl">{{ title() }}</h1>
```

### Key Decorator Properties

| Property | Purpose | Example |
|----------|---------|---------|
| `selector` | Component HTML tag name | `'app-patient-list'` |
| `imports` | Components, directives and pipes used in the template | `[ButtonModule, TableModule, RouterLink]` |
| `templateUrl` | External HTML template file | `'./example.html'` |
| `changeDetection` | `OnPush` in this project: the view updates on signal changes | `ChangeDetectionStrategy.OnPush` |
| `template` | Inline HTML template (for trivial cases) | `` `<h1>Hello</h1>` `` |
| `styleUrl` / `styles` | Component stylesheet (not used in this project) | `'./example.css'` |

### Component Lifecycle Hooks

```typescript
import { Component, OnInit, OnDestroy } from '@angular/core';

export class My implements OnInit, OnDestroy {
  ngOnInit() {
    // Called after component initialization
    // Ideal for loading data, subscriptions
  }

  ngOnDestroy() {
    // Called before component destruction
    // Clean up subscriptions, timers
  }
}
```

The pages in this project do not all load the same way:

- `PatientList` turns its `status` signal into a stream with `toObservable()` and loads again on every change. It needs no input.
- `PatientDetail` turns its `id` input into a stream with `toObservable()`. A required input cannot be read in the constructor, but `toObservable()` reads it safely; the stream emits again when the id changes.
- The forms load in the `ngOnInit()` of the `FormComponent` base (doc 04). A subclass with its own `ngOnInit` calls `super.ngOnInit()`.

### Component Communication

```typescript
import { Component, input, output } from '@angular/core';

@Component({
  selector: 'app-child',
  templateUrl: './child.html',
})
export class Child {
  readonly data = input.required<string>();    // Parent -> Child
  readonly action = output<void>();            // Child -> Parent

  handleClick() {
    this.action.emit();
  }
}

// Usage in parent:
// <app-child [data]="myData" (action)="handleAction()"></app-child>
```

The project's components use the signal-based `input()` and `output()` functions. The decorator form (`@Input()`, `@Output()`) still works.

**child.html**:
```html
<button (click)="handleClick()" class="rounded-lg bg-accent px-3 py-2 text-white">Click Me</button>
```

### Signal-Based Reactivity (Angular 17+)

Signals provide fine-grained reactivity without zone-based change detection:

```typescript
import { signal, computed } from '@angular/core';

export class My {
  count = signal(0);                           // Writable signal
  doubleCount = computed(() => this.count() * 2); // Derived signal

  increment() {
    this.count.set(this.count() + 1);          // Update signal
  }
}

// Template usage: {{ count() }} or {{ doubleCount() }}
```

---

## Routing Setup

Angular's router enables client-side navigation with lazy-loaded components for optimal performance. The project's routes sit under one lazy-loaded layout component, so the navbar, toasts and confirm dialogs are part of the shell and not of each page.

### Configure Routes

**File: `src/app/app.routes.ts`**:
```typescript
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
```

- The `''` route lazy-loads `AppLayout` and has the pages as `children`. The shell (navbar, `<p-toast>`, `<p-confirmdialog>`) and the PrimeNG components it uses are in that lazy chunk. `app.config.ts` still imports `providePrimeNG` and `SchedulingPreset` eagerly, so the theme config is in the initial bundle. The production build budget is 500 kB (warning) and 1 MB (error) for the initial bundle.
- `canActivate: [authGuard]` protects the patient pages. `/forbidden` is public.
- `canDeactivate: [unsavedChangesGuard]` is on the create page only. It asks before leaving unsaved input (doc 04).
- `title` sets the browser tab title per route.

### Bootstrap the Router

**File: `src/app/app.config.ts`** (router and HTTP part; the full file is in doc 01, Step 9):

```typescript
export const appConfig: ApplicationConfig = {
  providers: [
    provideZonelessChangeDetection(),
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes, withComponentInputBinding()),
    provideHttpClient(withInterceptors([authInterceptor])),
    // providePrimeNG, MessageService, ConfirmationService, Notifier, provideAppInitializer(...)
  ],
};
```

`withComponentInputBinding()` copies route parameters (`:id`) into component `input()`s with the same name. Without it, the page would read the id from `ActivatedRoute`.

**File: `src/app/app.ts`** (the root component is only the outlet):

```typescript
import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterOutlet } from '@angular/router';

@Component({
  selector: 'app-root',
  imports: [RouterOutlet],
  template: '<router-outlet />',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class App {}
```

**File: `src/app/core/layout/app-layout/app-layout.ts`** (the shell for every page):

```typescript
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
```

The navbar (`src/app/core/layout/navbar/navbar.html`) uses `p-button` for the Login button and the user menu, and a `p-menu` popup with a Logout entry. It shows a `p-progressspinner` while the auth state loads.

### Route Configuration Options

| Option | Purpose | Example |
|--------|---------|---------|
| `path` | URL path segment | `'patients/:id'` |
| `children` | Pages inside a shared layout | `[{ path: 'patients', ... }]` |
| `redirectTo` | Redirect target | `'/patients'` |
| `pathMatch` | Match strategy | `'full'` or `'prefix'` |
| `loadComponent` | Lazy-load standalone component | `() => import('...')` |
| `canActivate` / `canDeactivate` | Guards on entering / leaving | `[authGuard]` |
| `title` | Document title for the route | `'Patients'` |

**pathMatch strategies**: `'prefix'` (default) matches if the URL **starts with** the path — e.g., path `'patients'` matches `/patients`, `/patients/123`, and `/patients/create`. `'full'` matches only if the **entire** URL path equals the path. The most common use case for `'full'` is the root redirect (`{ path: '', redirectTo: 'patients', pathMatch: 'full' }`) — without it, every route would redirect since every URL starts with an empty string.

---

## Page Implementations

Generate the page components from the Angular CLI (run from the `Scheduling.AngularApp/` root):

```bash
ng generate component features/patients/patient-list
ng generate component features/patients/patient-detail
ng generate component features/patients/create-patient
```

This scaffolds each component's `.ts` and `.html` files in the correct folder (add `--skip-tests` if you do not want the spec file). Then replace the generated boilerplate with the code below. Remove any generated `.scss` or `.css` file: the project has none.

### Patient List Component

The main landing page. It fetches patients from the Scheduling API, shows them in a PrimeNG table, and provides a status select that filters on the server. Changing the select sets the `status` signal. The list turns that signal into a stream and calls the API again with a `status` parameter. `switchMap` cancels the request still in flight, so a slow response to an older filter cannot overwrite the newer one. A "Create patient" button navigates to the create form.

**`src/app/features/patients/patient-list/patient-list.ts`**:
```typescript
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ButtonModule } from 'primeng/button';
import { SelectModule } from 'primeng/select';
import { TableModule } from 'primeng/table';
import { TagModule } from 'primeng/tag';
import { EMPTY, catchError, switchMap, tap } from 'rxjs';
import { PATIENT_STATUSES, patientStatusSeverity } from '@core/constants/patient-status';
import { Patient } from '@core/models/patient.model';
import { apiErrorMessages } from '@core/services/api-error';
import { PatientApi } from '@core/services/patient-api';
import { FormErrors } from '@shared/components/form-errors/form-errors';

@Component({
  selector: 'app-patient-list',
  imports: [FormsModule, RouterLink, ButtonModule, SelectModule, TableModule, TagModule, FormErrors],
  templateUrl: './patient-list.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PatientList {
  private api = inject(PatientApi);

  protected readonly patients = signal<Patient[]>([]);
  protected readonly loading = signal(true);
  protected readonly errors = signal<string[]>([]);
  protected readonly status = signal('');
  protected readonly statusOptions = [{ label: 'All', value: '' }, ...PATIENT_STATUSES.map((s) => ({ label: s, value: s }))];
  protected readonly severity = patientStatusSeverity;

  constructor() {
    // switchMap: a new filter cancels the previous request, so a slow older response cannot win.
    toObservable(this.status)
      .pipe(
        tap(() => {
          this.loading.set(true);
          this.errors.set([]);
        }),
        switchMap((status) =>
          this.api.getAll({ status: status || undefined }).pipe(
            catchError((error: unknown) => {
              this.patients.set([]);
              this.errors.set(apiErrorMessages(error));
              this.loading.set(false);
              return EMPTY;
            }),
          ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((patients) => {
        this.patients.set(patients);
        this.loading.set(false);
      });
  }

  protected filter(status: string): void {
    this.status.set(status);
  }
}
```

**`src/app/features/patients/patient-list/patient-list.html`**:
```html
<section class="flex flex-col gap-4">
  <div class="flex flex-wrap items-center justify-between gap-3">
    <h1 class="text-2xl">Patients</h1>
    <p-button label="Create patient" icon="pi pi-plus" routerLink="/patients/create" />
  </div>

  <div class="flex items-center gap-2">
    <label for="status-filter" class="text-sm font-medium text-ink-muted">Status</label>
    <p-select
      inputId="status-filter"
      [options]="statusOptions"
      optionLabel="label"
      optionValue="value"
      [ngModel]="status()"
      (ngModelChange)="filter($event)"
      class="w-44"
    />
  </div>

  <app-form-errors [messages]="errors()" />

  <div class="overflow-x-auto rounded-xl border border-line bg-card shadow-soft">
    <p-table [value]="patients()" [loading]="loading()" dataKey="id">
      <ng-template #header>
        <tr>
          <th>First name</th>
          <th>Last name</th>
          <th class="hidden md:table-cell">Email</th>
          <th>Status</th>
          <th class="hidden w-24 md:table-cell"><span class="sr-only">Actions</span></th>
        </tr>
      </ng-template>
      <ng-template #body let-patient>
        <tr>
          <td><a [routerLink]="['/patients', patient.id]" class="font-medium text-primary-700 hover:underline">{{ patient.firstName }}</a></td>
          <td><a [routerLink]="['/patients', patient.id]" class="text-ink hover:underline">{{ patient.lastName }}</a></td>
          <td class="hidden md:table-cell">{{ patient.email }}</td>
          <td><p-tag [value]="patient.status" [severity]="severity(patient.status)" /></td>
          <td class="hidden text-right md:table-cell">
            <p-button label="View" [text]="true" [routerLink]="['/patients', patient.id]" />
          </td>
        </tr>
      </ng-template>
      <ng-template #emptymessage>
        <tr>
          <td colspan="5" class="p-6 text-center text-ink-muted">{{ errors().length > 0 ? 'Patients could not be loaded.' : 'No patients found.' }}</td>
        </tr>
      </ng-template>
    </p-table>
  </div>
</section>
```

Points to note:
- `p-table` takes `[value]` and `[loading]` directly. The `#header`, `#body` and `#emptymessage` templates define the columns and the empty state.
- The first and last name are `routerLink`s to the detail page. The View button is a second route to the same page.
- Below the `md` breakpoint the Email column and the View column are hidden (`hidden md:table-cell`); the names stay as the way in. The table has no `min-width`, so it shrinks to a narrow screen; the `overflow-x-auto` wrapper only scrolls if the content is still wider than the screen. The View header is `sr-only` ("Actions") so screen readers still get a label.
- On an error the rows are cleared and the empty message reads "Patients could not be loaded." instead of "No patients found.".
- The status badge is a `p-tag`. `patientStatusSeverity()` (`core/constants/patient-status.ts`) maps `Active`, `Suspended` and `Deleted` to a severity, so the list and the detail page show the same colour.
- `PATIENT_STATUSES` is the one list of statuses. The "All" option is added in the component.

### Patient Detail Component

A detail page for one patient. The id comes from the route as an input (`input.required<string>()`), filled by `withComponentInputBinding()`. The `id` goes through `toObservable()` and is merged with a `reloads` subject (used after a command). Each emission clears the patient and runs `switchMap`, so a slower response for an older id cannot show the wrong patient. Suspend and Activate are one toggle button: `isSuspended()` picks the action. Delete asks for confirmation first. The `busy` signal disables both buttons while a command is in flight, so a double click cannot send it twice. Who may see each button depends on the role claims (`canSuspend`, `canDelete`); the server still enforces the same rules.

**`src/app/features/patients/patient-detail/patient-detail.ts`**:
```typescript
import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed, toObservable } from '@angular/core/rxjs-interop';
import { Router, RouterLink } from '@angular/router';
import { ConfirmationService } from 'primeng/api';
import { ButtonModule } from 'primeng/button';
import { ProgressSpinnerModule } from 'primeng/progressspinner';
import { TagModule } from 'primeng/tag';
import { EMPTY, Observable, Subject, catchError, merge, switchMap, tap } from 'rxjs';
import { AppRoles } from '@core/constants/approles';
import { patientStatusSeverity } from '@core/constants/patient-status';
import { confirmDanger } from '@core/forms/confirm';
import { Patient } from '@core/models/patient.model';
import { apiErrorMessages } from '@core/services/api-error';
import { AuthService } from '@core/services/auth';
import { Notifier } from '@core/services/notifier';
import { PatientApi } from '@core/services/patient-api';
import { FormErrors } from '@shared/components/form-errors/form-errors';
import { SuccessOrFailureResponse } from '@shared/models/success-or-failure-response.model';

@Component({
  selector: 'app-patient-detail',
  imports: [DatePipe, RouterLink, ButtonModule, ProgressSpinnerModule, TagModule, FormErrors],
  templateUrl: './patient-detail.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PatientDetail {
  private api = inject(PatientApi);
  private router = inject(Router);
  private notifier = inject(Notifier);
  private confirmation = inject(ConfirmationService);
  private authService = inject(AuthService);
  private destroyRef = inject(DestroyRef);

  /** Route parameter `:id` (withComponentInputBinding). */
  readonly id = input.required<string>();

  protected readonly patient = signal<Patient | null>(null);
  protected readonly loading = signal(true);
  protected readonly errors = signal<string[]>([]);
  /** A command is in flight: the action buttons are disabled so a double click cannot send it twice. */
  protected readonly busy = signal(false);
  private readonly reloads = new Subject<string>();
  protected readonly severity = patientStatusSeverity;

  protected readonly isSuspended = computed(() => this.patient()?.status === 'Suspended');
  protected readonly isDeleted = computed(() => this.patient()?.status === 'Deleted');
  protected readonly canDelete = computed(() => this.authService.hasRole(AppRoles.Admin));
  protected readonly canSuspend = computed(() => this.authService.hasRole(AppRoles.Doctor) || this.authService.hasRole(AppRoles.Admin));

  constructor() {
    // switchMap: a new id (or a reload) cancels the previous request, so a slower one cannot show the wrong patient.
    merge(toObservable(this.id), this.reloads)
      .pipe(
        tap(() => {
          this.patient.set(null);
          this.loading.set(true);
          this.errors.set([]);
        }),
        switchMap((id) =>
          this.api.getById(id).pipe(
            catchError((error: unknown) => {
              this.errors.set(apiErrorMessages(error));
              this.loading.set(false);
              return EMPTY;
            }),
          ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((patient) => {
        this.patient.set(patient);
        this.loading.set(false);
      });
  }

  protected toggleSuspension(patient: Patient): void {
    const request = this.isSuspended() ? this.api.activate(patient.id) : this.api.suspend(patient.id);
    this.run(request, () => this.reloads.next(patient.id));
  }

  protected confirmDelete(patient: Patient): void {
    confirmDanger(
      this.confirmation,
      { header: 'Delete patient', message: `Delete ${patient.firstName} ${patient.lastName}?`, acceptLabel: 'Delete' },
      () => this.run(this.api.delete(patient.id), () => void this.router.navigate(['/patients'])),
    );
  }

  /** Runs a patient command: toast its message, then `done`; a failure shows as a toast. */
  private run(request: Observable<SuccessOrFailureResponse>, done: () => void): void {
    this.busy.set(true);
    request.pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (response) => {
        this.busy.set(false);
        if (response.success) {
          this.notifier.success(response.message);
          done();
        } else {
          this.notifier.error(response.message);
        }
      },
      error: (error: unknown) => {
        this.busy.set(false);
        this.notifier.error(apiErrorMessages(error).join(' '));
      },
    });
  }
}
```

**`src/app/features/patients/patient-detail/patient-detail.html`**:
```html
<section class="flex flex-col gap-4">
  <a routerLink="/patients" class="flex items-center gap-1 text-sm text-ink-muted hover:text-ink">
    <i class="pi pi-arrow-left text-xs"></i> Back to patients
  </a>

  <app-form-errors [messages]="errors()" />

  @if (loading()) {
    <div class="flex justify-center py-12">
      <p-progressspinner ariaLabel="Loading patient" />
    </div>
  } @else if (patient(); as p) {
    <div class="flex flex-wrap items-center gap-3">
      <h1 class="text-2xl">{{ p.firstName }} {{ p.lastName }}</h1>
      <p-tag [value]="p.status" [severity]="severity(p.status)" />
    </div>

    <dl class="grid gap-x-6 gap-y-3 rounded-xl border border-line bg-card p-4 shadow-soft sm:grid-cols-[10rem_1fr]">
      <dt class="text-sm font-medium text-ink-muted">Email</dt>
      <dd class="m-0">{{ p.email }}</dd>
      <dt class="text-sm font-medium text-ink-muted">Date of birth</dt>
      <dd class="m-0">{{ p.dateOfBirth | date }}</dd>
    </dl>

    @if (!isDeleted()) {
      <div class="flex flex-wrap gap-2">
        @if (canSuspend()) {
          <p-button
            [label]="isSuspended() ? 'Activate' : 'Suspend'"
            [icon]="isSuspended() ? 'pi pi-play' : 'pi pi-pause'"
            [severity]="isSuspended() ? 'success' : 'warn'"
            [outlined]="true"
            [disabled]="busy()"
            (onClick)="toggleSuspension(p)"
          />
        }
        @if (canDelete()) {
          <p-button label="Delete" icon="pi pi-trash" severity="danger" [outlined]="true" [disabled]="busy()" (onClick)="confirmDelete(p)" />
        }
      </div>
    }
  }
</section>
```

Points to note:
- `this.run()` is the one place that handles a command result. It sets `busy` for the duration of the request, then a `success: true` response shows a toast and runs `done`; `success: false` shows the server's message as an error toast.
- `done` for suspend and activate is `reloads.next(id)`, which goes through the same `switchMap` as a route change. Delete navigates back to the list instead.
- `takeUntilDestroyed(this.destroyRef)` ends the command subscription if the user leaves the page while it runs.
- Delete uses `confirmDanger` (red accept button, plain cancel). The confirm dialog is the one in the app shell.
- The page does not navigate after an error. The patient stays on screen with the error toast.

### Create Patient Component

The create page is a form, so it is built on the shared `FormComponent` base. It is covered in [04-angular-forms-and-validation.md](./04-angular-forms-and-validation.md#create-patient-form-example).

---

## Angular vs Blazor Component Comparison

| Concept | Blazor | Angular |
|---------|--------|---------|
| **Component file** | `.razor` (markup + code) | `.ts` + `.html` |
| **Template syntax** | Razor (`@if`, `@foreach`, `@bind`) | Angular (`@if`, `@for`, `{{ }}`, `[(ngModel)]`) |
| **Routing definition** | `@page "/path"` in component | `Routes` array with `loadComponent` |
| **Route parameters** | `[Parameter]` property attribute | `input.required<string>()` with `withComponentInputBinding()` |
| **Data table** | `FluentDataGrid<T>` | `p-table` with `#header` and `#body` templates |
| **Loading indicator** | `<FluentProgressRing />` | `<p-progressspinner />` |
| **Navigation** | `NavigationManager.NavigateTo()` | `Router.navigate(['/path'])` or `routerLink` |
| **Reactivity** | Manual `StateHasChanged()` | Signals auto-update (`signal()`) |
| **Dependency injection** | `@inject` directive | `inject()` function (Angular 14+) |
| **Forms** | Two-way binding with `@bind` | `ReactiveFormsModule` with `FormBuilder`, through `FormComponent` |
| **Lifecycle** | `OnInitializedAsync()` | `ngOnInit()` (or constructor with `toObservable()`) |
| **Cleanup** | `IDisposable.Dispose()` | `ngOnDestroy()` or `DestroyRef` |
| **Module system** | None (component-scoped) | Standalone components (no NgModule) |

### Key Differences in Template Syntax

| Feature | Blazor | Angular |
|---------|--------|---------|
| Interpolation | `@value` or `@(expression)` | `{{ value }}` or `{{ expression }}` |
| Conditional | `@if (condition) { ... }` | `@if (condition) { ... }` |
| Loop | `@foreach (var item in items) { ... }` | `@for (item of items; track item.id) { ... }` |
| Event binding | `@onclick="Handler"` | `(click)="handler()"` |
| Property binding | `value="@prop"` | `[value]="prop"` |
| Two-way binding | `@bind="prop"` | `[(ngModel)]="prop"` |

---

## Verification Checklist

After implementing the components, verify:

- [ ] Routes configured in `app.routes.ts` with the lazy `AppLayout` parent
- [ ] Patient List component displays patients in `p-table`
- [ ] Status filter select works and reloads data from the API
- [ ] Create Patient button navigates to the form
- [ ] Create Patient form validates required fields
- [ ] Form submission creates patient and redirects to list
- [ ] Patient Detail component loads by route parameter (`/patients/:id`)
- [ ] Delete asks for confirmation, soft-deletes the patient and redirects to list with a toast
- [ ] Suspend/Activate button toggles based on patient status
- [ ] Suspend and Activate update the patient and show a toast
- [ ] Buttons are shown only for the roles in `canSuspend` / `canDelete`
- [ ] Loading spinners display during API calls
- [ ] Navigation between pages works without page refresh
- [ ] Browser back/forward buttons work correctly

---

## Navigation

- **Previous:** [02-angular-consuming-apis.md](./02-angular-consuming-apis.md)
- **Next:** [04-angular-forms-and-validation.md](./04-angular-forms-and-validation.md)
