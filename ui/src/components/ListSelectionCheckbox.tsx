import { Check, Minus } from "lucide-react";

export function ListSelectionCheckbox({
  label,
  checked,
  onToggle,
  disabled = false,
  header = false,
  indeterminate = false,
}: {
  label: string;
  checked: boolean;
  onToggle: (options: { range: boolean }) => void;
  disabled?: boolean;
  header?: boolean;
  indeterminate?: boolean;
}) {
  const Mark = indeterminate ? Minus : Check;
  return (
    <label
      className="group/checkbox relative z-10 mx-auto flex size-8 shrink-0 cursor-pointer items-center justify-center self-center has-disabled:cursor-not-allowed has-disabled:opacity-50 pointer-coarse:size-11"
      onClick={(event) => event.stopPropagation()}
      onPointerDown={(event) => event.stopPropagation()}
    >
      <input
        ref={(input) => {
          if (input) input.indeterminate = indeterminate;
        }}
        type="checkbox"
        data-result-select={header ? undefined : true}
        aria-label={label}
        disabled={disabled}
        checked={checked}
        onChange={({ nativeEvent }) => {
          if (!disabled) onToggle({ range: nativeEvent instanceof MouseEvent && nativeEvent.shiftKey });
        }}
        className="size-[18px] cursor-[inherit] appearance-none rounded border border-border bg-transparent transition-colors checked:border-accent checked:bg-accent indeterminate:border-accent indeterminate:bg-accent enabled:group-hover/checkbox:border-accent forced-colors:appearance-auto focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-accent"
      />
      {(checked || indeterminate) && (
        <Mark
          aria-hidden="true"
          className="pointer-events-none absolute size-3 text-white forced-colors:hidden"
          strokeWidth={3}
        />
      )}
    </label>
  );
}

export function VisibleSelectionCheckbox<Id extends string | number>({
  ids,
  selectedIds,
  onSelectIds,
  onToggle,
  disabled,
}: {
  ids: readonly Id[];
  selectedIds?: ReadonlySet<Id>;
  onSelectIds?: (ids: Id[]) => void;
  onToggle?: (id: Id) => void;
  disabled?: boolean;
}) {
  const count = ids.filter((id) => selectedIds?.has(id)).length;
  const all = count > 0 && count === ids.length;
  return (
    <ListSelectionCheckbox
      header
      label="Select all visible"
      disabled={disabled || !ids.length}
      checked={all}
      indeterminate={count > 0 && !all}
      onToggle={() => {
        if (onSelectIds) {
          const next = new Set(selectedIds);
          for (const id of ids) {
            if (all) next.delete(id);
            else next.add(id);
          }
          onSelectIds([...next]);
        } else {
          for (const id of ids) if (Boolean(selectedIds?.has(id)) === all) onToggle?.(id);
        }
      }}
    />
  );
}
