# Angular — Forms and Validation

> **Track:** Angular frontend track. For the Blazor equivalent, see the Blazor documentation.

This document covers reactive forms in Angular, the shared `FormComponent` base that every form in this app builds on, validation, and error handling. Forms are a critical part of any frontend application, and Angular's reactive forms provide explicit control and excellent testability.

---

## Angular Forms Overview

Angular provides two approaches to handling forms:

1. **Template-driven forms** - Logic primarily in the template, similar to traditional HTML forms
2. **Reactive forms** - Logic in the component class, with explicit control over form state

**We use Reactive Forms** in this project for the following reasons:
- **Explicit control** - Form state is managed in the component class
- **Testability** - Easier to unit test form logic without rendering components
- **Type safety** - Better TypeScript integration
- **Scalability** - Better suited for complex forms with dynamic fields

### Key Concepts

| Concept | Description |
|---------|-------------|
| **FormControl** | Tracks the value and validation state of an individual form field |
| **FormGroup** | Tracks the value and validation state of a group of FormControl instances |
| **FormBuilder** | Provides syntactic sugar for creating FormControl, FormGroup, and FormArray instances |
| **Validators** | Built-in and custom validation functions |
| **PrimeNG form controls** | `pInputText`, `p-datepicker` and `p-select` bind to reactive forms through `formControlName` and report their state through `[invalid]` |

---

## Reactive Forms Setup

To use reactive forms in a standalone component, import the necessary modules:

```typescript
import { ReactiveFormsModule, FormBuilder, Validators } from '@angular/forms';
```

For PrimeNG form controls:

```typescript
import { InputTextModule } from 'primeng/inputtext';
import { DatePickerModule } from 'primeng/datepicker';
import { ButtonModule } from 'primeng/button';
```

The form-level error list is rendered by `<app-form-errors>` (`shared/components/form-errors`). Forms that open in a dialog use `<app-form-dialog>` (`shared/components/form-dialog`) as the frame.

---

## The Form Base: FormComponent

Every form component in this app extends `FormComponent` (`src/app/core/forms/form-component.ts`). The base class holds the logic that is the same for every form: loading, filling, validating, saving, showing errors and tracking unsaved changes. A subclass declares what is different about its form.

### Why a Base Class

- **One shape for every form.** Load, fill, validate, save and error handling happen in the same order everywhere, so a bug fixed in the base is fixed in every form.
- **Odd forms override.** A form that does something unusual overrides one hook (for example `toPayload()`), and the rest of the base still applies.
- **Shared with Planner.** The `core/forms` folder is kept identical to the Planner app's copy. Only the texts differ (`core/constants/form-texts.ts`, `api-error-messages.ts`). A form written against the base works the same in both apps. Keep the two copies in sync when you change one.

### What the Subclass Declares

```typescript
export class CreatePatient extends FormComponent<null, CreatePatientRequest> {
  protected readonly form = this.fb.nonNullable.group({ /* controls and validators */ });
  protected readonly source = createOnlySource((request: CreatePatientRequest) => this.api.create(request));
  protected readonly savedMessage = 'Patient created.';
}
```

| Member | Required | Meaning |
|--------|----------|---------|
| `form` | yes | The `FormGroup` (or any `AbstractControl`) the template binds to |
| `source` | yes | Where the data is loaded from and saved to (a `FormSource`, see below) |
| `savedMessage` | yes | The success toast text after a save |
| `TModel` | generic | The shape `source.load()` returns and `fill()` receives |
| `TPayload` | generic | The shape sent to `source.save()`; defaults to `TModel` |

### What the Base Does

On init the base loads through the source and fills the form. From then on:

1. **Load**: `source.load()` runs; `fill(model)` puts the result in the form; the filled value becomes the saved state. `loading()` is true until the first load finishes, and again when the source key changes.
2. **Submit** (`submit()`, bound to `(ngSubmit)`):
   - does nothing until the current source key has loaded (`loaded` is false while a new key loads, and after a failed load). Without this, a failed load for a new id could save the previous entity's values under the new id.
   - clears the error list
   - runs `validateBeforeSave()`
   - if the form is invalid or there are messages, marks every control as touched and shows the messages
   - otherwise calls `source.save(toPayload())` with `isSubmitting` set
3. **Result**: a failed command (`success: false`) shows `failedCommandMessages(result)`: the command's own `message`, or `FALLBACK_ERROR_MESSAGE` when that is empty. An HTTP error shows `apiErrorMessages(error)`. A success calls `afterSave(result)`.
4. **Unsaved changes**: `hasUnsavedChanges()` compares the form's current value with the saved value (see below).
5. **Teardown**: the load and save subscriptions are unsubscribed in `DestroyRef.onDestroy`, so a response that arrives after the component is gone cannot fill the form, toast or navigate.

### The Default Hooks

These are the protected methods a subclass may override. The defaults are what most forms need.

| Hook | Default | Override when |
|------|---------|---------------|
| `fill(model)` | `form.reset(model ?? undefined)` | The form has a `FormArray` (reset adds no rows) or select options come with the model (see `withLookups`) |
| `toPayload()` | The raw form value with every string trimmed (dates are kept as `Date`) | The API needs another shape, for example a date string |
| `validateBeforeSave()` | `[]` | A rule the validators cannot express. Its messages are shown as errors and nothing is saved |
| `afterSave(result)` | Marks the form saved, shows a success toast, then reloads the form from the source. The mark comes first so the leave guard does not ask while the reload runs | The form should leave the page, or a dialog should tell its parent |

`trimStrings` only trims strings in plain objects and arrays. A `Date` passes through untouched, which is why the create form can send the picked date.

### Rules for Subclasses

- **Declare `form`, `source` and `savedMessage` as fields.** The base constructor does not read them. The base reads them in `ngOnInit`.
- **If the subclass needs its own `ngOnInit`, call `super.ngOnInit()`.** The base does the load in that method, and without the call the form never loads.
- **One form per component.** A screen with two forms is two components. Each has its own `form`, `source` and `savedMessage`. The base has one `form` and one `savedMessage`, so two forms in one component would share the saved state and the error list.
- **Read `invalid(control)` in templates, not `control.invalid` directly.** It also calls `trackForm()`, so an `OnPush` component re-renders when the form changes.

### FormSource

A `FormSource<TModel, TPayload>` is the object the base talks to. The factory functions in `core/forms/form-source.ts` build one:

| Factory | Loads | Saves | Used in this app |
|---------|-------|-------|------------------|
| `createOnlySource(create)` | `null` (an empty form) | `create(payload)` | Create patient |
| `singletonSource(load, save)` | `load()` | `save(payload)` | Not used here. One resource read and replaced as a whole (for example a settings object) |
| `entitySource(api, id)` | `api.get(id)`, or `null` when there is no id | `api.update(id, payload)`, or `api.create(payload)` without an id | Not used here. Edit-by-id forms in the Planner app |
| `entityValueSource(api, entity)` | The entity the caller already holds | `api.update(entity.id, payload)`, or `api.create` for `null` | Not used here. A form inside a dialog over a list |
| `withLookups(source, lookups)` | `{ model, lookups }`, loaded together | Delegates to the wrapped source | Not used here. Select options that must be ready before `fill()` |

`key` on a source is a signal. When it changes, the base reloads. `entitySource` uses the route id this way.

`createOnlySource` returns `null` as the model, so `fill()` resets the form to its defaults. The create page has no edit mode, so it never loads anything.

For the other factories, `api` is any object with the methods listed in the `EntityApi` interface in `form-source.ts`. Note that `PatientApi` in this app does not implement `get(id)`, `create` and `update` in that shape, so the entity factories do not apply to patients as the code stands.

### Dialogs

`DialogFormComponent` (`core/forms/dialog-form-component.ts`) is a `FormComponent` shown in a dialog over a list. Instead of reloading itself after a save, it emits `saved`, and the parent closes the dialog and reloads its list. `closed` is emitted on cancel. The frame is `<app-form-dialog>` (`shared/components/form-dialog`), a PrimeNG `p-dialog` that is a bottom sheet on mobile and centred otherwise.

This app has no dialog form yet. The pattern is in the shared folder for the Planner app.

---

## Unsaved Changes

The base tracks unsaved changes by value, not by the `dirty` flag.

- After every load, `markSaved()` stores the JSON of the form's raw value as the saved value and marks the form pristine.
- `hasUnsavedChanges()` compares the current raw value with that stored value.
- A change that the user undoes by hand (changes the first name, then types the original name back) counts as no change. `dirty` would stay true.
- Until the first load has finished there is no saved value, so nothing counts as a change.

`unsavedChangesGuard` (`core/forms/unsaved-changes.ts`) is a `CanDeactivateFn`. It asks the component before the route changes:

```typescript
{
  path: 'patients/create',
  canDeactivate: [unsavedChangesGuard],
  // ...
}
```

- No changes: the guard lets the user leave without asking.
- Changes: the guard opens the shared confirm dialog (`confirmDanger` in `core/forms/confirm.ts`, with the texts in `FORM_TEXTS.discardChanges`). "Continue" leaves. "Stay" keeps the user on the page.

After a successful save, `afterSave` calls `markSaved()` before it navigates. The form is then clean, so the guard does not ask about the patient that was just created.

`provideUnsavedChanges(...)` (same file) lets a parent find a form component by the `UnsavedChanges` token. This app does not use it.

---

## Create Patient Form Example

The create page is the one form in this app. It shows every part of the base.

**File**: `src/app/features/patients/create-patient/create-patient.ts`

```typescript
import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { ButtonModule } from 'primeng/button';
import { DatePickerModule } from 'primeng/datepicker';
import { InputTextModule } from 'primeng/inputtext';
import { FormComponent } from '@core/forms/form-component';
import { createOnlySource } from '@core/forms/form-source';
import { CreatePatientRequest } from '@core/models/patient.model';
import { PatientApi } from '@core/services/patient-api';
import { FormErrors } from '@shared/components/form-errors/form-errors';

@Component({
  selector: 'app-create-patient',
  imports: [ReactiveFormsModule, RouterLink, ButtonModule, DatePickerModule, InputTextModule, FormErrors],
  templateUrl: './create-patient.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CreatePatient extends FormComponent<null, CreatePatientRequest> {
  private fb = inject(FormBuilder);
  private api = inject(PatientApi);
  private router = inject(Router);

  protected readonly today = new Date();
  protected readonly form = this.fb.nonNullable.group({
    firstName: ['', Validators.required],
    lastName: ['', Validators.required],
    email: ['', [Validators.required, Validators.email]],
    dateOfBirth: this.fb.control<Date | null>(null, Validators.required),
    status: ['Active'],
  });
  protected readonly source = createOnlySource((request: CreatePatientRequest) => this.api.create(request));
  protected readonly savedMessage = 'Patient created.';

  // The API takes the date of birth as yyyy-MM-dd.
  protected override toPayload(): CreatePatientRequest {
    const { dateOfBirth, ...rest } = super.toPayload() as unknown as Omit<CreatePatientRequest, 'dateOfBirth'> & { dateOfBirth: Date };
    return { ...rest, dateOfBirth: toIsoDate(dateOfBirth) };
  }

  // Mark saved before navigating, so the leave guard does not ask about the patient that was just created.
  protected override afterSave(): void {
    this.markSaved();
    this.notifier.success(this.savedMessage);
    void this.router.navigate(['/patients']);
  }
}

/** The calendar date as picked, in local time: toISOString() would shift it a day back east of UTC. */
function toIsoDate(date: Date): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}
```

**File**: `src/app/features/patients/create-patient/create-patient.html`

```html
<section class="flex max-w-xl flex-col gap-4">
  <a routerLink="/patients" class="flex items-center gap-1 text-sm text-ink-muted hover:text-ink">
    <i class="pi pi-arrow-left text-xs"></i> Back to patients
  </a>
  <h1 class="text-2xl">Create patient</h1>

  <form [formGroup]="form" (ngSubmit)="submit()" class="flex flex-col gap-4 rounded-xl border border-line bg-card p-4 shadow-soft">
    <div class="grid gap-4 sm:grid-cols-2">
      <div class="flex flex-col gap-1.5">
        <label for="firstName" class="text-sm font-medium">First name</label>
        <input pInputText id="firstName" formControlName="firstName" fluid autocomplete="given-name" [invalid]="invalid(form.controls.firstName)" />
        @if (invalid(form.controls.firstName)) {
          <small class="text-red-600">First name is required.</small>
        }
      </div>
      <div class="flex flex-col gap-1.5">
        <label for="lastName" class="text-sm font-medium">Last name</label>
        <input pInputText id="lastName" formControlName="lastName" fluid autocomplete="family-name" [invalid]="invalid(form.controls.lastName)" />
        @if (invalid(form.controls.lastName)) {
          <small class="text-red-600">Last name is required.</small>
        }
      </div>
    </div>

    <div class="flex flex-col gap-1.5">
      <label for="email" class="text-sm font-medium">Email</label>
      <input pInputText id="email" type="email" formControlName="email" fluid autocomplete="email" [invalid]="invalid(form.controls.email)" />
      @if (invalid(form.controls.email)) {
        <small class="text-red-600">A valid email is required.</small>
      }
    </div>

    <div class="flex flex-col gap-1.5">
      <label for="dateOfBirth" class="text-sm font-medium">Date of birth</label>
      <p-datepicker
        inputId="dateOfBirth"
        formControlName="dateOfBirth"
        dateFormat="yy-mm-dd"
        [maxDate]="today"
        [showIcon]="true"
        appendTo="body"
        fluid
        [invalid]="invalid(form.controls.dateOfBirth)"
      />
      @if (invalid(form.controls.dateOfBirth)) {
        <small class="text-red-600">Date of birth is required.</small>
      }
    </div>

    <app-form-errors [messages]="errors()" />

    <div class="flex justify-end gap-2">
      <p-button label="Cancel" severity="secondary" [text]="true" type="button" routerLink="/patients" />
      <p-button label="Create" icon="pi pi-check" type="submit" [loading]="isSubmitting()" />
    </div>
  </form>
</section>
```

### Key Points

- **`nonNullable.group()`** gives typed, non-null values. `dateOfBirth` is the one nullable control, typed `Date | null`, so an empty picker stays `null` until the user picks a date.
- **The base does the submit.** The template calls `submit()` from `FormComponent`. The component does not define its own submit.
- **`toPayload()` override.** The base returns the raw value. This form overrides it to turn the `Date` into `yyyy-MM-dd`. It uses the local calendar date: `toISOString()` would move a date picked in Europe back one day, because ISO strings are in UTC.
- **`afterSave()` override.** The default success path reloads the form. This form leaves the page instead, so it calls `markSaved()` first to keep the leave guard quiet.
- **`status` has no field.** The form has a `status` control (default `Active`), so the payload always contains it. The page does not show it.
- **`invalid(control)`** shows an error only when the control is invalid and has been touched or changed. A submit touches every control, so all errors show at once.
- **`isSubmitting()`** is set while the request runs and drives the Create button's `[loading]` state.
- **Errors from the API** come back through `errors()` and render in `<app-form-errors>` above the buttons. They are not per field.

---

## Validators

Angular provides built-in validators (`required`, `email`, `minLength`, etc.). The create form uses `Validators.required` and `Validators.email`.

### Showing a Control's Error

Each field shows its message under the control with the same pattern:

```html
<input pInputText formControlName="email" [invalid]="invalid(form.controls.email)" />
@if (invalid(form.controls.email)) {
  <small class="text-red-600">A valid email is required.</small>
}
```

`[invalid]` turns on PrimeNG's invalid style for the field. The `<small>` text is written per field, so the message can say what is wrong. Use `hasError()` when one control can fail more than one way. The `pastDate` branch is illustrative: its validator is in the next section and is not wired in:

```html
@if (invalid(form.controls.dateOfBirth)) {
  @if (form.controls.dateOfBirth.hasError('required')) {
    <small class="text-red-600">Date of birth is required.</small>
  }
  @if (form.controls.dateOfBirth.hasError('pastDate')) {
    <small class="text-red-600">{{ form.controls.dateOfBirth.errors?.['pastDate'].message }}</small>
  }
}
```

### Rules the Validators Cannot Express

Use `validateBeforeSave()` for a rule across fields, or one that needs data the form does not hold. The base shows the returned messages in `<app-form-errors>` and does not save. The example below is illustrative (this app has no such rule). Note that it reads `getRawValue()`, which keeps disabled controls:

```typescript
protected override validateBeforeSave(): string[] {
  const { firstName, lastName } = this.form.getRawValue();
  return firstName.trim() && firstName.trim() === lastName.trim()
    ? ['First and last name must differ.']
    : [];
}
```

### Custom Validators (Not Wired In)

You can also write validators for domain-specific rules, as plain functions.

> **Future enhancement:** The validators below are not used by the create-patient form. They show the shape of a `ValidatorFn` for a stricter date-of-birth rule.

**File**: `shared/validators/date.validators.ts` (example; the file does not exist in the project)

```typescript
import { AbstractControl, ValidationErrors, ValidatorFn } from '@angular/forms';

/**
 * Validator that requires the control value to be a date in the past.
 */
export function pastDateValidator(control: AbstractControl): ValidationErrors | null {
  const value = control.value;
  if (!value) return null; // Don't validate empty values (use Validators.required for that)

  const date = new Date(value);
  const now = new Date();
  now.setHours(0, 0, 0, 0); // Compare dates only, not times

  if (date >= now) {
    return {
      pastDate: {
        message: 'Date of birth must be in the past',
        actualValue: date
      }
    };
  }

  return null;
}

/**
 * Validator that requires the control value to be at least a certain age.
 * @param minAge Minimum age in years
 */
export function minAgeValidator(minAge: number): ValidatorFn {
  return (control: AbstractControl): ValidationErrors | null => {
    const value = control.value;
    if (!value) return null;

    const birthDate = new Date(value);
    const today = new Date();
    let age = today.getFullYear() - birthDate.getFullYear();
    const monthDiff = today.getMonth() - birthDate.getMonth();

    if (monthDiff < 0 || (monthDiff === 0 && today.getDate() < birthDate.getDate())) {
      age--;
    }

    if (age < minAge) {
      return {
        minAge: {
          message: `Must be at least ${minAge} years old`,
          requiredAge: minAge,
          actualAge: age
        }
      };
    }

    return null;
  };
}
```

To wire these in, add them to the `dateOfBirth` control. Show their messages with the pattern in "Showing a Control's Error" above.

```typescript
dateOfBirth: this.fb.control<Date | null>(null, [
  Validators.required,
  pastDateValidator,
  minAgeValidator(18), // Patient must be at least 18 years old
]),
```

Note that `pastDateValidator` and `minAgeValidator` read `control.value` as a date. The `p-datepicker` gives a `Date`, so the check works as written.

---

## Client-Side vs Server-Side Validation

Just like in Blazor, validation should exist at both the client and server layers, but they serve different purposes.

| Layer | Purpose | Technology | When It Runs |
|-------|---------|------------|--------------|
| **Client (Angular)** | UX — immediate feedback to the user | Reactive Forms Validators, `validateBeforeSave()` | Before form submission |
| **Server (API)** | Security — authoritative validation | FluentValidation (pipeline behavior) | During API request processing |

### Server Errors

The API returns failures as `ValidationErrorWrapper` bodies. `apiErrorMessages()` (`core/services/api-error.ts`) turns them into the messages the form shows:

- **Status 0** (the API cannot be reached): the network message.
- **A body with an `errors` array**, at any non-zero status (there is no list of accepted statuses): each `code` maps to its UI text in `API_ERROR_MESSAGES`, else to the server's message.
- **Anything else**: `FALLBACK_ERROR_MESSAGE`.

The messages appear in `<app-form-errors>` on the form, and the form keeps the user's input so they can fix it and submit again. The unit test for the base (`form-component.spec.ts`) checks this: the edits stay, and the form still counts as changed.

### Important Principles

1. **Client validation is for UX only** - It provides immediate feedback and prevents unnecessary API calls
2. **Server validation is authoritative** - Never trust client-side validation for security or data integrity
3. **Keep them in sync** - Client and server validation rules should mirror each other where possible
4. **Server errors override client** - Display server validation errors prominently

### Why Both Are Necessary

- **Client validation can be bypassed** - A malicious user can modify client-side code or send requests directly to the API
- **Server validation catches edge cases** - Database constraints, race conditions, and business rules that depend on server state
- **Client validation improves UX** - Users get immediate feedback without waiting for a round-trip to the server

This is the exact same principle as in Blazor: **client for UX, server for security**.

---

## Blazor vs Angular Forms Comparison

Both frameworks provide robust form handling with validation, but the approaches differ.

| Concept | Blazor | Angular |
|---------|--------|---------|
| **Form component** | `<EditForm Model="@model">` | `<form [formGroup]="form">`, in a `FormComponent` subclass |
| **Validation library** | FluentValidation (Blazored.FluentValidation) | Built-in Validators + custom functions |
| **Form model** | POCO class (e.g., `CreatePatientCommand`) | `FormGroup` created with `FormBuilder` |
| **Data binding** | `@bind-Value="model.FirstName"` | `formControlName="firstName"` |
| **Error display** | `<FluentValidationMessage For="() => model.FirstName" />` | `<small>` shown when `invalid(control)` is true |
| **Submit handler** | `OnValidSubmit="HandleSubmit"` | `(ngSubmit)="submit()"` (defined in `FormComponent`) |
| **Validation trigger** | Automatic via EditContext | Automatic via FormControl state |
| **Disable on submit** | `Disabled="@isSubmitting"` | `[loading]="isSubmitting()"` |
| **Date picker** | `<FluentDatePicker @bind-Value="model.DateOfBirth" />` | `<p-datepicker formControlName="dateOfBirth" />` |
| **Server errors** | `FluentValidationSummary` | `<app-form-errors [messages]="errors()" />` from `apiErrorMessages()` |
| **Unsaved changes** | Custom | `unsavedChangesGuard` + value comparison in `FormComponent` |

### Similarities

- Both enforce validation before allowing submission
- Both separate client validation (UX) from server validation (security)
- Both provide visual feedback for invalid fields
- Both handle server validation errors returned from the API

### Key Differences

- **Blazor** uses a POCO model that directly maps to the command/DTO sent to the API
- **Angular** uses `FormGroup` which is then converted to a typed request model in `toPayload()`
- **Blazor** validation is defined in C# validator classes (server-side first, optionally reused client-side)
- **Angular** validation is defined as TypeScript functions (client-side first, separate from server FluentValidation)
- **Angular** forms share one base class, so the submit, error and unsaved-changes logic is written once

---

## Verification Checklist

After implementing forms and validation, verify the following:

- [ ] **Form extends `FormComponent`** — with `form`, `source` and `savedMessage` declared
- [ ] **Reactive form created** — Form is created using `FormBuilder` with `nonNullable.group()`
- [ ] **Required validators** — All required fields have `Validators.required`
- [ ] **Email validation** — Email field has `Validators.email`
- [ ] **Error messages** — Each control shows its `<small>` message when `invalid(control)` is true
- [ ] **Submit button state** — Submit button shows `[loading]` while `isSubmitting()` is true
- [ ] **Success toast** — Successful creation shows a success toast via `Notifier`
- [ ] **Error messages from the API** — Failed creation shows the messages in `<app-form-errors>`
- [ ] **Navigation on success** — User is navigated to patient list after successful creation, with no unsaved-changes prompt
- [ ] **Cancel button** — Cancel navigates back to patient list without submitting
- [ ] **Typed request** — `toPayload()` maps the form to `CreatePatientRequest`, with the date as `yyyy-MM-dd`
- [ ] **Unsaved changes** — Leaving the page after typing asks to confirm; undoing the typing by hand does not

### Testing Your Form

The base has its own spec (`src/app/core/forms/form-component.spec.ts`), written with Vitest. It uses a small test form to check each rule above. Add a spec for your own form's `toPayload()` and `validateBeforeSave()` overrides.

Manual checks:

1. **Test required field validation** — Leave fields empty and try to submit
2. **Test email format validation** — Enter invalid email formats (e.g., "notanemail")
3. **Test submit button state** — Verify it shows the loading state while the request is in flight
4. **Test server validation** — Submit with data that will fail server validation (e.g., duplicate email)
5. **Test successful submission** — Create a valid patient and verify navigation and the toast
6. **Test cancel** — Click cancel and verify navigation back without submission
7. **Test unsaved changes** — Type a value, click a link, and check the confirm dialog. Type the value back and check that no dialog appears

---

## Navigation

- **Previous**: [03-angular-components-and-routing.md](./03-angular-components-and-routing.md)
- **Back to overview**: [../00-frontend-overview.md](../00-frontend-overview.md)
