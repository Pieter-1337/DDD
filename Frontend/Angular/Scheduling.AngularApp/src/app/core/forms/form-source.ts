import { Signal } from '@angular/core';
import { Observable, forkJoin, of } from 'rxjs';

/** Where a form's data comes from and goes to. `FormComponent` loads, fills and saves through it. */
export interface FormSource<TModel, TPayload> {
  load(): Observable<TModel>;
  save(payload: TPayload): Observable<unknown>;
  /** Load again whenever this signal changes, e.g. the route id. Without it the form loads once. */
  key?: Signal<unknown>;
}

/** An API service whose entities are fetched, created and updated by id. */
export interface EntityApi<TModel, TPayload> {
  get(id: string): Observable<TModel>;
  create(payload: TPayload): Observable<unknown>;
  update(id: string, payload: TPayload): Observable<unknown>;
}

/** One resource that is read and replaced as a whole (a settings document, a list saved in one go). */
export function singletonSource<TModel, TPayload = TModel>(
  load: () => Observable<TModel>,
  save: (payload: TPayload) => Observable<unknown>,
): FormSource<TModel, TPayload> {
  return { load, save };
}

/** A form that only creates (no edit): starts empty (model null) and saves with `create`. */
export function createOnlySource<TPayload>(create: (payload: TPayload) => Observable<unknown>): FormSource<null, TPayload> {
  return { load: () => of(null), save: create };
}

/** Edits the entity with this id, fetched from the API; without an id the form creates a new one (model null). */
export function entitySource<TModel, TPayload>(
  api: EntityApi<TModel, TPayload>,
  id: Signal<string | null | undefined>,
): FormSource<TModel | null, TPayload> {
  return {
    key: id,
    load: () => {
      const current = id();
      return current ? api.get(current) : of(null);
    },
    save: (payload) => {
      const current = id();
      return current ? api.update(current, payload) : api.create(payload);
    },
  };
}

/** Edits an entity the caller already holds (a list row in a dialog); null creates a new one. */
export function entityValueSource<TModel extends { id: string }, TPayload>(
  api: Pick<EntityApi<TModel, TPayload>, 'create' | 'update'>,
  entity: Signal<TModel | null>,
): FormSource<TModel | null, TPayload> {
  return {
    key: entity,
    load: () => of(entity()),
    save: (payload) => {
      const current = entity();
      return current ? api.update(current.id, payload) : api.create(payload);
    },
  };
}

/** Loads lookup data (select options) together with the model, so `fill` gets both and one error path covers both. */
export function withLookups<TModel, TPayload, TLookups>(
  source: FormSource<TModel, TPayload>,
  lookups: () => Observable<TLookups>,
): FormSource<{ model: TModel; lookups: TLookups }, TPayload> {
  return {
    key: source.key,
    load: () => forkJoin({ model: source.load(), lookups: lookups() }),
    save: (payload) => source.save(payload),
  };
}
