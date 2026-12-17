---
name: 'ddd-frontend-form'
description: >
  Add a create or edit form to a feature in the Angular SPA (Frontend/Angular/Scheduling.AngularApp).
  Every form is a component that extends FormComponent (a page) or DialogFormComponent (a dialog over a
  list) from core/forms: the base loads through a FormSource, fills the form, validates, saves, shows API
  errors and tracks unsaved changes. Reactive forms (FormBuilder.nonNullable.group + Validators), PrimeNG
  inputs with fluid, app-form-dialog for dialogs. The core/forms files are identical to the Planner app's.
  Use after ddd-frontend-feature, or standalone for any form.
paths: Frontend/Angular/**
---

# DDD Frontend Form (Angular)

A form is one component that extends a base class from `src/app/core/forms`. The base does the work every form needs; the component declares what is specific to it and overrides a hook only where it differs. Do not hand-write `loading`/`isSubmitting`/`errors` signals, a submit skeleton, an `invalid()` helper or unsaved-changes tracking: they are in the base.

`core/forms` is a byte-identical copy of the Planner app's `core/forms`. Change it in both repos, or not at all. App-specific texts live outside it: `core/constants/form-texts.ts` (dialog texts) and `core/constants/api-error-messages.ts` (fallback texts and UI texts per error code).

## The building blocks (`core/forms`)

| File | What it gives |
|---|---|
| `form-component.ts` | `FormComponent<TModel, TPayload>`: `loading`, `isSubmitting`, `errors`, `submit()`, `invalid(control)`, `trackForm()`, `hasUnsavedChanges()`, `confirmLeave()`, and the hooks below. |
| `dialog-form-component.ts` | `DialogFormComponent`: a FormComponent with `saved` and `closed` outputs. After saving: toast, `saved.emit()`; the parent closes the dialog and reloads its list. |
| `form-source.ts` | `FormSource` (`load`, `save`, optional `key`) and its factories: `createOnlySource(create)` for a create-only form (starts empty); `singletonSource(load, save)` for a resource read and replaced as a whole; `entitySource(api, id)` for an entity fetched by id (null id = create); `entityValueSource(api, entity)` for a row the parent already holds (null = create); `withLookups(source, () => lookups$)` to load select options together with the model. |
| `unsaved-changes.ts` | `UnsavedChanges` (abstract class and DI token), `provideUnsavedChanges(() => Cmp)`, and `unsavedChangesGuard` for routes. |
| `confirm.ts` | `confirmDanger(confirmation, { header, message, acceptLabel }, accept, reject?)`: the one confirm dialog for delete and discard. |

Shared components: `<app-form-errors [messages]="errors()" />` shows API errors; `<app-form-dialog [header]="..." (closed)="closed.emit()">` is the dialog frame (bottom sheet on phones, centred on desktop).

## Defaults and when to override

| Hook | Default | Override when |
|---|---|---|
| `fill(model)` | `form.reset(model)` | The form has a `FormArray` (reset adds no rows), uses `withLookups` (set the lookup signal), or needs computed starting values. |
| `toPayload()` | raw form value, every string trimmed (dates untouched) | The request shape differs from the form. `create-patient` turns its `Date` into `yyyy-MM-dd` from the local date (not `toISOString()`, which shifts the day east of UTC). |
| `validateBeforeSave()` | `[]` | A rule the validators cannot express; return messages, they show as errors and block the save. |
| `afterSave(result)` | success toast + reload from the source | Navigate away (call `markSaved()` first, or the leave guard asks), or emit to a parent (`DialogFormComponent` does). |

Unsaved changes are compared by value against the last loaded or saved state, not with `dirty`: typing a value and removing it again is no change.

API errors go through `apiErrorMessages` (`core/services/api-error.ts`): the `ValidationErrorWrapper` errors of a 400, 403 or 409, shown with the UI text from `API_ERROR_MESSAGES` for that code, else the server's message. A `200` with `success: false` counts as a failure.

## Rules

- **One form per component.** Two forms on a screen are two components.
- A routed form page gets `canDeactivate: [unsavedChangesGuard]` in `app.routes.ts`.
- Subclass fields (`form`, `source`) are read in `ngOnInit`. A subclass that needs `ngOnInit` calls `super.ngOnInit()`.
- Declare injected services before `source`, because the source factory closes over them.
- Templates: `[invalid]="invalid(form.controls.name)"` and `<small class="text-red-600">` under the field, `<app-form-errors [messages]="errors()" />` for API errors, submit `<p-button type="submit" [loading]="isSubmitting()" />`.
- PrimeNG one module per import (`InputTextModule`, `DatePickerModule`, `SelectModule`, `ButtonModule`); inputs `pInputText` / `<p-datepicker>` / `<p-select>` with `formControlName` and `fluid`. Add the Aura theme of a new PrimeNG component to `core/theme/scheduling-preset.ts`.
- The API service is called only through the source; never `HttpClient` from a form component.

## Step 1: Clarify scope

- **Placement**: a routed page or a dialog over a list.
- **Source**: create-only, entity by id (create and edit), or a row the parent holds; lookups for selects.
- **Fields**: control name (matches the request contract), type, label, required, options.
- **Validation**: validators, extra rules for `validateBeforeSave`, server error codes to expect (add a UI text to `API_ERROR_MESSAGES` only if the server message is not fit for the screen).
- **After save**: the default reload, navigate, or emit to the parent.

## Step 2: The component

The worked example is `features/patients/create-patient/create-patient.ts`:

```typescript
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
    return { ...rest, dateOfBirth: toIsoDate(dateOfBirth) }; // local calendar date, see create-patient.ts
  }

  protected override afterSave(): void {
    this.markSaved();
    this.notifier.success(this.savedMessage);
    void this.router.navigate(['/patients']);
  }
}
```

An edit form for an entity with `get(id)`, `create` and `update(id, payload)` on its API service needs no overrides at all:

```typescript
export class EditAppointment extends FormComponent<Appointment | null, AppointmentInput> {
  private fb = inject(FormBuilder);
  readonly id = input<string>();
  protected readonly form = this.fb.nonNullable.group({ /* ... */ });
  protected readonly source = entitySource(inject(AppointmentApi), this.id);
  protected readonly savedMessage = 'Appointment saved.';
}
```

A dialog over a list extends `DialogFormComponent`, uses `entityValueSource(api, row)`, and wraps its form in `<app-form-dialog>`. The parent renders it only while open and reloads on `(saved)`.

## Step 3: Verify

```
cd Frontend\Angular\Scheduling.AngularApp
npm run build
npm run test
```

`build` runs the template type check, which catches template access to members the tests do not. Add a spec in the style of `create-patient.spec.ts` (`provideZonelessChangeDetection()`, the API mocked with `vi.fn`, `await fixture.whenStable()`): it blocks an invalid form, saves the expected payload, shows an API error, and the leave guard asks with unsaved input but not right after saving.
