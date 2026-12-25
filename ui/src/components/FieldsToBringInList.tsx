import type { ReactNode } from "react";
import { FIELDS_TO_BRING_IN, type FieldsToBringIn, type FieldToBringIn } from "./fieldsToBringIn";

/** The ticks for the fields that a source may fill, as the Tagger settings and Research both show them. */
export function FieldsToBringInList({
  value,
  onChange,
  renderOption,
}: {
  value: FieldsToBringIn;
  onChange: (value: FieldsToBringIn) => void;
  /** A further choice for a ticked field, beside its tick. */
  renderOption?: (field: FieldToBringIn, label: string) => ReactNode;
}) {
  return (
    <div
      role="group"
      aria-label="Fields to bring in"
      className={`grid gap-x-4 gap-y-1 ${renderOption ? "sm:grid-cols-2" : "grid-cols-2"}`}
    >
      {FIELDS_TO_BRING_IN.map(({ key, label }) => (
        <div key={key} className={`flex items-center justify-between gap-2 text-xs ${renderOption ? "min-h-7" : ""}`}>
          <label className="flex items-center gap-2 text-foreground">
            <input
              type="checkbox"
              checked={value[key]}
              onChange={(event) => onChange({ ...value, [key]: event.target.checked })}
              className="rounded border-border"
            />
            {label}
          </label>
          {value[key] ? renderOption?.(key, label) : null}
        </div>
      ))}
    </div>
  );
}
