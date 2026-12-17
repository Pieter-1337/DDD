import { Type, forwardRef } from '@angular/core';
import { CanDeactivateFn } from '@angular/router';

/**
 * Implemented by every FormComponent. Also a DI token: a component that provides itself under it
 * (provideUnsavedChanges) can be found by a parent with viewChild(UnsavedChanges).
 */
export abstract class UnsavedChanges {
  abstract hasUnsavedChanges(): boolean;
  /** Runs `proceed` right away when nothing changed, otherwise after the user confirms; `stay` when they cancel. */
  abstract confirmLeave(proceed: () => void, stay?: () => void): void;
}

export function provideUnsavedChanges(component: () => Type<UnsavedChanges>) {
  return { provide: UnsavedChanges, useExisting: forwardRef(component) };
}

/** Route guard for pages whose component is a FormComponent: asks before navigating away from unsaved changes. */
export const unsavedChangesGuard: CanDeactivateFn<UnsavedChanges> = (component) =>
  new Promise<boolean>((resolve) => component.confirmLeave(() => resolve(true), () => resolve(false)));
