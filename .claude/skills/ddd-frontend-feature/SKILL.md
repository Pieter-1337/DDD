---
name: 'ddd-frontend-feature'
description: >
  Scaffold a new feature in the Angular SPA (Frontend/Angular/Scheduling.AngularApp):
  a lazy-loaded list and/or detail standalone component under src/app/features/,
  a typed API service under src/app/core/services/, model interfaces under
  src/app/core/models/, and route entries in app.routes.ts guarded by authGuard.
  Angular 21 standalone components, signals, inject() DI, zoneless change detection,
  PrimeNG 21 + Tailwind CSS v4 (as the Planner app). Use when adding a new page or section.
paths: Frontend/Angular/**
---

# DDD Frontend Feature (Angular)

Scaffolds a new feature end-to-end in the Angular 21 SPA: model interfaces, an API service, lazy-loaded standalone list/detail components, and guarded routes. Mirror the live `patients` feature (`src/app/features/patients/`, `src/app/core/services/patient-api.ts`).

## Architecture

- **Standalone components** only (no NgModules). Each declares its own `imports` array and uses `changeDetection: ChangeDetectionStrategy.OnPush` (the app is zoneless — `provideZonelessChangeDetection()`).
- **State via signals** (`signal`, `computed`); **DI via `inject()`** (not constructor params), services as `private` fields.
- **Services don't subscribe** — they return `Observable`s; components subscribe.
- Path aliases (tsconfig): `@core/*` → `app/core/*`, `@features/*` → `app/features/*`, `@shared/*` → `app/shared/*`, `@env/*` → `environments/*`.
- Layout: shared/singleton code lives in `core/` (`services/`, `models/`, `guards/`, `interceptors/`, `constants/`, `layout/`); routed feature components live in `features/<feature>/<component>/`; cross-feature DTOs in `shared/models/`.
- Routes are lazy (`loadComponent: () => import(...).then(m => m.Component)`) in `src/app/app.routes.ts`, guarded with `canActivate: [authGuard]`.
- **UI**: PrimeNG 21 (one module per import, e.g. `import { TableModule } from 'primeng/table'`) styled with Tailwind CSS v4 and the design tokens from `src/styles.css` (`bg-card`, `border-line`, `text-ink-muted`, `shadow-soft`; cards are `rounded-xl border border-line bg-card p-4 shadow-soft`). Theme: `core/theme/scheduling-preset.ts`; add the Aura theme of any new PrimeNG component there. Icons: primeicons (`pi pi-*`). No component `.css` files: Tailwind classes in the template.
- **Feedback**: `Notifier` (`core/services/notifier.ts`, PrimeNG toast) for success/failure, `apiErrorMessages(error)` (`core/services/api-error.ts`) to turn an API error into messages, `<app-form-errors [messages]="errors()" />` to show them on the page, `confirmDanger(...)` (`core/forms/confirm.ts`) before a destructive action. `<p-toast>` and `<p-confirmdialog>` live in `core/layout/app-layout`.
- Auth is cookie/BFF — the SPA never sees tokens; `authInterceptor` adds `withCredentials` + `X-Requested-With` and redirects on 401. New services just call the API; the interceptor handles auth.

## Step 1 — Clarify scope
- Feature name (kebab-case for files/folders, e.g. `appointments`).
- List view, detail view, or both?
- Which backend endpoint(s) and which WebApi (`schedulingApiUrl` / `billingApiUrl` in `@env/environment`)?
- Any role-gated actions (Admin/Doctor/Nurse)?
- Need a create/edit form? If yes, run `ddd-frontend-form` after scaffolding.

## Step 2 — Model interfaces

`src/app/core/models/<feature>.model.ts`:

```typescript
import { SuccessOrFailureResponse } from '@shared/models/success-or-failure-response.model';

export interface <Feature> {
  id: string;
  name: string;
  status: string; // e.g. "Active" | "Suspended"
}

export interface Create<Feature>Request {
  name: string;
  status: string;
}

export interface Create<Feature>Response extends SuccessOrFailureResponse {
  <feature>Id: string;
}

export interface <Feature>FilterParams {
  status?: string;
}
```

`SuccessOrFailureResponse` (`@shared/models`) maps to the backend `SuccessOrFailureDto` (`{ success, message }`).

## Step 3 — API service

`src/app/core/services/<feature>-api.ts`:

```typescript
import { HttpClient, HttpParams } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { environment } from '@env/environment';
import { Observable } from 'rxjs';
import { SuccessOrFailureResponse } from '@shared/models/success-or-failure-response.model';
import { <Feature>, Create<Feature>Request, Create<Feature>Response, <Feature>FilterParams } from '@core/models/<feature>.model';

@Injectable({ providedIn: 'root' })
export class <Feature>Api {
  private http = inject(HttpClient);
  private baseUrl = `${environment.schedulingApiUrl}/api/<feature>s`;

  getAll(params?: <Feature>FilterParams): Observable<<Feature>[]> {
    let httpParams = new HttpParams();
    if (params?.status) httpParams = httpParams.set('status', params.status);
    return this.http.get<<Feature>[]>(this.baseUrl, { params: httpParams });
  }

  getById(id: string): Observable<<Feature>> {
    return this.http.get<<Feature>>(`${this.baseUrl}/${id}`);
  }

  create(request: Create<Feature>Request): Observable<Create<Feature>Response> {
    return this.http.post<Create<Feature>Response>(this.baseUrl, request);
  }

  suspend(id: string): Observable<SuccessOrFailureResponse> {
    return this.http.post<SuccessOrFailureResponse>(`${this.baseUrl}/${id}/suspend`, null);
  }

  delete(id: string): Observable<SuccessOrFailureResponse> {
    return this.http.delete<SuccessOrFailureResponse>(`${this.baseUrl}/${id}`);
  }
}
```

Use `billingApiUrl` instead of `schedulingApiUrl` for a Billing-context feature.

## Step 4 — List component

Mirror `features/patients/patient-list`. `src/app/features/<feature>/<feature>-list/<feature>-list.ts`:

```typescript
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ButtonModule } from 'primeng/button';
import { TableModule } from 'primeng/table';
import { <Feature> } from '@core/models/<feature>.model';
import { apiErrorMessages } from '@core/services/api-error';
import { <Feature>Api } from '@core/services/<feature>-api';
import { FormErrors } from '@shared/components/form-errors/form-errors';

@Component({
  selector: 'app-<feature>-list',
  imports: [RouterLink, ButtonModule, TableModule, FormErrors],
  templateUrl: './<feature>-list.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class <Feature>List {
  private api = inject(<Feature>Api);

  protected readonly items = signal<<Feature>[]>([]);
  protected readonly loading = signal(true);
  protected readonly errors = signal<string[]>([]);

  constructor() {
    this.load();
  }

  private load(): void {
    this.loading.set(true);
    this.errors.set([]);
    this.api.getAll().subscribe({
      next: (items) => {
        this.items.set(items);
        this.loading.set(false);
      },
      error: (error: unknown) => {
        this.loading.set(false);
        this.errors.set(apiErrorMessages(error));
      },
    });
  }
}
```

`<feature>-list.html`:

```html
<section class="flex flex-col gap-4">
  <div class="flex flex-wrap items-center justify-between gap-3">
    <h1 class="text-2xl"><Feature>s</h1>
    <p-button label="Create" icon="pi pi-plus" routerLink="/<feature>s/create" />
  </div>

  <app-form-errors [messages]="errors()" />

  <div class="overflow-hidden rounded-xl border border-line bg-card shadow-soft">
    <p-table [value]="items()" [loading]="loading()" dataKey="id">
      <ng-template #header>
        <tr><th>Name</th><th>Status</th><th class="w-24"></th></tr>
      </ng-template>
      <ng-template #body let-row>
        <tr>
          <td>{{ row.name }}</td>
          <td>{{ row.status }}</td>
          <td class="text-right"><p-button label="View" [text]="true" [routerLink]="['/<feature>s', row.id]" /></td>
        </tr>
      </ng-template>
      <ng-template #emptymessage>
        <tr><td colspan="3" class="p-6 text-center text-ink-muted">Nothing found.</td></tr>
      </ng-template>
    </p-table>
  </div>
</section>
```

Status badges: `<p-tag [value]="row.status" [severity]="...">`; for patients the mapping is `core/constants/patient-status.ts`.

## Step 5 — Detail component (with role-gated actions)

Mirror `features/patients/patient-detail`. The route id arrives as an input (`withComponentInputBinding()` in `app.config.ts`):

```typescript
import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { ConfirmationService } from 'primeng/api';
import { ButtonModule } from 'primeng/button';
import { ProgressSpinnerModule } from 'primeng/progressspinner';
import { AppRoles } from '@core/constants/approles';
import { confirmDanger } from '@core/forms/confirm';
import { <Feature> } from '@core/models/<feature>.model';
import { apiErrorMessages } from '@core/services/api-error';
import { AuthService } from '@core/services/auth';
import { Notifier } from '@core/services/notifier';
import { <Feature>Api } from '@core/services/<feature>-api';
import { FormErrors } from '@shared/components/form-errors/form-errors';

@Component({
  selector: 'app-<feature>-detail',
  imports: [RouterLink, ButtonModule, ProgressSpinnerModule, FormErrors],
  templateUrl: './<feature>-detail.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class <Feature>Detail {
  private api = inject(<Feature>Api);
  private router = inject(Router);
  private notifier = inject(Notifier);
  private confirmation = inject(ConfirmationService);
  private auth = inject(AuthService);

  readonly id = input.required<string>();

  protected readonly item = signal<<Feature> | null>(null);
  protected readonly loading = signal(true);
  protected readonly errors = signal<string[]>([]);
  protected readonly canDelete = computed(() => this.auth.hasRole(AppRoles.Admin));

  constructor() {
    effect(() => {
      const id = this.id();
      untracked(() => this.load(id));
    });
  }

  protected confirmDelete(item: <Feature>): void {
    confirmDanger(this.confirmation, { header: 'Delete', message: `Delete ${item.name}?`, acceptLabel: 'Delete' }, () =>
      this.api.delete(item.id).subscribe({
        next: (r) => {
          if (r.success) {
            this.notifier.success(r.message);
            void this.router.navigate(['/<feature>s']);
          } else {
            this.notifier.error(r.message);
          }
        },
        error: (error: unknown) => this.notifier.error(apiErrorMessages(error).join(' ')),
      }),
    );
  }

  private load(id: string): void {
    this.loading.set(true);
    this.api.getById(id).subscribe({
      next: (item) => {
        this.item.set(item);
        this.loading.set(false);
      },
      error: (error: unknown) => {
        this.loading.set(false);
        this.errors.set(apiErrorMessages(error));
      },
    });
  }
}
```

`<feature>-detail.html`:

```html
<section class="flex flex-col gap-4">
  <a routerLink="/<feature>s" class="text-sm text-ink-muted hover:text-ink"><i class="pi pi-arrow-left text-xs"></i> Back</a>
  <app-form-errors [messages]="errors()" />
  @if (loading()) {
    <div class="flex justify-center py-12"><p-progressspinner /></div>
  } @else if (item(); as f) {
    <h1 class="text-2xl">{{ f.name }}</h1>
    <dl class="grid gap-x-6 gap-y-3 rounded-xl border border-line bg-card p-4 shadow-soft sm:grid-cols-[10rem_1fr]">
      <dt class="text-sm font-medium text-ink-muted">Status</dt>
      <dd class="m-0">{{ f.status }}</dd>
    </dl>
    @if (canDelete()) {
      <p-button label="Delete" icon="pi pi-trash" severity="danger" [outlined]="true" (onClick)="confirmDelete(f)" />
    }
  }
</section>
```

Role gating: `AuthService.hasRole(role)` + `computed()` signals drive `@if` blocks. Role constants are in `@core/constants/approles` (`AppRoles.Admin`, `.Doctor`). UI gating is convenience only — the API's `UserValidator` is the real enforcement.

## Step 6 — Register routes

Add to the `children` of the `AppLayout` route in `src/app/app.routes.ts` (the layout holds the navbar, toast and confirm dialog and is lazy-loaded to keep the initial bundle small):

```typescript
{
  path: '<feature>s',
  title: '<Feature>s',
  canActivate: [authGuard],
  loadComponent: () => import('./features/<feature>/<feature>-list/<feature>-list').then((m) => m.<Feature>List),
},
{
  path: '<feature>s/create',
  title: 'Create <feature>',
  canActivate: [authGuard],
  canDeactivate: [unsavedChangesGuard],
  loadComponent: () => import('./features/<feature>/create-<feature>/create-<feature>').then((m) => m.Create<Feature>),
},
{
  path: '<feature>s/:id',
  title: '<Feature>',
  canActivate: [authGuard],
  loadComponent: () => import('./features/<feature>/<feature>-detail/<feature>-detail').then((m) => m.<Feature>Detail),
},
```

Order matters — put the static `create` path **before** the `:id` param route. `canDeactivate: [unsavedChangesGuard]` needs a create component that extends `FormComponent` (it calls the component's `confirmLeave`); drop the line when the feature has no form. For role-restricted pages use the parameterized `roleGuard('Admin')` factory instead of `authGuard`.

## Step 7 — Navigation

Add a link in the navbar (`src/app/core/layout/navbar/navbar.html`), styled like the Patients link (`routerLinkActive="bg-accent-soft text-primary-700"`).

## Step 8 — Verify

```
cd Frontend\Angular\Scheduling.AngularApp
npm run build
npm run test
```

Fix template/type errors (the build runs the template type check). Add specs in the style of `patient-list.spec.ts` and `patient-detail.spec.ts` (`provideZonelessChangeDetection()`, the API mocked with `vi.fn`, `await fixture.whenStable()`). If the feature needs a form, run `ddd-frontend-form`. Exercise the golden path with `npm start` (needs the dev SSL certs — see the app's setup docs).
