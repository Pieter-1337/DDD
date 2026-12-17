# Angular Project Setup

> **Track:** This is the Angular track. Both Blazor and Angular build the same patient management UI — choose whichever framework you want to learn. Building both enables the BFF pattern exploration in Phase 9.

> **Note (UI library):** The app moved from Angular Material to **PrimeNG 21 with Tailwind CSS v4**, to match the Vue track (PrimeVue + Tailwind) and the Planner app. The shared form code in `core/forms` is kept in sync with the Planner app's copy (see doc 04).

## Purpose

This guide walks through setting up an Angular standalone component application to consume the Scheduling and Billing APIs. By implementing the same patient management UI in both Blazor and Angular, you gain:

- **Framework comparison** - C# component model vs TypeScript declarative templates
- **API design validation** - Same REST APIs consumed by different clients
- **BFF pattern foundation** - Two frontends enable future exploration of Backend for Frontend patterns
- **TypeScript experience** - Complements C# skills with modern JavaScript ecosystem

---

## Why Angular as an Alternative?

### Learning Value

| Aspect | Blazor Server | Angular |
|--------|--------------|---------|
| **Language** | C# (familiar) | TypeScript (new paradigm) |
| **Rendering** | Server-side via SignalR | Client-side SPA |
| **State Flow** | Scoped services, event callbacks | RxJS observables, signals |
| **Component Model** | Code-behind classes | Standalone components with decorators |
| **Build Output** | .NET app with Kestrel | Static bundle (JS/CSS) |

### When This Matters

- **Multi-platform teams** - Some teams prefer TypeScript, others C#
- **BFF exploration** - Different frontends justify different aggregation backends
- **Career growth** - Understanding both paradigms makes you a stronger architect
- **Deployment flexibility** - SPAs can be hosted on CDNs, Blazor Server requires app servers

---

## Prerequisites

Before starting, ensure you have:

- [ ] Node.js 20+ installed (`node --version`)
- [ ] npm or pnpm package manager
- [ ] Basic TypeScript knowledge (or willingness to learn)

## Step 1: Install Angular CLI

The Angular CLI is the standard toolchain for creating and managing Angular projects.

```bash
# Install globally (one-time setup)
npm install -g @angular/cli

# Verify installation
ng version
```

Expected output:
```
Angular CLI: 21.x.x
Node: 20.x.x
Package Manager: npm 11.x.x
```

---

## Step 2: Create Angular Project

Navigate to the `Frontend/Angular` directory and create the Angular project with standalone components.

```bash
cd C:\projects\DDD\DDD\Frontend\Angular

# Create project with options:
# - Standalone components (modern Angular)
# - Plain CSS (Tailwind is layered on top in Step 4)
# - Routing enabled
# - SSR disabled (SPA mode)
ng new Scheduling.AngularApp --style=css --routing=true --ssr=false --standalone=true
```

### Project Creation Options

| Option | Value | Purpose |
|--------|-------|---------|
| `--standalone` | `true` | Use standalone components (no NgModules) |
| `--style` | `css` | Global `src/styles.css`. `ng generate` also creates a `.css` file per component; this app deletes them. Use `--inline-style` on `ng generate component` if you want component CSS in the `.ts` instead |
| `--routing` | `true` | Enable Angular Router |
| `--ssr` | `false` | Client-side only (no server-side rendering) |

---

## Step 3: Add to .NET Solution

Angular projects aren't .NET projects, but Visual Studio supports JavaScript/TypeScript projects via `.esproj` files. This lets the Angular project appear in Solution Explorer under the `05. Frontend > Angular` solution folder.

### Step 1: Create the `.esproj` file

The `.esproj` file goes inside the Angular project folder, next to `package.json`. Create it via VS Code or terminal:

**VS Code:** Open `Frontend/Angular/Scheduling.AngularApp/`, right-click in the Explorer panel → New File → name it `Scheduling.AngularApp.esproj`

**Terminal:**
```bash
touch Frontend/Angular/Scheduling.AngularApp/Scheduling.AngularApp.esproj
```

Paste this content:

```xml
<Project Sdk="Microsoft.VisualStudio.JavaScript.Sdk/1.0.4671869">
  <PropertyGroup>
    <StartupCommand>npm start</StartupCommand>
    <JavaScriptTestRoot>src/</JavaScriptTestRoot>
    <JavaScriptTestFramework>Vitest</JavaScriptTestFramework>
    <ShouldRunBuildScript>false</ShouldRunBuildScript>
    <PublishAssetsDirectory>$(DefaultItemExcludes);dist\</PublishAssetsDirectory>
  </PropertyGroup>
</Project>
```

**Note:** The SDK version must be the exact NuGet version, not just `1.0` — MSBuild can't resolve the short version for this SDK. Find the latest version at [nuget.org/packages/Microsoft.VisualStudio.JavaScript.SDK](https://www.nuget.org/packages/Microsoft.VisualStudio.JavaScript.SDK) — use the full version number shown on the page (e.g. `1.0.4671869`).

### Step 2: Add to Solution via Visual Studio

1. Open `DDD.sln` in Visual Studio
2. Right-click the **Angular** folder under **05. Frontend** in Solution Explorer
3. **Add → Existing Project**
4. Browse to `Frontend/Angular/Scheduling.AngularApp/Scheduling.AngularApp.esproj`

The Angular project now appears in Solution Explorer with full file browsing.

**Prerequisite:** The **Node.js development** workload must be installed via the Visual Studio Installer.

### What the `.esproj` does

The `.esproj` is a lightweight project file that tells Visual Studio how to handle the JavaScript project:

| Property | Purpose |
|----------|---------|
| `StartupCommand` | Command VS runs when debugging (`npm start` runs `ng serve`) |
| `JavaScriptTestRoot` | Root directory for test discovery |
| `JavaScriptTestFramework` | Angular 21+ uses Vitest by default (replaces Karma/Jasmine) |
| `ShouldRunBuildScript` | `false` — skip `npm run build` on VS build (Angular CLI handles builds) |
| `PublishAssetsDirectory` | Where production build output goes (`dist/`) |

---

## Step 4: Add PrimeNG and Tailwind CSS

PrimeNG provides the UI components (buttons, tables, selects, dialogs, toasts). Tailwind CSS v4 provides the layout and spacing utilities. PrimeNG's Aura theme is themed through a preset, and Tailwind reads the same colour tokens, so both share one palette.

### Install the packages

These are the packages in `package.json` (versions as pinned there):

```bash
cd Scheduling.AngularApp
npm install primeng@^21.1.10 primeicons @primeuix/themes@^3.1.1 tailwindcss@^4.3.5 @tailwindcss/postcss@^4.3.5 postcss tailwindcss-primeui @fontsource-variable/inter @fontsource-variable/source-serif-4
```

| Package | Role |
|---------|------|
| `primeng` | Components (`p-button`, `p-table`, `p-select`, `p-datepicker`, `p-toast`, ...) |
| `@primeuix/themes` | Aura theme and `definePreset` for the design tokens |
| `primeicons` | Icon font used by `pi pi-*` classes |
| `tailwindcss`, `@tailwindcss/postcss`, `postcss` | Tailwind v4 through PostCSS |
| `tailwindcss-primeui` | Tailwind plugin that exposes PrimeNG tokens as utilities |
| `@fontsource-variable/inter`, `@fontsource-variable/source-serif-4` | Self-hosted fonts (sans for UI, serif for headings) |

### PostCSS config

**File: `.postcssrc.json`**

```json
{ "plugins": { "@tailwindcss/postcss": {} } }
```

### Global styles

**File: `src/styles.css`** (trimmed)

```css
@import 'tailwindcss';
@import 'tailwindcss-primeui';
@import '@fontsource-variable/inter';
@import '@fontsource-variable/source-serif-4';
@import 'primeicons/primeicons.css';

@custom-variant dark (&:where(.app-dark, .app-dark *));

@theme inline {
  --color-card: var(--p-surface-0);
  --color-line: var(--p-surface-200);
  --color-ink: var(--p-surface-950);
  --color-ink-muted: var(--p-surface-600);
  --color-accent: var(--p-primary-500);
  /* ...canvas, subtle, ink-faint, accent-hover, accent-soft */
}

@theme {
  --radius-card: 0.875rem;
  --shadow-soft: 0 1px 2px rgb(20 20 19 / 0.04), 0 4px 16px rgb(20 20 19 / 0.05);
}
```

The `--color-*` names (`bg-card`, `border-line`, `text-ink-muted`, ...) are the same design tokens the Planner app uses. Components use them in templates (for example `class="rounded-xl border border-line bg-card shadow-soft"`). The palette itself lives in the PrimeNG preset, so you change a colour in one place.

`angular.json` lists the stylesheet for the build:

```json
"styles": [
  "src/styles.css"
]
```

### The PrimeNG preset

**File: `src/app/core/theme/scheduling-preset.ts`** (trimmed)

```typescript
import { definePreset } from '@primeuix/themes';
import base from '@primeuix/themes/aura/base';
import button from '@primeuix/themes/aura/button';
import datatable from '@primeuix/themes/aura/datatable';
// ...one import per component the app uses
import * as cssModule from '@primeuix/themes/aura/css';

const Aura = {
  ...base,
  components: { button, confirmdialog, datatable, datepicker, dialog, inputtext, menu, progressspinner, ripple, select, tag, toast },
  css: (cssModule as unknown as { default: string }).default,
};

export const SchedulingPreset = definePreset(Aura, {
  semantic: {
    primary: { 500: '{sky.600}', /* ...scale shifted one step darker */ },
    colorScheme: {
      light: {
        surface: { 0: '#FFFFFF', 50: '{slate.50}', /* ... */ },
        primary: { color: '{primary.500}', contrastColor: '#FFFFFF' },
      },
    },
  },
  components: {
    button: { root: { borderRadius: '{border.radius.lg}' } },
  },
});
```

The preset includes only the components the app uses, which keeps the bundle small.

> **Gotcha:** A PrimeNG component renders unstyled if its Aura theme is missing from `components`. When you add a component (for example `p-checkbox`), import `@primeuix/themes/aura/checkbox` in the preset and add it to `components`.

### Register PrimeNG

**File: `src/app/app.config.ts`** (the PrimeNG part, see Step 9 for the full file)

```typescript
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
MessageService,
ConfirmationService,
```

`MessageService` and `ConfirmationService` are the PrimeNG services behind toasts and confirm dialogs. Components rarely use them directly: `Notifier` (doc 02) wraps `MessageService` for toasts, and `confirmDanger` (`core/forms/confirm.ts`, doc 04) wraps `ConfirmationService` for destructive actions.

---

## Step 5: Project Structure

The Angular project will grow to mirror the domain structure as you work through the subsequent docs. **Do not create these folders manually** — the Angular CLI generates them when you use commands like `ng generate component` and `ng generate service` in later steps.

### End-State Folder Structure (Reference)

The tree below shows what the project looks like after completing all Phase 7 Angular docs:

```
Frontend/Angular/Scheduling.AngularApp/
├── src/
│   ├── app/
│   │   ├── core/                           # Singleton services, core logic, shared form base
│   │   │   ├── constants/
│   │   │   │   ├── api-error-messages.ts   # UI text per API error code
│   │   │   │   ├── approles.ts
│   │   │   │   ├── form-texts.ts           # Texts of the form building blocks
│   │   │   │   └── patient-status.ts       # Status list and p-tag severity
│   │   │   ├── forms/                      # FormComponent base, FormSource factories, unsaved changes
│   │   │   ├── guards/                     # authGuard
│   │   │   ├── interceptors/               # authInterceptor
│   │   │   ├── layout/
│   │   │   │   ├── app-layout/             # Shell: navbar, p-toast, p-confirmdialog
│   │   │   │   └── navbar/
│   │   │   ├── services/
│   │   │   │   ├── auth.ts                 # Login state, login / logout redirects
│   │   │   │   ├── patient-api.ts          # Patient API client
│   │   │   │   ├── api-error.ts            # ValidationErrorWrapper errors -> messages
│   │   │   │   ├── notifier.ts             # Toast helper (success / error)
│   │   │   │   └── viewport.ts             # Mobile / desktop check (used by FormDialog)
│   │   │   ├── testing/                    # Shared test helpers (http-errors.ts)
│   │   │   ├── theme/
│   │   │   │   └── scheduling-preset.ts    # PrimeNG Aura preset
│   │   │   └── models/
│   │   │       ├── patient.model.ts        # Patient TypeScript interfaces
│   │   │       └── user-info.model.ts      # Current user (from /auth/current-user)
│   │   ├── features/                       # Feature-specific components (lazy-loaded)
│   │   │   ├── forbidden/                  # "Access denied" page (route /forbidden)
│   │   │   └── patients/
│   │   │       ├── patient-list/
│   │   │       │   ├── patient-list.ts
│   │   │       │   └── patient-list.html
│   │   │       ├── patient-detail/
│   │   │       │   ├── patient-detail.ts
│   │   │       │   └── patient-detail.html
│   │   │       └── create-patient/
│   │   │           ├── create-patient.ts
│   │   │           └── create-patient.html
│   │   ├── shared/                         # Reusable components and models
│   │   │   ├── components/
│   │   │   │   ├── form-errors/            # Error list for a form or page
│   │   │   │   └── form-dialog/            # Dialog frame for DialogFormComponent
│   │   │   └── models/
│   │   │       └── success-or-failure-response.model.ts
│   │   ├── app.ts                          # Root component (router-outlet only)
│   │   ├── app.routes.ts                   # Route configuration
│   │   └── app.config.ts                   # DI providers
│   ├── environments/
│   │   ├── environment.ts                  # Development config
│   │   └── environment.prod.ts             # Production config
│   ├── styles.css                          # Tailwind, PrimeNG, global tokens
│   └── index.html                          # HTML shell
├── certs/                                  # Local SSL certificates (gitignored)
├── .postcssrc.json                         # Tailwind via PostCSS
├── angular.json                            # Angular CLI config
├── package.json                            # npm dependencies
└── tsconfig.json                           # TypeScript config
```

### Folder Conventions

| Folder | Purpose | Examples |
|--------|---------|----------|
| `core/` | Singleton services, guards, interceptors, theme, the form base | `PatientApi`, `Notifier`, `FormComponent`, `authGuard` |
| `features/` | Feature-specific components and routes | `patients/` |
| `shared/` | Reusable UI components and models | `FormErrors`, `FormDialog` |

Components in this project have no style file (`.css` or `.scss`); the generated ones are deleted. Layout and spacing come from Tailwind classes in the template, and colours from the shared tokens.

---

## Step 6: Configure HTTPS with Self-Signed Certificate

Angular's dev server runs on HTTP by default. To match the backend APIs (which use HTTPS) and avoid mixed-content issues, configure HTTPS using a locally-trusted certificate generated with [mkcert](https://github.com/FiloSottile/mkcert).

### Install mkcert

```bash
# Windows (via Chocolatey)
choco install mkcert

# Or via Scoop
scoop install mkcert
```

Then install the local CA (one-time, adds to your system's trust store):

```bash
mkcert -install
```

### Generate Certificates

From the Angular project root:

```bash
cd Frontend/Angular/Scheduling.AngularApp
mkdir certs
mkcert -cert-file certs/local-cert.pem -key-file certs/local-key.pem localhost "*.localhost"
```

This creates:
- `certs/local-cert.pem` — the certificate
- `certs/local-key.pem` — the private key

### Configure Angular to Use HTTPS

**File: `angular.json`** — add SSL options to the `serve` section:

```json
"serve": {
  "builder": "@angular/build:dev-server",
  "options": {
    "ssl": true,
    "sslKey": "certs/local-key.pem",
    "sslCert": "certs/local-cert.pem"
  },
  ...
}
```

### Add Certificate Validation Script

**File: `package.json`** — add a `check-certs` script and update `start` to validate certs exist:

```json
"scripts": {
  "check-certs": "IF NOT EXIST certs\\local-key.pem (echo Error: local-key.pem not found. Run mkcert to generate certificates. See docs. & exit /b 1)",
  "start": "npm run check-certs && ng serve",
  "start-aspire": "npm run check-certs && ng serve --port %PORT%",
  ...
}
```

### Exclude Certificates from Git

**File: `.gitignore`** — add to the Angular project's `.gitignore`:

```
# SSL certificates (generated locally via mkcert)
certs/*
!certs/README.md
```

### Add Certificate Instructions for Other Developers

**File: `certs/README.md`**

Create a README so other developers know how to generate their own certificates:

```markdown
# Local Development Certificates

This folder contains locally-trusted SSL certificates for HTTPS development.

## Setup

1. Install mkcert: `choco install mkcert` (or `scoop install mkcert`)
2. Install the local CA: `mkcert -install`
3. Generate certificates from the project root:
   mkcert -cert-file certs/local-cert.pem -key-file certs/local-key.pem localhost "*.localhost"
Files must be named exactly `local-cert.pem` and `local-key.pem`.
```

### Result

Angular dev server now runs with a trusted certificate and we can use https

---

## Step 7: Standardize API Ports

By default, .NET scaffolds random ports in `launchSettings.json`. Standardize them so the Angular `environment.ts` works consistently for everyone who clones the project.

Update both API projects:

**File: `WebApplications/Scheduling.WebApi/Properties/launchSettings.json`**

```json
"http": {
  "applicationUrl": "http://localhost:5001"
},
"https": {
  "applicationUrl": "https://localhost:7001;http://localhost:5001"
}
```

**File: `WebApplications/Billing.WebApi/Properties/launchSettings.json`**

```json
"http": {
  "applicationUrl": "http://localhost:5002"
},
"https": {
  "applicationUrl": "https://localhost:7002;http://localhost:5002"
}
```

| Service | HTTPS | HTTP |
|---------|-------|------|
| Scheduling.WebApi | `https://localhost:7001` | `http://localhost:5001` |
| Billing.WebApi | `https://localhost:7002` | `http://localhost:5002` |
| Angular | `https://localhost:7003` | - |

---

## Step 8: Configure CORS

Angular's dev server runs on a different port than the backend APIs (e.g., `https://localhost:7003` for Angular, `https://localhost:7001` for Scheduling API). This creates a cross-origin scenario that requires CORS (Cross-Origin Resource Sharing) configuration on the backend.

### Why CORS is Needed

When the Angular app on `https://localhost:7003` makes HTTP requests to the API on `https://localhost:7001`, browsers enforce the same-origin policy and block the requests unless the API explicitly allows cross-origin requests via CORS headers.

### Configure CORS in ASP.NET Core Backend

**File: `WebApplications/Scheduling.WebApi/Program.cs`**

Add the CORS policy before building the app. The allowed origins come from configuration (`Cors:AllowedOrigins` in `appsettings.json`), so AppHost can change them per slot:

```csharp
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
```

Then enable the CORS middleware in the request pipeline (before `app.MapControllers()`):

```csharp
app.UseCors("Spa");
```

**File: `WebApplications/Billing.WebApi/Program.cs`**

Repeat the same configuration for the Billing API.

### CORS Options Explained

| Option | Purpose |
|--------|---------|
| `.WithOrigins(corsOrigins)` | Allow requests from the listed origins (the Angular dev server is `https://localhost:7003`) |
| `.AllowAnyHeader()` | Accept any HTTP headers (e.g., `Content-Type`, custom headers) |
| `.AllowAnyMethod()` | Accept any HTTP method (GET, POST, PUT, DELETE, etc.) |
| `.AllowCredentials()` | Allow cookies on cross-origin requests. Required, because the auth interceptor sends `withCredentials: true` |

### Production Considerations

**Note:** In production, replace `https://localhost:7003` with your actual frontend domain (e.g., `https://app.yourdomain.com`). Never use `.AllowAnyOrigin()` in production — always specify exact allowed origins.

---

## Step 9: Configure the Application

Angular's `HttpClient` is the standard way to make HTTP requests. The application config registers the providers for the whole app: change detection, routing, HTTP with the auth interceptor, PrimeNG, and the notification services.

### Update Application Configuration

**File: `src/app/app.config.ts`**

```typescript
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
```

### Provider Explanations

| Provider | Purpose |
|----------|---------|
| `provideZonelessChangeDetection` | Enables signal-based change detection without zone.js |
| `provideBrowserGlobalErrorListeners` | Registers global error and unhandled rejection listeners |
| `provideRouter(routes, withComponentInputBinding())` | Configures routes; route params (`:id`) bind to component `input()`s |
| `provideHttpClient(withInterceptors([authInterceptor]))` | Enables `HttpClient`; the auth interceptor sends cookies and handles 401 (see doc 02) |
| `providePrimeNG` | Registers the Aura preset and theme options |
| `MessageService`, `ConfirmationService` | PrimeNG services behind toasts and confirm dialogs |
| `Notifier` | Project wrapper for success and error toasts (`core/services/notifier.ts`) |
| `provideAppInitializer` | Checks the auth state before the first route renders |

> **Note:** No animation provider is registered in `app.config.ts`, so `provideAnimationsAsync()` is not used.

---

## Step 10: Environment Configuration

Configure environment-specific settings for API base URLs.

### Development Environment

**File: `src/environments/environment.ts`**

```typescript
export const environment = {
  production: false,
  schedulingApiUrl: 'https://localhost:7001', // Scheduling.WebApi
  billingApiUrl: 'https://localhost:7002',    // Billing.WebApi
};
```

> **Note:** These ports are defined in each API's `Properties/launchSettings.json` and are checked into source control, so they're consistent across machines.

### Production Environment

**File: `src/environments/environment.prod.ts`**

```typescript
export const environment = {
  production: true,
  schedulingApiUrl: 'https://scheduling-api.yourdomain.com', // Replace with actual URL
  billingApiUrl: 'https://billing-api.yourdomain.com',       // Replace with actual URL
};
```

### Usage in Services

```typescript
import { environment } from '@env/environment';

@Injectable({ providedIn: 'root' })
export class PatientApi {
  private readonly baseUrl = `${environment.schedulingApiUrl}/api/patients`;
}
```

---

## Step 11: Configure Path Aliases

Deep relative imports like `../../../core/services/patient-api` become hard to read and fragile when you move files. TypeScript path aliases let you use short, absolute-style imports instead.

### Update `tsconfig.json`

Add a `paths` mapping under `compilerOptions`:

```json
{
  "compilerOptions": {
    "baseUrl": "src",
    "paths": {
      "@core/*": ["app/core/*"],
      "@features/*": ["app/features/*"],
      "@shared/*": ["app/shared/*"],
      "@env/*": ["environments/*"]
    }
  }
}
```

### Before vs After

| Before | After |
|--------|-------|
| `import { PatientApi } from '../../../core/services/patient-api'` | `import { PatientApi } from '@core/services/patient-api'` |
| `import { Patient } from '../../../core/models/patient.model'` | `import { Patient } from '@core/models/patient.model'` |
| `import { environment } from '../../../environments/environment'` | `import { environment } from '@env/environment'` |
| `import { Notifier } from '../../core/services/notifier'` | `import { Notifier } from '@core/services/notifier'` |

> **Note**: Keep relative imports (`./`) for files within the same component folder (e.g. `templateUrl: './patient-list.html'`). Path aliases are for cross-folder imports only.

---

## Step 12: Register with Aspire

.NET Aspire orchestrates the Angular dev server alongside the backend APIs, providing a unified development experience with a single `F5` to start everything.

### Install the Aspire JavaScript Hosting Package

Add the version to `Directory.Packages.props` (Central Package Management):

```xml
<!-- Aspire Hosting -->
<PackageVersion Include="Aspire.Hosting.RabbitMQ" Version="13.6.5" />
<PackageVersion Include="Aspire.Hosting.JavaScript" Version="13.6.5" />
```

Then add the reference to `Aspire.AppHost/Aspire.AppHost.csproj`:

```xml
<PackageReference Include="Aspire.Hosting.JavaScript" />
```

### Add JavaScript App to AppHost

**File: `Aspire.AppHost/AppHost.cs`**, after the three APIs are registered:

```csharp
// Angular SPA.
builder.AddJavaScriptApp("angularapp", "../Frontend/Angular/Scheduling.AngularApp", "start-aspire")
    .WithReference(schedulingApi)
    .WithReference(billingApi)
    .WithReference(identityApi)
    .WithHttpsEndpoint(port: WorktreeSlot.Port(WorktreeSlot.SpaBasePort, slot), env: "PORT")
    .WithExternalHttpEndpoints();
```

The full `AppHost.cs` does more than this snippet: it registers `identity-webapi`, picks the messaging framework (Wolverine or MassTransit, ADR-0005) and broker (RabbitMQ or the Azure Service Bus emulator, ADR-0001) and fans both out to the two services, derives every port from the worktree slot (ADR-0002: slot 1 gives the SPA port `7003`), and also starts the Vue app. Read the file itself for the current wiring; Phase 6 (`docs/phase-6-integration/`) explains the messaging and slot parts.

> **Note:** `AddNpmApp` was deprecated in Aspire 13. Use `AddJavaScriptApp` instead. The third parameter (`"start-aspire"`) specifies which npm script to run. We use a dedicated `start-aspire` script that passes the Aspire-assigned `PORT` environment variable to `ng serve`. The `start` script is for standalone use without Aspire — it uses the default Angular port (`4200`) since Aspire isn't injecting a port.

Add the `start-aspire` script to `package.json`:

```json
"scripts": {
  "check-certs": "IF NOT EXIST certs\\local-key.pem (echo Error: ... See docs. & exit /b 1)",
  "start": "npm run check-certs && ng serve",
  "start-aspire": "npm run check-certs && ng serve --port %PORT%",
  ...
}
```

### JavaScript App Options

| Method | Purpose |
|--------|---------|
| `AddJavaScriptApp(name, path, script)` | Registers a JavaScript app (runs `npm run start-aspire` for instance) |
| `.WithReference(schedulingApi)` | Injects service discovery for the API |
| `.WithHttpsEndpoint(port: 7003, env: "PORT")` | Assigns the specified port and injects it as the `PORT` environment variable |
| `.WithExternalHttpEndpoints()` | Allows external access (browser) |

---

## Step 13: Verify Installation

### Start via Aspire (Recommended)

Run the Aspire AppHost from Visual Studio (`F5`) or the CLI:

```bash
dotnet run --project Aspire.AppHost
```

The Aspire dashboard will show all resources including the Angular app. Click the Angular app's URL in the dashboard to open it in the browser — the port is assigned dynamically by Aspire.


### Test API Connection

1. Open the Angular app URL from the Aspire dashboard
2. Open browser DevTools (F12) → Network tab
3. Navigate to the patient list at `/patients`
4. Verify requests to the backend API succeed with status 200
5. Check Console tab — no CORS errors should appear

### Test PrimeNG and Tailwind

The app checks the login state on startup (`checkAuth()` in `core/services/auth.ts`). If you are not logged in, the API answers 401 and the auth interceptor redirects you to the login page. Log in, then check:

- The navbar shows the user button (a PrimeNG `p-button` with the user's name). Clicking it opens the `p-menu` with **Logout**.
- The patient list at `/patients` renders a `p-table` on the `bg-card` surface with a border, and the page background uses `--p-surface-50` from `styles.css`.

Unstyled buttons or tables usually mean the preset or `styles.css` is not loaded (see Common Issues).

---

## Blazor vs Angular Comparison (Project Setup)

### Setup Commands

| Task | Blazor Server | Angular |
|------|--------------|---------|
| **Create Project** | `dotnet new blazor` | `ng new Scheduling.AngularApp` |
| **Add UI Library** | `dotnet add package Microsoft.FluentUI.AspNetCore.Components` | `npm install primeng` + Tailwind (Step 4) |
| **Start Dev Server** | `dotnet run` or F5 | `ng serve` |

### Configuration Files

| Aspect | Blazor Server | Angular |
|--------|--------------|---------|
| **Dependencies** | `*.csproj` (NuGet packages) | `package.json` (npm packages) |
| **Build Config** | `*.csproj`, `appsettings.json` | `angular.json`, `tsconfig.json`, `.postcssrc.json` |
| **API Client** | Typed `HttpClient` via DI | `HttpClient` + CORS |
| **Dev Server** | Kestrel (ASP.NET Core) | Angular dev server (`ng serve`) |

### API Access

| Framework | Development | Production |
|-----------|-------------|------------|
| **Blazor** | Aspire service discovery (`https+http://scheduling-webapi`) | Configured via `appsettings.json` or env variables |
| **Angular** | Full API URLs in `environment.ts` + CORS on backend | Full API URLs in `environment.prod.ts` |

### Language & Paradigm

| Aspect | Blazor Server | Angular |
|--------|--------------|---------|
| **Language** | C# 12 | TypeScript 5.x |
| **Component Model** | Razor components (`.razor` files) | Standalone components with decorators |
| **State Management** | Scoped services, `StateHasChanged()` | RxJS observables, signals |
| **Two-Way Binding** | `@bind` directive | `[(ngModel)]` or reactive forms |
| **Dependency Injection** | ASP.NET Core DI | Angular DI with `inject()` |

### Build Output

| Framework | Output | Deployment |
|-----------|--------|-----------|
| **Blazor Server** | ASP.NET Core app (Kestrel required) | IIS, Azure App Service, Kubernetes |
| **Angular** | Static files (HTML/CSS/JS bundle) | nginx, CDN, Azure Static Web Apps |

---

## Verification Checklist

Before proceeding to the next document, verify:

### Angular CLI and Project

- [x] Angular CLI installed (`ng version` works)
- [x] Angular project created at `C:\projects\DDD\DDD\Frontend\Angular\Scheduling.AngularApp`
- [x] PrimeNG and Tailwind CSS installed and configured (`.postcssrc.json`, `styles.css`, `scheduling-preset.ts`)
- [x] Dev server starts successfully (via `Aspire` or `ng serve`)
- [x] App loads at `Aspire url`

### CORS Configuration

- [x] CORS configured in Scheduling.WebApi (`Program.cs`)
- [x] CORS configured in Billing.WebApi (`Program.cs`)
- [x] No CORS errors in browser console when calling API

### Application Configuration

- [x] `provideHttpClient()` added to `app.config.ts`
- [x] `provideZonelessChangeDetection()` added to `app.config.ts`
- [x] `providePrimeNG()` registered with `SchedulingPreset`
- [x] No console errors on page load

### Backend Availability

- [x] Scheduling.WebApi running and accessible (e.g., `https://localhost:7001`)
- [x] Billing.WebApi running and accessible (e.g., `https://localhost:7002`)
- [x] Scalar UI available for testing APIs (`/scalar/v1`)

### Aspire Integration

- [x] `Aspire.Hosting.JavaScript` package added to `Directory.Packages.props` and `Aspire.AppHost.csproj`
- [x] `AddJavaScriptApp()` registered in `AppHost.cs`
- [x] Angular app appears in Aspire dashboard

---

## Common Issues and Solutions

### Issue: CORS Errors in Browser Console

**Symptom:**
```
Access to fetch at 'https://localhost:7001/api/patients' from origin 'https://localhost:7003'
has been blocked by CORS policy
```

**Solution:**
- Verify CORS is configured in the backend API's `Program.cs`
- Ensure `app.UseCors("Spa")` is called before `app.MapControllers()`
- Check the allowed origin matches exactly (`https://localhost:7003`)
- Restart the backend API after changing CORS configuration

### Issue: PrimeNG Components Render Unstyled

**Symptom:**
Buttons, tables or selects render as plain HTML.

**Solution:**
- Verify `primeng` and `@primeuix/themes` are installed (`npm list primeng @primeuix/themes`)
- Check `providePrimeNG({ theme: { preset: SchedulingPreset } })` is in `app.config.ts`
- Check the component's Aura theme is imported in `scheduling-preset.ts` and listed in `components` (see the gotcha in Step 4)
- Check `angular.json` lists `src/styles.css` under `styles`
- Check `.postcssrc.json` exists, so Tailwind classes such as `flex` and `bg-card` are generated



## Next Steps

Now that the Angular project is set up, the next document will cover:

1. **Creating patient components** - List, detail, and create patient pages
2. **Configuring routing** - Angular Router with lazy-loaded layout and pages
3. **PrimeNG and Tailwind UI** - Tables, forms, buttons, toasts, and navigation
4. **Component architecture** - Smart vs presentational components

---

## Summary

### What You Accomplished

- Installed Angular CLI and created a standalone component project
- Added PrimeNG and Tailwind CSS (Aura preset, shared design tokens)
- Configured CORS for cross-origin API access during development
- Set up `HttpClient`, the auth interceptor and PrimeNG providers
- Registered Angular app with .NET Aspire

### Key Files Created

| File | Purpose |
|------|---------|
| `angular.json` | Angular CLI build and serve configuration |
| `src/app/app.config.ts` | Application-wide DI providers (zoneless change detection, router, HttpClient, PrimeNG) |
| `src/app/core/theme/scheduling-preset.ts` | PrimeNG Aura preset with the app's palette |
| `src/styles.css` | Tailwind, PrimeIcons, fonts and design tokens |
| `src/environments/environment.ts` | Environment-specific configuration |

### Blazor vs Angular Setup Comparison

| Aspect | Blazor Server | Angular |
|--------|--------------|---------|
| **CLI Command** | `dotnet new blazor` | `ng new --standalone` |
| **Component Library** | FluentUI Blazor (NuGet) | PrimeNG + Tailwind CSS (npm) |
| **API Access (Dev)** | Aspire service discovery | CORS configuration |
| **Dev Server** | Kestrel (port 5000-5999) | Angular dev server (port 7003) |
| **Language** | C# | TypeScript |
| **Aspire Integration** | `AddProject<Projects.Blazor_App>()` | `AddJavaScriptApp(name, path, script)` |

---

## Navigation

- **Previous:** [../00-frontend-overview.md](../00-frontend-overview.md)
- **Next:** [02-angular-consuming-apis.md](./02-angular-consuming-apis.md)
