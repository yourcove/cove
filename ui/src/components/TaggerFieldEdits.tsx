import type { Video, VideoReviewEdits } from "../api/types";
import type { DiffField, DiffFieldEdit } from "./MetadataDiff";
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
};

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

/** The edits in the shape both apply requests take; absent when there are none. */
export function fieldEditsRequest(edits: TaggerFieldEdits | undefined): VideoReviewEdits | undefined {
  if (!edits) return undefined;
  const { studio, date, productionDate, ...texts } = edits;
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
  };
}

export interface TaggerFieldEditing {
  edits?: TaggerFieldEdits;
  /** The fields whose input is open although nothing has been typed yet. */
  open: ReadonlySet<string>;
  onOpenChange: (key: EditableFieldKey, open: boolean) => void;
  onEdit: (key: EditableFieldKey, value: TaggerFieldEdits[EditableFieldKey]) => void;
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
export function startFieldEdit(video: Video, editing: TaggerFieldEditing, key: EditableFieldKey) {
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
  const fields = EDITABLE_FIELDS.filter(({ key }) => !shown.some((field) => field.key === key));
  if (fields.length === 0) return null;
  return (
    <select
      aria-label="Edit another field"
      value=""
      disabled={disabled}
      onChange={(event) => {
        const field = fields.find(({ key }) => key === event.target.value);
        if (field) startFieldEdit(video, editing, field.key);
      }}
      className="cursor-pointer rounded border border-border bg-surface px-2 py-1 text-xs text-secondary hover:text-foreground focus:border-accent focus:outline-none disabled:opacity-60"
    >
      <option value="">+ Edit another field</option>
      {fields.map(({ key, label }) => (
        <option key={key} value={key}>
          {label}
        </option>
      ))}
    </select>
  );
}
