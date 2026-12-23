import { valuesEqual } from "./changedUpdateFields";

// An open editor keeps the user's input when the entity it edits refetches, but should not keep showing
// data the server has since replaced. Rebasing moves the form onto the refetched entity: fields the user
// has not touched (still equal to the baseline the form was filled from) take the new values, and touched
// fields keep the user's input. The caller then adopts the refetched entity as its new baseline.

// The server takes a saved tag list as the item's whole set, and removing a tag from an item also removes it from
// the performers there. A touched tag list is therefore rebased tag by tag, so that it does not drop tags added since.
const TAG_ID_FIELDS: ReadonlySet<PropertyKey> = new Set(["selectedTagIds"]);

function rebaseIds(current: number[], baseline: number[], next: number[]): number[] {
  const removed = new Set(baseline.filter((id) => !current.includes(id)));
  const added = current.filter((id) => !baseline.includes(id) && !next.includes(id));
  return [...next.filter((id) => !removed.has(id)), ...added];
}

/** The fields of `next` that should replace `current`: untouched since `baseline`, and changed on the server. Lists in TAG_ID_FIELDS are merged. */
export function untouchedFieldUpdates<T extends object>(current: T, baseline: T, next: T): Partial<T> {
  const updates: Partial<T> = {};
  for (const key of Object.keys(next) as (keyof T)[]) {
    if (valuesEqual(current[key], baseline[key]) && !valuesEqual(current[key], next[key])) {
      updates[key] = next[key];
    } else if (TAG_ID_FIELDS.has(key) && !valuesEqual(baseline[key], next[key])) {
      updates[key] = rebaseIds(
        current[key] as number[],
        baseline[key] as number[],
        next[key] as number[],
      ) as T[keyof T];
    }
  }
  return updates;
}

export type FormFieldSetters<T> = { [K in keyof T]: (value: T[K]) => void };

/** Applies field values to an editor that keeps one piece of state per field. */
export function applyFormFields<T extends object>(values: Partial<T>, setters: FormFieldSetters<T>) {
  for (const key of Object.keys(values) as (keyof T)[]) {
    setters[key](values[key] as T[keyof T]);
  }
}
