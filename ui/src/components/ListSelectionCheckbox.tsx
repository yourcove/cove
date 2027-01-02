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
  return (
    <label
      className="relative z-10 mx-auto flex size-8 shrink-0 cursor-pointer items-center justify-center self-center pointer-coarse:size-11"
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
        onChange={({ nativeEvent }) => onToggle({ range: nativeEvent instanceof MouseEvent && nativeEvent.shiftKey })}
        className="size-[18px] cursor-pointer disabled:cursor-not-allowed disabled:opacity-50 accent-accent focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-accent"
      />
    </label>
  );
}
