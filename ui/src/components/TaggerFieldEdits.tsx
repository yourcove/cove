import { useLayoutEffect, useRef } from "react";
import { Plus } from "lucide-react";
import type { CustomFieldDefinition, Video, VideoReviewEdits } from "../api/types";
import { ConfiguredFieldInput, CustomFieldDisplayValue, normalizeConfiguredFieldValue } from "./CustomFields";
import { isEmptyValue, renderDiffValue, type DiffField, type DiffFieldEdit } from "./MetadataDiff";
import { DismissibleMenu } from "./TaggerShared";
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
  customFields?: Record<string, CustomFieldEdit>;
};

interface CustomFieldEdit {
  raw: unknown;
  value: unknown;
  /** Why the input cannot be saved: it does not convert, or the browser cannot read it and reports it as empty. */
  problem?: string;
}

/** The review's key for a custom field, which can share a name with one of the fields above. */
export const customFieldKey = (definition: Pick<CustomFieldDefinition, "key">) => `custom:${definition.key}`;

/** A JSON field needs the room and the checks of the video's own edit form. */
export const editableCustomFields = (definitions: CustomFieldDefinition[] | undefined) =>
  (definitions ?? []).filter((definition) => definition.type !== "json");

const isDateField = (key: string) => key === "date" || key === "productionDate";

/** What is wrong with the edits that cannot be saved as they are, a sentence each. */
export const invalidEditMessages = (edits: TaggerFieldEdits | undefined) => [
  ...EDITABLE_FIELDS.filter(
    ({ key }) => isDateField(key) && !isValidPartialIsoDate((edits?.[key] as string | undefined) ?? ""),
  ).map(({ label }) => `${label}: use YYYY, YYYY-MM, or YYYY-MM-DD.`),
  ...Object.values(edits?.customFields ?? {}).flatMap(({ problem }) => problem ?? []),
];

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

/**
 * The value an input saves; null clears the field. What does not convert, whole or in one of its lines, is
 * undefined: it must not read as a clear or lose a line.
 */
function customFieldValue(raw: unknown, definition: CustomFieldDefinition) {
  if (isEmptyValue(raw) || (typeof raw === "string" && !raw.trim())) return null;
  const value = normalizeConfiguredFieldValue(raw, definition);
  if (typeof raw === "string" && Array.isArray(value)) {
    const lines = raw.split("\n").filter((line) => line.trim());
    if (value.length < lines.length) return undefined;
  }
  return value;
}

const TIMESTAMP =
  /^(\d{4}-\d{2}-\d{2})[T ]([01]\d|2[0-3]):[0-5]\d(:[0-5]\d(\.\d{1,7})?)?(Z|[+-](0\d|1[0-4]):[0-5]\d)?$/i;

/**
 * What is wrong with a typed date or timestamp. The server would guess at some of these: it stores a custom
 * date as a whole day, so a year and month alone would become the first of that month.
 */
function customDateProblem(raw: unknown, { type }: CustomFieldDefinition) {
  if ((type !== "date" && type !== "timestamp") || typeof raw !== "string") return undefined;
  const isWholeDate = (text: string) => text.length === 10 && isValidPartialIsoDate(text);
  const entries = raw
    .split("\n")
    .map((line) => line.trim())
    .filter(Boolean);
  if (type === "date") return entries.every(isWholeDate) ? undefined : "use YYYY-MM-DD.";
  return entries.every((entry) => isWholeDate(TIMESTAMP.exec(entry)?.[1] ?? ""))
    ? undefined
    : "use YYYY-MM-DDTHH:mm or YYYY-MM-DDTHH:mm:ss, optionally followed by Z or an offset such as +02:00.";
}

/** The edits after one custom field changed; without a change the edit is taken back. */
export function withCustomFieldEdit(
  edits: TaggerFieldEdits | undefined,
  definition: CustomFieldDefinition,
  change: { raw: unknown; problem?: string } | undefined,
): TaggerFieldEdits | undefined {
  const { customFields, ...rest } = edits ?? {};
  const next = { ...customFields };
  if (change) {
    const value = customFieldValue(change.raw, definition);
    const reason =
      customDateProblem(change.raw, definition) ??
      (value === undefined
        ? "a value cannot be read."
        : Array.isArray(value) && !definition.isMultiValue
          ? "use a single line." // A pasted line break reads as a list, which the server refuses here.
          : undefined);
    const problem = change.problem ?? (reason && `${definition.label || definition.key}: ${reason}`);
    next[definition.key] = { raw: change.raw, value: value ?? null, problem };
  } else delete next[definition.key];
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
  /** Keeps the inputs' ids apart from another review of the same video on the page. */
  idPrefix?: string;
  onEditCustomField?: (definition: CustomFieldDefinition, change?: { raw: unknown; problem?: string }) => void;
}

const inputClass =
  "w-full rounded border border-border bg-input px-2 py-1 text-[13px] text-foreground focus:border-accent focus:outline-none";

const editorId = (video: Video, { idPrefix = "tagger" }: TaggerFieldEditing, key: string) =>
  `${idPrefix}-edit-${video.id}-${key}`;

const menuId = (video: Video, editing: TaggerFieldEditing) => editorId(video, editing, "another");

/**
 * Focus follows the person into the input they opened, and back to the button that opened it, or to the
 * menu when the row went with its edit. The first of the ids that is on the page is used.
 */
const focusWithin = (...ids: string[]) =>
  requestAnimationFrame(() => {
    const element = ids.map((id) => document.getElementById(id)).find((found) => found != null);
    // A chosen studio's chip comes before the search, and Enter on its button would take the studio off.
    const input =
      element?.querySelector<HTMLElement>("input, textarea, select") ?? element?.querySelector<HTMLElement>("button");
    (element?.matches("button, summary") ? element : input)?.focus();
  });

/** Opens a field's input and moves there. */
export function startFieldEdit(video: Video, editing: TaggerFieldEditing, key: string) {
  editing.onOpenChange(key, true);
  focusWithin(editorId(video, editing, key));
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
  const id = editorId(video, editing, key);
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
    onReset: (moveFocus = true) => {
      editing.onOpenChange(key, false);
      if (edited) editing.onEdit(key, undefined);
      if (moveFocus) focusWithin(`${id}-start`, menuId(video, editing));
    },
  };
}

/**
 * A yes-or-no field as a checkbox. A field without a value is neither: it shows a gray dash, and Clear
 * goes back to it, which a plain checkbox could not tell from False.
 */
function BooleanFieldInput({
  label,
  value,
  onChange,
}: {
  label: string;
  value: unknown;
  onChange: (value: boolean | null) => void;
}) {
  const ref = useRef<HTMLInputElement>(null);
  const isSet = typeof value === "boolean";
  useLayoutEffect(() => {
    if (ref.current) ref.current.indeterminate = !isSet;
  }, [isSet]);
  return (
    <span className="flex items-center gap-2 py-1">
      <label className="inline-flex cursor-pointer items-center gap-2">
        <input
          ref={ref}
          type="checkbox"
          aria-label={`Edit ${label}`}
          checked={value === true}
          onChange={(event) => onChange(event.target.checked)}
          className={`h-4 w-4 ${isSet ? "accent-accent" : "accent-muted"}`}
        />
        <span className={isSet ? "text-foreground" : "text-muted"}>
          {isSet ? (value ? "True" : "False") : "Not set"}
        </span>
      </label>
      {isSet ? (
        <button
          type="button"
          aria-label={`Clear ${label}`}
          onClick={() => {
            onChange(null);
            ref.current?.focus(); // The button goes away with the value.
          }}
          className="rounded px-1.5 py-0.5 text-[11px] text-muted hover:bg-card-hover hover:text-foreground"
        >
          Clear
        </button>
      ) : null}
    </span>
  );
}

const isPinned = (editing: TaggerFieldEditing, definition: CustomFieldDefinition) =>
  editing.pinnedCustomFields?.includes(definition.key) ?? false;

const isCustomFieldOpen = (editing: TaggerFieldEditing, definition: CustomFieldDefinition) =>
  isPinned(editing, definition) ||
  editing.edits?.customFields?.[definition.key] != null ||
  editing.open.has(customFieldKey(definition));

/** A custom field's counterpart to `fieldEdit`; `ownOnly` when neither side of the review has a value to choose. */
export function customFieldEdit(
  video: Video,
  editing: TaggerFieldEditing,
  definition: CustomFieldDefinition,
  selected: unknown,
  ownOnly = false,
): DiffFieldEdit {
  const key = customFieldKey(definition);
  const typed = editing.edits?.customFields?.[definition.key];
  const pinned = isPinned(editing, definition);
  const open = isCustomFieldOpen(editing, definition);
  const label = definition.label || definition.key;
  const id = editorId(video, editing, key);
  // A number input that holds something else reports an empty value, which must not clear the field.
  let problem: string | undefined;
  const noteProblem = (input: EventTarget) => {
    problem = input instanceof HTMLInputElement && input.validity.badInput ? `${label}: enter a number.` : undefined;
    // An emptied input that was unreadable before reports no change of its own.
    if (problem || typed?.problem)
      editing.onEditCustomField?.(definition, { raw: (input as HTMLInputElement).value ?? "", problem });
  };
  return {
    id,
    edited: typed != null,
    ownOnly,
    pinned,
    editor: !open
      ? undefined
      : (disabled) => (
          <fieldset
            disabled={disabled}
            className="min-w-0" // Not the capture phase: React would draw the row again before the input's own handler runs, which
            // would then not see the problem.
            onInput={(event) => noteProblem(event.target)}
          >
            {definition.type === "boolean" && !definition.isMultiValue ? (
              <BooleanFieldInput
                label={label}
                value={typed ? typed.raw : selected}
                onChange={(raw) => editing.onEditCustomField?.(definition, { raw })}
              />
            ) : (
              <ConfiguredFieldInput
                definition={definition}
                value={typed ? typed.raw : selected}
                onChange={(raw) => editing.onEditCustomField?.(definition, { raw, problem })}
                onJsonValidityChange={() => {}}
                ariaLabel={`Edit ${label}`}
                longTextRows={3}
              />
            )}
          </fieldset>
        ),
    onStart: () => startFieldEdit(video, editing, key),
    onReset: (moveFocus = true) => {
      editing.onOpenChange(key, false);
      if (typed) editing.onEditCustomField?.(definition);
      if (moveFocus) focusWithin(...(pinned ? [id] : ownOnly ? [] : [`${id}-start`]), menuId(video, editing));
    },
  };
}

/** A custom field's value as its type reads. */
export const customFieldRender = (definition: CustomFieldDefinition) => (value: unknown) =>
  isEmptyValue(value) ? renderDiffValue(value) : <CustomFieldDisplayValue definition={definition} value={value} />;

/** The rows of the custom fields that are chosen in the settings, opened, or edited. No source fills them. */
export function customFieldRows(video: Video, editing: TaggerFieldEditing): { field: DiffField; current: unknown }[] {
  return (editing.customFields ?? [])
    .filter((definition) => isCustomFieldOpen(editing, definition))
    .map((definition) => {
      const current = video.customFields?.[definition.key] ?? null;
      return {
        field: {
          key: customFieldKey(definition),
          label: definition.label || definition.key,
          readOnly: true,
          render: customFieldRender(definition),
          edit: customFieldEdit(video, editing, definition, current, true),
        },
        current,
      };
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
      <button
        key={key}
        type="button"
        onClick={(event) => {
          event.currentTarget.closest("details")?.removeAttribute("open");
          startFieldEdit(video, editing, key);
        }}
        className="rounded px-2 py-1 text-left text-xs text-foreground hover:bg-card-hover"
      >
        {label}
      </button>
    ));
  return (
    <DismissibleMenu className={`relative ${disabled ? "pointer-events-none opacity-60" : ""}`}>
      <summary
        id={menuId(video, editing)}
        role="button"
        aria-disabled={disabled || undefined}
        tabIndex={disabled ? -1 : undefined}
        className="inline-flex cursor-pointer list-none items-center gap-1 rounded border border-border bg-surface px-2 py-1 text-xs text-secondary hover:text-foreground [&::-webkit-details-marker]:hidden"
      >
        <Plus className="h-3 w-3" />
        Edit another field
      </summary>
      <div className="styled-dropdown-panel absolute bottom-full left-0 z-30 sm:left-auto sm:right-0 mb-1 flex max-h-72 w-52 flex-col overflow-y-auto rounded border border-border bg-card p-1 shadow-xl">
        {options(fields)}
        {customFields.length > 0 ? <p className="px-2 pb-0.5 pt-1.5 text-[11px] text-muted">Custom fields</p> : null}
        {options(customFields)}
      </div>
    </DismissibleMenu>
  );
}
