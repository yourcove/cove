import type { CustomFieldDefinition, Video, VideoReviewEdits } from "../api/types";
import { ConfiguredFieldInput, CustomFieldDisplayValue, normalizeConfiguredFieldValue } from "./CustomFields";
import { isEmptyValue, renderDiffValue, type DiffField, type DiffFieldEdit } from "./MetadataDiff";
import { EntityReferenceSelector } from "./EntityReferenceSelector";
import { IsoDateInput, isValidPartialIsoDate } from "./IsoDateInput";

/** The single values the review lets a person type, in the order it shows them. */
export const EDITABLE_FIELDS = [
  { key: "title", label: "Title" },
  { key: "code", label: "Code" },
  { key: "details", label: "Details" },
  { key: "director", label: "Director" },
  { key: "date", label: "Date" },
  { key: "productionDate", label: "Production Date" },
  { key: "studio", label: "Studio" },
] as const;

export type EditableFieldKey = (typeof EDITABLE_FIELDS)[number]["key"];

/**
 * What the person typed in a video's review, in place of both the source's value and the video's own. A
 * field that is not here is not edited; an empty text, or a studio that is null, clears the field.
 */
export type TaggerFieldEdits = Partial<Record<Exclude<EditableFieldKey, "studio">, string>> & {
  studio?: { id: number; name: string } | null;
  /** By custom field key: the input as typed, and the value it saves (null clears the field). */
  customFields?: Record<string, { raw: unknown; value: unknown }>;
};

/** The review's key for a custom field, which can share a name with one of the fields above. */
export const customFieldKey = (definition: Pick<CustomFieldDefinition, "key">) => `custom:${definition.key}`;

/** A JSON field needs the room and the checks of the video's own edit form. */
export const editableCustomFields = (definitions: CustomFieldDefinition[] | undefined) =>
  (definitions ?? []).filter((definition) => definition.type !== "json");

const isDateField = (key: string) => key === "date" || key === "productionDate";

/** The labels of edited dates that cannot be saved as they are. */
export const invalidEditLabels = (edits: TaggerFieldEdits | undefined) =>
  EDITABLE_FIELDS.filter(
    ({ key }) => isDateField(key) && !isValidPartialIsoDate((edits?.[key] as string | undefined) ?? ""),
  ).map(({ label }) => label);

export const hasFieldEdit = (edits: TaggerFieldEdits | undefined, key: string) =>
  edits != null && Object.hasOwn(edits, key);

/** The edits after one field changed; `undefined` takes the edit back. */
export function withFieldEdit(
  edits: TaggerFieldEdits | undefined,
  key: EditableFieldKey,
  value: TaggerFieldEdits[EditableFieldKey],
): TaggerFieldEdits | undefined {
  const next: TaggerFieldEdits = { ...edits, [key]: value };
  if (value === undefined) delete next[key];
  return Object.keys(next).length > 0 ? next : undefined;
}

/** The edits after one custom field changed; `reset` takes the edit back. */
export function withCustomFieldEdit(
  edits: TaggerFieldEdits | undefined,
  definition: CustomFieldDefinition,
  raw: unknown,
  reset = false,
): TaggerFieldEdits | undefined {
  const { customFields, ...rest } = edits ?? {};
  const next = { ...customFields };
  if (reset) delete next[definition.key];
  else {
    const blank = isEmptyValue(raw) || (typeof raw === "string" && !raw.trim());
    // What does not convert is sent as it is, so the server names the problem; it must not read as a clear.
    next[definition.key] = { raw, value: blank ? null : (normalizeConfiguredFieldValue(raw, definition) ?? raw) };
  }
  const all = Object.keys(next).length > 0 ? { ...rest, customFields: next } : rest;
  return Object.keys(all).length > 0 ? all : undefined;
}

/** The edits in the shape both apply requests take; absent when there are none. */
export function fieldEditsRequest(edits: TaggerFieldEdits | undefined): VideoReviewEdits | undefined {
  if (!edits) return undefined;
  const { studio, date, productionDate, customFields, ...texts } = edits;
  const clearFields = [
    date === "" ? "date" : null,
    productionDate === "" ? "productionDate" : null,
    studio === null ? "studioId" : null,
  ].filter((field) => field != null);
  return {
    ...texts,
    date: date || undefined,
    productionDate: productionDate || undefined,
    studioId: studio?.id,
    clearFields: clearFields.length > 0 ? clearFields : undefined,
    customFields:
      customFields && Object.fromEntries(Object.entries(customFields).map(([key, { value }]) => [key, value])),
  };
}

export interface TaggerFieldEditing {
  edits?: TaggerFieldEdits;
  /** The fields whose input is open although nothing has been typed yet. */
  open: ReadonlySet<string>;
  onOpenChange: (key: string, open: boolean) => void;
  onEdit: (key: EditableFieldKey, value: TaggerFieldEdits[EditableFieldKey]) => void;
  /** The video custom fields that can be edited here, and the keys of those that always have a row. */
  customFields?: CustomFieldDefinition[];
  pinnedCustomFields?: string[];
  onEditCustomField?: (definition: CustomFieldDefinition, raw: unknown, reset?: boolean) => void;
}

const inputClass =
  "w-full rounded border border-border bg-input px-2 py-1 text-[13px] text-foreground focus:border-accent focus:outline-none";

const editorId = (video: Video, key: string) => `tagger-edit-${video.id}-${key}`;

/** Focus follows the person into the input they opened, and back to the button that opened it. */
const focusWithin = (id: string) =>
  requestAnimationFrame(() => {
    const element = document.getElementById(id);
    // A chosen studio's chip comes before the search, and Enter on its button would take the studio off.
    (element?.matches("button") ? element : element?.querySelector<HTMLElement>("input, textarea, select"))?.focus();
  });

/** Opens a field's input and moves there. */
export function startFieldEdit(video: Video, editing: TaggerFieldEditing, key: string) {
  editing.onOpenChange(key, true);
  focusWithin(editorId(video, key));
}

/**
 * The review row's hooks for editing one field. The input starts from the value the row had selected,
 * and an edit replaces that choice until it is reset.
 */
export function fieldEdit(
  video: Video,
  editing: TaggerFieldEditing,
  key: EditableFieldKey,
  label: string,
  selected: { text?: string | null; studioId?: number },
): DiffFieldEdit {
  const edited = hasFieldEdit(editing.edits, key);
  const id = editorId(video, key);
  const name = `Edit ${label}`;
  let editor: DiffFieldEdit["editor"];
  if (edited || editing.open.has(key)) {
    if (key === "studio") {
      const studio = editing.edits?.studio;
      editor = (disabled) => (
        <EntityReferenceSelector
          entityType="studio"
          value={edited ? studio?.id : selected.studioId}
          onChange={(studioId, option) =>
            editing.onEdit("studio", studioId == null ? null : { id: studioId, name: option?.label ?? "" })
          }
          inputAriaLabel={name}
          inputClassName={inputClass}
          placeholder="Search studios..."
          resultsMaxHeight={128}
          disabled={disabled}
        />
      );
    } else {
      const value = (edited ? editing.edits?.[key] : selected.text) ?? "";
      editor = (disabled) =>
        key === "details" ? (
          <textarea
            aria-label={name}
            value={value}
            rows={3}
            disabled={disabled}
            onChange={(event) => editing.onEdit(key, event.target.value)}
            className={inputClass}
          />
        ) : isDateField(key) ? (
          <IsoDateInput
            aria-label={name}
            aria-invalid={!isValidPartialIsoDate(value) || undefined}
            value={value}
            disabled={disabled}
            onChange={(event) => editing.onEdit(key, event.target.value)}
            className={inputClass}
          />
        ) : (
          <input
            aria-label={name}
            value={value}
            disabled={disabled}
            onChange={(event) => editing.onEdit(key, event.target.value)}
            className={inputClass}
          />
        );
    }
  }
  return {
    id,
    edited,
    editor,
    onStart: () => startFieldEdit(video, editing, key),
    onReset: () => {
      editing.onOpenChange(key, false);
      if (edited) editing.onEdit(key, undefined);
      focusWithin(`${id}-start`);
    },
  };
}

/** The rows of the custom fields that are chosen in the settings, opened, or edited. No source fills them. */
export function customFieldRows(video: Video, editing: TaggerFieldEditing): { field: DiffField; current: unknown }[] {
  return (editing.customFields ?? []).flatMap((definition) => {
    const key = customFieldKey(definition);
    const typed = editing.edits?.customFields?.[definition.key];
    const pinned = editing.pinnedCustomFields?.includes(definition.key) ?? false;
    if (!pinned && !typed && !editing.open.has(key)) return [];
    const current = video.customFields?.[definition.key] ?? null;
    const label = definition.label || definition.key;
    const id = editorId(video, key);
    const edit: DiffFieldEdit = {
      id,
      edited: typed != null,
      ownOnly: true,
      pinned,
      editor: (disabled) => (
        <fieldset disabled={disabled} className="min-w-0">
          <ConfiguredFieldInput
            definition={definition}
            value={typed ? typed.raw : current}
            onChange={(raw) => editing.onEditCustomField?.(definition, raw)}
            onJsonValidityChange={() => {}}
            ariaLabel={`Edit ${label}`}
            longTextRows={3}
          />
        </fieldset>
      ),
      onStart: () => startFieldEdit(video, editing, key),
      onReset: () => {
        editing.onOpenChange(key, false);
        if (typed) editing.onEditCustomField?.(definition, undefined, true);
      },
    };
    const render = (value: unknown) =>
      isEmptyValue(value) ? renderDiffValue(value) : <CustomFieldDisplayValue definition={definition} value={value} />;
    return [{ field: { key, label, readOnly: true, render, edit }, current }];
  });
}

/** Offers the fields the review has no row for: neither side differs there, or the source has nothing. */
export function EditAnotherField({
  video,
  shown,
  editing,
  disabled,
}: {
  video: Video;
  /** The fields that already have a row with a way to edit them. */
  shown: DiffField[];
  editing: TaggerFieldEditing;
  disabled?: boolean;
}) {
  const without = <T extends { key: string }>(fields: readonly T[]) =>
    fields.filter(({ key }) => !shown.some((field) => field.key === key));
  const fields = without(EDITABLE_FIELDS);
  const customFields = without(
    (editing.customFields ?? []).map((definition) => ({
      key: customFieldKey(definition),
      label: definition.label || definition.key,
    })),
  );
  if (fields.length + customFields.length === 0) return null;
  const options = (entries: { key: string; label: string }[]) =>
    entries.map(({ key, label }) => (
      <option key={key} value={key}>
        {label}
      </option>
    ));
  return (
    <select
      aria-label="Edit another field"
      value=""
      disabled={disabled}
      onChange={(event) => {
        if (event.target.value) startFieldEdit(video, editing, event.target.value);
      }}
      className="cursor-pointer rounded border border-border bg-surface px-2 py-1 text-xs text-secondary hover:text-foreground focus:border-accent focus:outline-none disabled:opacity-60"
    >
      <option value="">+ Edit another field</option>
      {options(fields)}
      {customFields.length > 0 ? <optgroup label="Custom fields">{options(customFields)}</optgroup> : null}
    </select>
  );
}
