import { useId, useState, type ReactNode } from "react";
import { AlertTriangle, Check, Minus, Pencil, Plus, Undo2 } from "lucide-react";
import {
  diffListItems,
  FieldEditButton,
  renderDiffValue,
  scalarStatus,
  isOfferedItem,
  sourceAwaitsCreate,
  WaitingNote,
  type DiffField,
  type DiffRecord,
  type DiffSelection,
  type DiffSide,
} from "./MetadataDiff";

/** A review footer's one-line change sentence. It is cut to the row's width, so the hover holds all of it. */
export function ChangeSummaryLine({ changes }: { changes: { text: string }[] }) {
  const text = changes.map((change) => change.text).join(" · ");
  return (
    <span title={text} className="hidden min-w-0 flex-1 truncate text-[11px] text-muted sm:inline">
      {text}
    </span>
  );
}

/** A scalar that changes nothing and is not being edited has no row of its own. */
export function isFoldedField(field: DiffField, source: DiffRecord, target: DiffRecord, value: DiffSelection) {
  if (field.kind === "list" || field.waiting || field.edit?.editor) return false;
  const status = scalarStatus(field, source, target);
  return (
    Boolean(field.readOnly) ||
    status === "identical" ||
    status === "unavailable" ||
    (status === "keptOnly" && value[field.key] !== "source")
  );
}

/**
 * The compact reading of a `MetadataDiff` selection: one line per field that changes, a check mark
 * when the incoming value simply lands, an inline two-way choice when the kept record already has a
 * different value, and every unchanged field folded into a single line. Classification follows
 * `summarizeDiff` so this view and the footer sentence never disagree. The full side-by-side rows
 * stay available for anything this view does not let the person do (per-item chips, hand edits).
 */
export function MetadataDiffSummary({
  fields,
  source,
  target,
  value,
  onChange,
  disabled = false,
  tickable = false,
}: {
  fields: DiffField[];
  source: DiffRecord;
  target: DiffRecord;
  value: DiffSelection;
  onChange: (value: DiffSelection) => void;
  disabled?: boolean;
  /**
   * Every row that the incoming side could change starts with a tick for whether it does, instead of a
   * choice between the two values. A list is ticked unless its preset keeps only the kept side.
   */
  tickable?: boolean;
}) {
  const instanceId = useId();
  const incoming = source.sentenceLabel ?? source.label.toLowerCase();
  const kept = target.sentenceLabel ?? target.label.toLowerCase();
  const rows: ReactNode[] = [];
  const unchanged: string[] = [];
  const tick = (field: DiffField, checked: boolean, onTick: (checked: boolean) => void) => (
    <input
      type="checkbox"
      checked={checked}
      disabled={disabled}
      onChange={(event) => onTick(event.target.checked)}
      aria-label={`Bring in ${field.label}`}
      title={`Bring in ${field.label} from ${incoming}`}
      className="h-4 w-4 cursor-pointer rounded border-border accent-accent disabled:cursor-default disabled:opacity-60"
    />
  );

  for (const field of fields) {
    if (field.waiting) {
      // Nothing about it is known yet, so nothing is counted or offered; the row only says why.
      if (field.kind !== "list" || diffListItems(field, source, target).length > 0)
        rows.push(
          <SummaryRow key={field.key} tone="wait" label={field.label}>
            <WaitingNote note={field.waiting} />
          </SummaryRow>,
        );
      continue;
    }
    if (field.kind === "list") {
      const items = diffListItems(field, source, target);
      if (items.length === 0) continue;
      const selected = Array.isArray(value[field.key]) ? (value[field.key] as string[]) : [];
      const chosen = new Set(selected);
      const known = new Set(items.map((item) => item.id));
      const added = items.filter((item) => !item.inTarget && chosen.has(item.id));
      const extra = selected.filter((id) => !known.has(id));
      const removed = items.filter((item) => item.inTarget && !chosen.has(item.id));
      const isNew = (item: (typeof items)[number]) => field.itemIsNew?.(item.result) ?? false;
      // In a field whose new items start unchosen, one nobody chose to create was never on its way in, so
      // it is not "left out"; it is listed apart, the way the review row lists it.
      const notAdded = items.filter((item) => !item.inTarget && !chosen.has(item.id));
      const isOffered = (item: (typeof items)[number]) => isOfferedItem(field, item.result);
      const leftOut = notAdded.filter((item) => !isOffered(item));
      const notInLibrary = notAdded.filter(isOffered);
      const present = items.filter((item) => item.inTarget && chosen.has(item.id)).length;
      const changes = added.length + extra.length + removed.length;
      if (!changes && !notAdded.length) {
        unchanged.push(field.label);
        continue;
      }
      const renderItem = field.renderItem ?? field.render ?? renderDiffValue;
      const created = added.filter(isNew).length;
      const setMode = field.onModeSelect;
      const ticked = field.activeMode !== "target";
      const skipped = tickable && !ticked && notAdded.length > 0;
      const counts = [
        added.length + extra.length
          ? `${added.length + extra.length} added${created ? ` (${created} new)` : ""}`
          : null,
        removed.length ? `${removed.length} removed` : null,
        skipped ? "not brought in" : null,
        leftOut.length && !skipped ? `${leftOut.length} left out` : null,
        notInLibrary.length && !skipped ? `${notInLibrary.length} not in your library` : null,
      ].filter(Boolean);
      rows.push(
        <SummaryRow
          key={field.key}
          tone={changes ? "ok" : "same"}
          label={field.label}
          how={counts.join(" · ")}
          tick={
            tickable && setMode && items.some((item) => item.inSource)
              ? tick(field, ticked, (checked) => setMode(checked ? (field.tickedMode ?? "combined") : "target"))
              : undefined
          }
        >
          <span className="flex flex-wrap items-center gap-1">
            {added.map((item) => (
              <Chip key={item.id} state={isNew(item) ? "new" : "added"}>
                {renderItem(item.result)}
              </Chip>
            ))}
            {extra.length ? <Chip state="library">{extra.length} from your library</Chip> : null}
            {removed.map((item) => (
              <Chip key={item.id} state="removed">
                {renderItem(item.result)}
              </Chip>
            ))}
            {leftOut.map((item) => (
              <Chip key={item.id} state="left-out">
                {renderItem(item.result)}
              </Chip>
            ))}
            {notInLibrary.map((item) => (
              <Chip key={item.id} state="not-in-library">
                {renderItem(item.result)}
              </Chip>
            ))}
            {present ? <span className="text-[11px] text-muted">and {present} already present</span> : null}
          </span>
        </SummaryRow>,
      );
      continue;
    }

    const status = scalarStatus(field, source, target);
    const chosen: DiffSide = value[field.key] === "source" ? "source" : "target";
    if (isFoldedField(field, source, target, value)) {
      unchanged.push(field.label);
      continue;
    }
    const render = field.render ?? renderDiffValue;
    const editButton = field.edit ? <FieldEditButton field={field} edit={field.edit} disabled={disabled} /> : undefined;
    if (field.edit?.editor) {
      // Both originals stay in view under the input, so what the typed value replaces is never a guess.
      const originals = [
        { side: "source" as const, label: incoming, shown: source.values[field.key] },
        { side: "target" as const, label: "Current", shown: target.values[field.key] },
      ].filter(
        // An input only the person fills shows the current value itself until something is typed.
        ({ shown }) => shown != null && shown !== "" && !(field.edit?.ownOnly && !field.edit.edited),
      );
      rows.push(
        <SummaryRow
          key={field.key}
          tone={field.edit.edited ? "edited" : "same"}
          label={field.label}
          how={field.edit.edited ? "edited by you" : undefined}
          action={editButton}
        >
          <span id={field.edit.id} className="block">
            {field.edit.editor(disabled)}
          </span>
          {originals.map(({ side, label, shown }) => (
            <span key={side} className="mt-1 flex min-w-0 gap-1.5 text-xs text-muted">
              <span className="shrink-0">{label}:</span>
              <ScalarValue value={shown} render={(original) => render(original, side)} />
            </span>
          ))}
        </SummaryRow>,
      );
      continue;
    }
    // The server stores provenance field keys lowercased.
    const provenance = target.provenance?.[field.key] ?? target.provenance?.[field.key.toLowerCase()];
    const keepLabel = status === "conflict" || status === "keptOnly" ? `Keep ${kept}` : "Keep empty";
    // An incoming value the library lacks is only offered, the way a new list item is: it takes the
    // explicit create action in the full rows to land, as a new tag or performer is decided there too.
    if (sourceAwaitsCreate(field)) {
      rows.push(
        <SummaryRow
          key={field.key}
          tone="warn"
          label={field.label}
          how={[provenance, status === "conflict" ? `not in your library · keeping ${kept}` : "not in your library"]
            .filter(Boolean)
            .join(" · ")}
          action={editButton}
        >
          <span className="text-muted">
            <ScalarValue value={source.values[field.key]} render={(value) => render(value, "source")} />
          </span>
        </SummaryRow>,
      );
      continue;
    }
    if (tickable) {
      const ticked = chosen === "source";
      rows.push(
        <SummaryRow
          key={field.key}
          tone={ticked ? "ok" : status === "conflict" ? "warn" : "same"}
          label={field.label}
          how={
            ticked
              ? (status === "filled" ? "fills empty" : `replaces ${kept}`) +
                (field.sourceIsNew ? " · new, will be created" : "")
              : [provenance, status === "conflict" ? `keeping ${kept}` : "keeping empty"].filter(Boolean).join(" · ")
          }
          action={editButton}
          tick={tick(field, ticked, (checked) => onChange({ ...value, [field.key]: checked ? "source" : "target" }))}
        >
          {!ticked && status === "conflict" ? (
            <ScalarValue value={target.values[field.key]} render={(shown) => render(shown, "target")} />
          ) : null}
          {/* What is not brought in stays in view, so ticking it is never a guess. */}
          <span className={ticked ? undefined : "flex min-w-0 gap-1.5 text-xs text-muted"}>
            {ticked ? null : <span className="shrink-0">{incoming}:</span>}
            <ScalarValue value={source.values[field.key]} render={(shown) => render(shown, "source")} />
          </span>
        </SummaryRow>,
      );
      continue;
    }
    if (chosen === "source") {
      // The incoming value lands; the way back is one click, so a mis-click never needs the full rows.
      rows.push(
        <SummaryRow
          key={field.key}
          tone="ok"
          label={field.label}
          how={
            (status === "filled" ? "fills empty" : status === "conflict" ? `replaces ${kept}` : "cleared") +
            (field.sourceIsNew ? " · new, will be created" : "")
          }
          action={
            <button
              type="button"
              disabled={disabled}
              onClick={() => onChange({ ...value, [field.key]: "target" })}
              aria-label={`${field.label}: ${keepLabel.toLowerCase()} instead`}
              className="inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-[11px] text-muted hover:bg-card-hover hover:text-foreground disabled:opacity-60"
            >
              <Undo2 className="h-3 w-3" />
              {keepLabel}
            </button>
          }
        >
          <ScalarValue value={source.values[field.key]} render={(value) => render(value, "source")} />
        </SummaryRow>,
      );
      continue;
    }
    // The kept side stays although the incoming side has something: the one decision worth a choice.
    const name = `${instanceId}-${field.key}`;
    rows.push(
      <SummaryRow
        key={field.key}
        tone="warn"
        label={field.label}
        how={[provenance, status === "conflict" ? `both have a value · keeping ${kept}` : "keeping empty"]
          .filter(Boolean)
          .join(" · ")}
      >
        <span role="radiogroup" aria-label={`${field.label} choice`} className="flex flex-wrap items-center gap-1.5">
          <ChoiceButton
            name={name}
            checked
            disabled={disabled}
            label={keepLabel}
            onChoose={() => onChange({ ...value, [field.key]: "target" })}
          >
            {status === "conflict" ? render(target.values[field.key], "target") : null}
          </ChoiceButton>
          <ChoiceButton
            name={name}
            checked={false}
            disabled={disabled}
            label={`Use ${incoming}`}
            onChoose={() => onChange({ ...value, [field.key]: "source" })}
          >
            {render(source.values[field.key], "source")}
          </ChoiceButton>
        </span>
      </SummaryRow>,
    );
  }

  return (
    <div className="flex flex-col divide-y divide-border/60">
      {rows}
      {unchanged.length ? (
        <SummaryRow tone="same" label="Unchanged">
          <span className="text-[11px] text-muted">{unchanged.join(" · ")}</span>
        </SummaryRow>
      ) : null}
    </div>
  );
}

function SummaryRow({
  tone,
  label,
  how,
  action,
  tick,
  children,
}: {
  tone: "ok" | "warn" | "same" | "wait" | "edited";
  label: string;
  how?: string;
  action?: ReactNode;
  /** Stands in the icon's place. */
  tick?: ReactNode;
  children: ReactNode;
}) {
  const icon =
    tone === "ok" ? (
      <Check className="h-3 w-3" />
    ) : tone === "warn" ? (
      <AlertTriangle className="h-3 w-3" />
    ) : tone === "edited" ? (
      <Pencil className="h-3 w-3" />
    ) : (
      <Minus className="h-3 w-3" />
    );
  const iconClass =
    tone === "ok"
      ? "bg-green-400/15 text-green-400"
      : tone === "warn"
        ? "bg-amber-400/15 text-amber-400"
        : tone === "edited"
          ? "bg-accent/15 text-accent"
          : "bg-border/60 text-muted";
  return (
    <div
      data-tone={tone}
      className="grid grid-cols-[18px_minmax(0,1fr)] items-center gap-x-2.5 gap-y-1 px-3 py-1.5 text-[13px] md:grid-cols-[18px_88px_minmax(0,1fr)_auto]"
    >
      {tick ?? (
        <span className={`inline-flex h-[18px] w-[18px] items-center justify-center rounded-full ${iconClass}`}>
          {icon}
        </span>
      )}
      <span className={`text-xs ${tone === "same" || tone === "wait" ? "text-muted" : "text-secondary"}`}>{label}</span>
      <span className="col-start-2 min-w-0 md:col-start-3">{children}</span>
      {how || action ? (
        <span className="col-start-2 flex flex-wrap items-center gap-x-2 text-[11px] text-muted md:col-start-4 md:justify-end">
          {how ? <span className="whitespace-nowrap">{how}</span> : null}
          {action}
        </span>
      ) : null}
    </div>
  );
}

type ChipState = "added" | "new" | "library" | "removed" | "left-out" | "not-in-library";

function Chip({ state, children }: { state: ChipState; children: ReactNode }) {
  const className: Record<ChipState, string> = {
    added: "border-green-400/50 text-green-300",
    new: "border-amber-400/50 text-amber-300",
    library: "border-green-400/50 text-green-300",
    removed: "border-dashed border-border text-muted line-through",
    "left-out": "border-dashed border-border text-muted line-through",
    "not-in-library": "border-border text-muted",
  };
  const added = state === "added" || state === "new" || state === "library";
  return (
    <span
      data-state={state}
      title={
        state === "new"
          ? "Not in your library yet; will be created"
          : state === "left-out"
            ? "Left out of this update"
            : state === "not-in-library"
              ? "Not in your library; not added"
              : undefined
      }
      className={`inline-flex max-w-full items-center gap-1 rounded-full border px-2 py-px text-[11px] ${className[state]}`}
    >
      {added ? <Plus className="h-2.5 w-2.5 shrink-0" /> : null}
      <span className="min-w-0 truncate">{children}</span>
    </span>
  );
}

const LONG_TEXT = 220;

function ScalarValue({ value, render }: { value: unknown; render: (value: unknown) => ReactNode }) {
  const [expanded, setExpanded] = useState(false);
  const long = typeof value === "string" && value.length > LONG_TEXT;
  return (
    <span className="flex min-w-0 flex-col items-start gap-0.5">
      <span
        className={`min-w-0 whitespace-pre-wrap break-words [&_img]:max-h-14 [&_img]:w-auto [&_img]:rounded ${long && !expanded ? "line-clamp-2" : ""}`}
      >
        {render(value)}
      </span>
      {long ? (
        <button
          type="button"
          onClick={() => setExpanded((current) => !current)}
          className="text-[11px] text-accent hover:underline"
        >
          {expanded ? "Show less" : "Show all"}
        </button>
      ) : null}
    </span>
  );
}

function ChoiceButton({
  name,
  checked,
  disabled,
  label,
  onChoose,
  children,
}: {
  name: string;
  checked: boolean;
  disabled: boolean;
  label: string;
  onChoose: () => void;
  children: ReactNode;
}) {
  return (
    <label
      className={`inline-flex max-w-full cursor-pointer items-center gap-2 rounded-md border py-1 pl-1.5 pr-2.5 text-xs transition-colors ${
        checked ? "border-accent bg-accent/10" : "border-border bg-surface hover:border-accent/60"
      } ${disabled ? "cursor-default opacity-60" : ""}`}
    >
      <input
        type="radio"
        name={name}
        checked={checked}
        disabled={disabled}
        onChange={onChoose}
        aria-label={label}
        className="shrink-0 accent-accent"
      />
      {children != null ? (
        <span className="line-clamp-1 max-w-[14rem] min-w-0 break-all text-secondary [&_img]:h-7 [&_img]:w-12 [&_img]:rounded-sm [&_img]:object-cover">
          {children}
        </span>
      ) : null}
      <span className="whitespace-nowrap">{label}</span>
    </label>
  );
}
