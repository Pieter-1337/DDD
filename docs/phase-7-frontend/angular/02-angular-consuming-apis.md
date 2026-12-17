# Angular — Consuming APIs

## Overview

This document covers how Angular applications consume backend APIs using HttpClient, including service architecture, RxJS patterns, CORS configuration, the auth interceptor, and error handling. We'll implement the Patient API service that communicates with the Scheduling.WebApi.

---

## How Angular Calls APIs

Angular uses the `HttpClient` service from `@angular/common/http` to make HTTP requests:

- **Returns RxJS Observables** — HTTP calls are lazy and don't execute until subscribed
- **CORS Configuration** — In development, CORS is configured on the backend to allow cross-origin requests from Angular
- **Environment Files** — In production, configure the base URL via environment files
- **Automatic JSON Parsing** — Request and response bodies are automatically serialized/deserialized

### HttpClient Setup

The `HttpClient` is provided in `app.config.ts` (`src/app/app.config.ts`):

```typescript
import { provideHttpClient, withInterceptors } from '@angular/common/http';

export const appConfig: ApplicationConfig = {
  providers: [
    provideHttpClient(withInterceptors([authInterceptor])),
    // ... other providers
  ]
};
```

`withInterceptors([...])` registers functional interceptors. This project uses one, `authInterceptor`, described below. Class-based interceptors (`withInterceptorsFromDi()`) are not used here; add a functional interceptor to the array when you need another one.

### Auth Interceptor

**File**: `src/app/core/interceptors/auth.interceptor.ts` (trimmed)

```typescript
export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const authService = inject(AuthService);

  const authReq = req.clone({
    withCredentials: true,
    setHeaders: { 'X-Requested-With': 'XMLHttpRequest' }
  });

  return next(authReq).pipe(
    catchError((error: HttpErrorResponse) => {
      if (error.status === 401) {
        authService.login();
        return EMPTY;
      }
      return throwError(() => error);
    }));
};
```

- Every request sends cookies (`withCredentials`) and the `X-Requested-With` header. The API then answers 401 for AJAX calls instead of redirecting to IdentityServer, which would fail under CORS.
- A 401 starts the login redirect and cancels the request (`EMPTY`), so the caller never sees it.
- Other errors, including 403, go to the caller unchanged. Components turn them into messages (see "Showing API Errors" below).

---

## Shared Response Model

The backend uses a common `SuccessOrFailureDto` base class for command responses. Define its TypeScript equivalent in `shared/` so it can be reused across bounded contexts (Scheduling, Billing, etc.).

**File**: `src/app/shared/models/success-or-failure-response.model.ts`

```typescript
/**
 * Base response for commands that return success/failure.
 * Maps to BuildingBlocks.Application.Dtos.SuccessOrFailureDto on the backend.
 */
export interface SuccessOrFailureResponse {
  success: boolean;
  message: string;
}
```

---

## Patient Model

Define TypeScript interfaces that match the backend DTOs.

**File**: `src/app/core/models/patient.model.ts`

```typescript
import { SuccessOrFailureResponse } from '@shared/models/success-or-failure-response.model';

/**
 * Patient entity returned from API
 */
export interface Patient {
  id: string;
  firstName: string;
  lastName: string;
  email: string;
  dateOfBirth: string;  // ISO 8601 date string
  status: string;       // "Active" | "Suspended" | "Deleted"
}

/**
 * Request model for creating a new patient
 */
export interface CreatePatientRequest {
  firstName: string;
  lastName: string;
  email: string;
  dateOfBirth: string;  // yyyy-MM-dd format
  status: string;
}

/**
 * Response from CreatePatient command
 */
export interface CreatePatientResponse extends SuccessOrFailureResponse {
  patientId: string;
}

/**
 * Query parameters for filtering patients
 */
export interface PatientFilterParams {
  status?: string;
}
```

**Key Points**:
- Match property names exactly to backend DTOs (case-sensitive)
- Use `string` for dates — convert to/from `Date` objects in components as needed
- Include optional properties with `?` for nullable fields
- Document interfaces with JSDoc comments for IDE IntelliSense

---

### Generate Files

Generate the API service from the Angular CLI (run from the `Scheduling.AngularApp/` root):

```bash
ng generate service core/services/patient-api
```

This scaffolds the service's `.ts` file with the `@Injectable({ providedIn: 'root' })` decorator. The model file (`patient.model.ts`) is created manually since it only contains TypeScript interfaces.

The notification helper is not generated. `Notifier` (`src/app/core/services/notifier.ts`) is written by hand and listed in the `providers` of `app.config.ts` (see "Notifier" below). If you generate it with the CLI, the generator adds `providedIn: 'root'` instead of the `@Injectable()` form the project uses, so replace the decorator with the project's version.

---

## Patient API Service

Services in Angular are singletons that encapsulate API communication logic.

**File**: `src/app/core/services/patient-api.ts`

```typescript
import { HttpClient, HttpParams } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { CreatePatientRequest, CreatePatientResponse, Patient, PatientFilterParams } from '@core/models/patient.model';
import { environment } from '@env/environment';
import { SuccessOrFailureResponse } from '@shared/models/success-or-failure-response.model';
import { Observable } from 'rxjs';

@Injectable({
  providedIn: 'root',
})
export class PatientApi {
  private http = inject(HttpClient);
  private baseUrl = `${environment.schedulingApiUrl}/api/patients`;

  getAll(params?: PatientFilterParams): Observable<Patient[]> {
    let httpParams = new HttpParams();

    if (params?.status) {
      httpParams = httpParams.set('status', params.status);
    }

    return this.http.get<Patient[]>(this.baseUrl, { params: httpParams });
  }

  getById(id: string): Observable<Patient> {
    return this.http.get<Patient>(`${this.baseUrl}/${id}`);
  }

  create(request: CreatePatientRequest): Observable<CreatePatientResponse> {
    return this.http.post<CreatePatientResponse>(this.baseUrl, request);
  }

  suspend(id: string): Observable<SuccessOrFailureResponse> {
    return this.http.post<SuccessOrFailureResponse>(`${this.baseUrl}/${id}/suspend`, null);
  }

  activate(id: string): Observable<SuccessOrFailureResponse> {
    return this.http.post<SuccessOrFailureResponse>(`${this.baseUrl}/${id}/activate`, null);
  }

  delete(id: string): Observable<SuccessOrFailureResponse> {
    return this.http.delete<SuccessOrFailureResponse>(`${this.baseUrl}/${id}`);
  }
}
```

The real file has a JSDoc comment on each method; the snippet omits them.

**Design Decisions**:
- Use `inject()` function instead of constructor injection (Angular 14+ style)
- All methods return `Observable<T>` — never subscribe inside the service
- Use `HttpParams` to build query strings safely
- Pass `null` as body for POST requests that don't require a body
- `providedIn: 'root'` makes the service a singleton

---

## RxJS Basics for API Calls

### What is an Observable?

An `Observable` is a lazy stream of values. HTTP calls emit one value (the response) then complete.

```typescript
// Observable is lazy — this does NOT make the HTTP call
const patients$ = this.patientApi.getAll();

// Subscribing triggers the HTTP call
patients$.subscribe(patients => {
  console.log('Received patients:', patients);
});
```

### Common RxJS Operators

Use `pipe()` to chain operators that transform or handle the observable stream:

```typescript
import { map, catchError, tap } from 'rxjs/operators';
import { of } from 'rxjs';

this.patientApi.getAll().pipe(
  tap(patients => console.log('Raw response:', patients)),  // Side effect (logging)
  map(patients => patients.filter(p => p.status === 'Active')),  // Transform
  catchError(error => {
    console.error('Failed to load patients', error);
    return of([]);  // Return empty array on error
  })
).subscribe(activePatients => {
  this.patients.set(activePatients);
});
```

| Operator | Purpose | Example |
|----------|---------|---------|
| `map()` | Transform each emitted value | `map(patients => patients.length)` |
| `tap()` | Side effects without changing value | `tap(data => console.log(data))` |
| `catchError()` | Handle errors and return fallback | `catchError(() => of([]))` |
| `switchMap()` | Map to new observable, cancel previous | Used for dependent requests |
| `filter()` | Emit only if predicate is true | `filter(p => p.status === 'Active')` |

### Subscribing in Components

HTTP observables auto-complete after one emission, so they don't leak. For long-lived streams (e.g., WebSocket, interval), use `takeUntilDestroyed()` to clean up. Two common patterns:

**Pattern 1: Signal (Recommended)**
```typescript
export class PatientList {
  private api = inject(PatientApi);
  protected readonly patients = signal<Patient[]>([]);

  constructor() {
    this.api.getAll().subscribe(patients => this.patients.set(patients));
  }
}
```

Signals are the modern Angular 17+ approach and work naturally with the `@if` / `@for` control flow used throughout this project. Components are `ChangeDetectionStrategy.OnPush` and the app runs zoneless, so a signal is what tells the view to update.

**Pattern 2: Async Pipe (Legacy)**
```typescript
// Component
patients$ = this.patientApi.getAll();

// Template
@for (patient of patients$ | async; track patient.id) {
  <div>{{ patient.firstName }}</div>
}
```

The async pipe was the go-to pattern before signals. It auto-subscribes/unsubscribes in the template, but requires `| async` on every binding — signals are simpler.

---

## CORS Configuration

### Why CORS is Needed

- **Angular dev server**: Runs on `https://localhost:7003` (via Aspire)
- **Backend API**: Runs on an HTTPS port (check Aspire dashboard or `launchSettings.json`)
- **Different Origins**: Different protocols, domains, or ports = cross-origin request
- **Browser Security**: Browsers block cross-origin requests by default
- **Solution**: Configure CORS on the backend to allow requests from the Angular origin

### Configure CORS on Backend

Add CORS policy in `Program.cs` for both `Scheduling.WebApi` and `Billing.WebApi`:

```csharp
// Origins come from configuration (Cors:AllowedOrigins in appsettings.json)
var corsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["https://localhost:7003", "https://localhost:7004", "https://localhost:7010"];

builder.Services.AddCors(options =>
{
    options.AddPolicy("Spa", policy => policy
        .WithOrigins(corsOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials());
});

// ... other service registrations

var app = builder.Build();

// Apply CORS middleware (before UseAuthentication / UseAuthorization)
app.UseCors("Spa");

// ... other middleware
```

**Key Points**:
- `WithOrigins(corsOrigins)` — Allow requests from the Angular origins (`https://localhost:7003` is the Aspire port)
- `AllowAnyHeader()` — Allow all HTTP headers (Authorization, Content-Type, etc.)
- `AllowAnyMethod()` — Allow all HTTP methods (GET, POST, PUT, DELETE)
- `AllowCredentials()` — Required. The interceptor sends `withCredentials: true`, and the browser only accepts cookies on a cross-origin response that allows credentials. Note that `AllowCredentials()` cannot be combined with `AllowAnyOrigin()`, which is one more reason to list origins
- `UseCors()` must be called **before** `UseAuthorization()` in the middleware pipeline
- Apply this configuration to **both** `Scheduling.WebApi` and `Billing.WebApi`

### Verify CORS is Working

1. Start backend API (via Aspire or directly)
2. Start Angular dev server: (via Aspire or directly)
3. Open browser console (F12)
4. Make an API call from Angular
5. Verify:
   - No CORS errors in console
   - Network tab shows successful responses
   - Response headers include `Access-Control-Allow-Origin: https://localhost:7003` and `Access-Control-Allow-Credentials: true`

---

## Environment Configuration

For production builds, use environment files to configure the base URL.

### Development Environment

**File**: `src/environments/environment.ts`

```typescript
export const environment = {
  production: false,
  schedulingApiUrl: 'https://localhost:7001', // Scheduling.WebApi
  billingApiUrl: 'https://localhost:7002',    // Billing.WebApi
};
```

### Production Environment

**File**: `src/environments/environment.prod.ts`

```typescript
export const environment = {
  production: true,
  schedulingApiUrl: 'https://scheduling-api.yourdomain.com',
  billingApiUrl: 'https://billing-api.yourdomain.com',
};
```

### Use Environment in Service

```typescript
import { environment } from '@env/environment';

@Injectable({ providedIn: 'root' })
export class PatientApi {
  private http = inject(HttpClient);
  private baseUrl = `${environment.schedulingApiUrl}/api/patients`;

  // ... methods
}
```

### Build for Production

```bash
# Build with production environment
ng build --configuration production

# Output will use environment.prod.ts values
```

---

## Angular HttpClient vs Blazor HttpClient

Understanding the differences helps when working in both ecosystems:

| Aspect | Blazor HttpClient | Angular HttpClient |
|--------|------------------|-------------------|
| **Language** | C# | TypeScript |
| **Return Type** | `Task<T>` | `Observable<T>` |
| **Lazy Execution** | No (executes immediately) | Yes (executes on subscribe) |
| **Registration** | `builder.Services.AddHttpClient<T>()` | `provideHttpClient()` in `app.config.ts` |
| **Base URL** | Aspire service discovery / configuration | Environment config + CORS (dev) / environment (prod) |
| **CORS** | No issues (server-to-server) | CORS configured on backend |
| **Error Handling** | try/catch | `catchError` operator or the `error` callback of `subscribe` |
| **Serialization** | System.Text.Json (automatic) | Automatic JSON parsing |
| **Streaming** | `IAsyncEnumerable<T>` | Observables support streaming naturally |
| **Cancellation** | `CancellationToken` | `takeUntil()` operator or unsubscribe |
| **Testing** | Mock with Moq | Mock with Vitest `vi.fn()` (the project's test runner) |

**Key Insight**: Blazor's `Task` is eager (starts immediately), while Angular's `Observable` is lazy (starts on subscribe). This makes Observables more composable but requires explicit subscription.

---

## Notifier and API Errors

### Centralised User Feedback

Components show toasts through one wrapper instead of configuring PrimeNG's `MessageService` in each place.

**File**: `src/app/core/services/notifier.ts`

```typescript
import { Injectable, inject } from '@angular/core';
import { MessageService } from 'primeng/api';

/** Toasts (PrimeNG MessageService); `<p-toast>` lives in the app shell. */
@Injectable()
export class Notifier {
  private messages = inject(MessageService);

  success(detail: string): void {
    this.messages.add({ severity: 'success', summary: 'Done', detail, life: 3000 });
  }

  error(detail: string): void {
    this.messages.add({ severity: 'error', summary: 'Failed', detail, life: 6000 });
  }
}
```

Components inject `Notifier` and call `success()` or `error()` — no repeated config. `Notifier` is `@Injectable()` without `providedIn`: it is provided once in `app.config.ts` (`providers: [..., Notifier]`), next to `MessageService`.

`<p-toast>` and `<p-confirmdialog>` are not in each page. They sit once in the lazy `AppLayout` shell (`src/app/core/layout/app-layout/app-layout.ts`), which every page route is a child of.

### Showing API Errors

The backend returns failures as `ValidationErrorWrapper` bodies: `{ errors: [{ code, message }] }`. The wrapper answers 400 by default, and 403 for `ERR_FORBIDDEN`. `apiErrorMessages()` turns any thrown error into the list of messages to show.

**File**: `src/app/core/services/api-error.ts` (behaviour)

- Status 0 (server not reachable) gives `NETWORK_ERROR_MESSAGE`.
- Any `HttpErrorResponse` whose body has an `errors` array is read, whatever its status. The code does not check the status. Each `code` is looked up in `API_ERROR_MESSAGES` (`core/constants/api-error-messages.ts`). A code without a UI text shows the server's `message`. Duplicates are removed.
- Anything else gives `FALLBACK_ERROR_MESSAGE`.

This backend does not produce 409, so the code does not list it. The body shape is the test, so a new status that uses the wrapper works without a code change.

Two things the code does not do: a 401 never reaches `apiErrorMessages()` (the interceptor handles it), and a 500 shows the fallback text, not the server's message.

```typescript
apiErrorMessages(error)   // e.g. ['You do not have permission to do this.']
```

Keep the UI texts in `API_ERROR_MESSAGES` only where the server message is not fit for the screen. A new error code needs no code change if its server message is acceptable.

### Displaying Errors in a Component

Keep the errors in a signal and render them with `<app-form-errors>` (`src/app/shared/components/form-errors/form-errors.ts`). It renders nothing while the list is empty; otherwise it wraps a plain `<ul>` in a `<div role="alert">`.

A minimal load with a `subscribe` callback. The live `PatientList` uses a `toObservable()` + `switchMap` stream instead (doc 03), so a filter change cancels the older request:

```typescript
export class PatientsExample {
  private api = inject(PatientApi);

  protected readonly patients = signal<Patient[]>([]);
  protected readonly loading = signal(true);
  protected readonly errors = signal<string[]>([]);

  load(): void {
    this.loading.set(true);
    this.errors.set([]);
    this.api.getAll().subscribe({
      next: (patients) => {
        this.patients.set(patients);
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

```html
<app-form-errors [messages]="errors()" />
```

Errors from a command (a `SuccessOrFailureResponse` with `success: false`) go through `Notifier.error(response.message)` instead, as in `patient-detail.ts`.

> **Production note:** For this learning project, each component handles its own errors. A production app would often move the mapping into an interceptor, so components only handle the success path.

### Global Error Interceptor (Illustration)

Interceptors are a good place for cross-cutting logging. This is not in the project; it shows the shape of a second functional interceptor, which you would add to the `withInterceptors([...])` array:

```typescript
import { HttpInterceptorFn } from '@angular/common/http';
import { catchError } from 'rxjs/operators';

export const errorInterceptor: HttpInterceptorFn = (req, next) => {
  return next(req).pipe(
    catchError(error => {
      console.error('Global error:', error);
      throw error;
    })
  );
};

// app.config.ts
provideHttpClient(withInterceptors([authInterceptor, errorInterceptor]))
```

---

## Complete Example: Patient List Component

The working component is `src/app/features/patients/patient-list/patient-list.ts`, shown in full in [03-angular-components-and-routing.md](./03-angular-components-and-routing.md#patient-list-component). The parts that matter for API consumption are:

- `PatientApi` is injected with `inject()`, not a constructor parameter.
- The loading flag and the error list are signals; the template reads them with `loading()` and `errors()`.
- Each request sets the loading flag, subscribes, and maps the error with `apiErrorMessages()`.
- Filtering calls the API again with a new `status` parameter. It does not filter the array on the client.

---

## Verification Checklist

- [ ] Patient model interfaces defined (`patient.model.ts`)
- [ ] PatientApi created with all CRUD methods
- [ ] All service methods return `Observable<T>`
- [ ] `inject()` function used instead of constructor injection
- [ ] `authInterceptor` registered with `provideHttpClient(withInterceptors([...]))`
- [ ] CORS configured on backend APIs (`Program.cs`)
- [ ] GetAll works with and without status filter
- [ ] GetById returns patient data
- [ ] Create posts data and returns response with validation errors
- [ ] Suspend and Activate call correct endpoints
- [ ] API errors shown through `apiErrorMessages()` and `<app-form-errors>`
- [ ] `Notifier` provided in `app.config.ts` and used for toasts
- [ ] Environment files configured for dev/prod
- [ ] Signals used in component for reactive state
- [ ] Loading and error states displayed in UI
- [ ] API requests succeed without CORS errors in browser console

---

## Navigation

- **Previous**: [01-angular-project-setup.md](./01-angular-project-setup.md)
- **Next**: [03-angular-components-and-routing.md](./03-angular-components-and-routing.md)
- **Up**: [Phase 7 Index](../00-frontend-overview.md)
