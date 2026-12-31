import { Star } from "lucide-react";
import { useEffect, useMemo, useRef, useState, type MouseEvent, type ReactNode } from "react";
import { Field } from "./EditModal";
import type { FieldProvenance, RatingStarPrecision, RatingSystemOptions } from "../api/types";
import { useOptionalAppConfig } from "../state/AppConfigContext";
import { authStore } from "../auth/authStore";
import { RATING_OPTIONS_CHANGE_EVENT, readStoredRatingOptionsOverride } from "../utils/ratingPreferences";

export const defaultRatingSystemOptions: RatingSystemOptions = {
  type: "stars",
  starPrecision: "full",
};

export function normalizeRatingSystemType(value: string | null | undefined): RatingSystemOptions["type"] {
  return value?.toLowerCase() === "decimal" ? "decimal" : "stars";
}

export function normalizeRatingStarPrecision(value: string | null | undefined): RatingStarPrecision {
  switch (value?.toLowerCase()) {
    case "half":
      return "half";
    case "quarter":
      return "quarter";
    case "tenth":
      return "tenth";
    case "full":
    default:
      return "full";
  }
}

export function normalizeRatingOptions(options?: Partial<RatingSystemOptions> | null): RatingSystemOptions {
  return {
    type: normalizeRatingSystemType(options?.type),
    starPrecision: normalizeRatingStarPrecision(options?.starPrecision),
  };
}

function roundToStep(value: number, step: number) {
  if (!step) return value;
  return Number((Math.round(value / step) * step).toFixed(2));
}

function clampDisplayRating(value: number, options?: RatingSystemOptions) {
  const maxValue = getRatingMax(options);
  const step = getRatingStep(options);
  return roundToStep(Math.min(maxValue, Math.max(0, value)), step);
}

function normalizeDisplayRatingInput(rawValue: string, value: number, options?: RatingSystemOptions) {
  const normalized = normalizeRatingOptions(options);
  if (
    normalized.type === "decimal" &&
    !rawValue.includes(".") &&
    !rawValue.includes(",") &&
    value > 10 &&
    value < 100
  ) {
    return value / 10;
  }

  return value;
}

function trimTrailingZeros(value: number) {
  return value
    .toFixed(2)
    .replace(/\.00$/, "")
    .replace(/(\.\d)0$/, "$1");
}

export function getRatingPrecision(precision: RatingStarPrecision) {
  switch (precision) {
    case "half":
      return 0.5;
    case "quarter":
      return 0.25;
    case "tenth":
      return 0.1;
    case "full":
    default:
      return 1;
  }
}

export function getRatingStep(options?: RatingSystemOptions) {
  const normalized = normalizeRatingOptions(options);
  return normalized.type === "decimal" ? 0.1 : getRatingPrecision(normalized.starPrecision);
}

export function getRatingMax(options?: RatingSystemOptions) {
  return normalizeRatingOptions(options).type === "decimal" ? 10 : 5;
}

export function convertToRatingFormat(rating: number | null | undefined, options?: RatingSystemOptions) {
  if (!rating) {
    return null;
  }

  const normalized = normalizeRatingOptions(options);
  const maxValue = getRatingMax(normalized);
  const step = getRatingStep(normalized);
  return roundToStep(rating / (100 / maxValue), step);
}

export function convertFromRatingFormat(rating: number, options?: RatingSystemOptions) {
  const normalized = normalizeRatingOptions(options);
  const maxValue = getRatingMax(normalized);
  return Math.round(rating * (100 / maxValue));
}

export function formatDisplayRating(rating: number | null | undefined, options?: RatingSystemOptions) {
  const converted = convertToRatingFormat(rating, options);
  if (converted === null) {
    return null;
  }

  const normalized = normalizeRatingOptions(options);
  return normalized.type === "decimal" ? converted.toFixed(1) : trimTrailingZeros(converted);
}

export function getRatingInputLabel(options?: RatingSystemOptions) {
  const normalized = normalizeRatingOptions(options);
  const maxValue = getRatingMax(normalized);
  const step = getRatingStep(normalized);

  if (normalized.type === "decimal") {
    return "Rating (0-10.0)";
  }

  return step === 1 ? `Rating (0-${maxValue} stars)` : `Rating (0-${maxValue} stars, step ${step})`;
}

export function useRatingOptions() {
  const config = useOptionalAppConfig()?.config;
  const [override, setOverride] = useState(readStoredRatingOptionsOverride);

  useEffect(() => {
    if (typeof window === "undefined") {
      return undefined;
    }

    const handleOverrideChange = () => setOverride(readStoredRatingOptionsOverride());

    window.addEventListener(RATING_OPTIONS_CHANGE_EVENT, handleOverrideChange);
    window.addEventListener("storage", handleOverrideChange);
    const unsubscribe = authStore.subscribe(handleOverrideChange);

    return () => {
      unsubscribe();
      window.removeEventListener(RATING_OPTIONS_CHANGE_EVENT, handleOverrideChange);
      window.removeEventListener("storage", handleOverrideChange);
    };
  }, []);

  return useMemo(
    () => normalizeRatingOptions(override ?? config?.ui.ratingSystemOptions ?? defaultRatingSystemOptions),
    [config?.ui.ratingSystemOptions, override],
  );
}

export function RatingStars({ value, sizeClass }: { value: number; sizeClass: string }) {
  return (
    <span className="flex items-center gap-0.5 text-accent" aria-hidden="true" data-rating-stars>
      {Array.from({ length: 5 }, (_, index) => {
        const fill = Math.max(0, Math.min(1, value - index));
        return (
          // Wrapper sized exactly to the star (sizeClass) with both the outline and the clipped fill
          // anchored at its top-left. Anchoring both to the same box keeps them aligned on iOS Safari,
          // where the previous inline-flex wrapper + block overlay placed the fill star a few px off.
          <span key={index} className={`relative inline-block shrink-0 ${sizeClass}`}>
            <Star className={`${sizeClass} text-muted`} />
            <span className="absolute inset-y-0 left-0 overflow-hidden" style={{ width: `${fill * 100}%` }}>
              <Star className={`${sizeClass} max-w-none fill-current text-accent`} />
            </span>
          </span>
        );
      })}
    </span>
  );
}

function RatingNumberInput({
  value,
  onChange,
  options,
  inputClassName,
  readOnly,
}: {
  value?: number;
  onChange: (value: number | undefined) => void;
  options: RatingSystemOptions;
  inputClassName?: string;
  readOnly?: boolean;
}) {
  const displayValue = convertToRatingFormat(value, options);

  return (
    <input
      type="number"
      value={displayValue ?? ""}
      readOnly={readOnly}
      min={0}
      max={getRatingMax(options)}
      step={getRatingStep(options)}
      onChange={(event) => {
        const nextValue = event.target.value;
        if (!nextValue) {
          onChange(undefined);
          return;
        }

        const parsed = Number(nextValue);
        if (!Number.isFinite(parsed)) {
          return;
        }

        onChange(
          convertFromRatingFormat(
            clampDisplayRating(normalizeDisplayRatingInput(nextValue, parsed, options), options),
            options,
          ),
        );
      }}
      onBlur={(event) => {
        // A read-only field, as while a save is in flight, must not send its value again on leaving it.
        if (readOnly || !event.target.value) {
          return;
        }

        const parsed = Number(event.target.value);
        if (!Number.isFinite(parsed)) {
          onChange(undefined);
          return;
        }

        onChange(
          convertFromRatingFormat(
            clampDisplayRating(normalizeDisplayRatingInput(event.target.value, parsed, options), options),
            options,
          ),
        );
      }}
      className={
        inputClassName ??
        "themed-number-input w-20 max-w-full rounded border border-border bg-card px-3 py-2 text-sm text-foreground focus:outline-none focus:border-accent"
      }
    />
  );
}

export function RatingBadge({ rating }: { rating?: number }) {
  const options = useRatingOptions();
  const displayValue = convertToRatingFormat(rating, options);
  const label = formatDisplayRating(rating, options);

  if (displayValue === null || label === null) {
    return null;
  }

  return (
    <span className="flex items-center gap-1 text-xs font-medium text-accent">
      {options.type === "stars" ? (
        <RatingStars value={displayValue} sizeClass="h-3 w-3" />
      ) : (
        <Star className="h-3 w-3 fill-current" />
      )}
      <span>{label}</span>
    </span>
  );
}

/** Rating badge for grid cards — compact pill in the top-left corner */
export function RatingBanner({ rating }: { rating?: number }) {
  const options = useRatingOptions();
  const displayValue = convertToRatingFormat(rating, options);
  if (displayValue === null) return null;
  const normalized = normalizeRatingOptions(options);
  const label = formatDisplayRating(rating, options);
  const showStars = normalized.type === "stars" && normalized.starPrecision === "full";

  const bannerColor = getRatingBannerColor(rating, options);

  return (
    // Below the card's corner buttons wherever cardControls keeps those visible, so they never cover it.
    <div className="rating-banner-container absolute top-1.5 left-1.5 z-[4] pointer-events-none max-md:top-10 pointer-coarse:top-10 [@media(hover:none)]:top-10">
      <div
        className="flex items-center gap-0.5 rounded-md px-1.5 py-0.5 text-white font-bold shadow-md backdrop-blur-sm"
        style={{ background: bannerColor, fontSize: "0.7rem", lineHeight: 1.2 }}
      >
        {showStars ? (
          <>
            <span className="text-xs">★</span>
            <span>{Math.round(displayValue)}</span>
          </>
        ) : (
          <>
            <Star className="w-2.5 h-2.5 fill-current" />
            <span>{label}</span>
          </>
        )}
      </div>
    </div>
  );
}

export function getRatingBannerColor(rating: number | undefined, options?: RatingSystemOptions): string {
  if (rating == null) return "#939393";
  // Normalize to 0-100 scale
  const normalized = normalizeRatingOptions(options);
  let pct: number;
  if (normalized.type === "stars") {
    const display = convertToRatingFormat(rating, options) ?? 0;
    pct = (display / 5) * 100;
  } else {
    pct = rating;
  }
  // Color gradient matching standard: gray → gold → orange → red
  const colors: [number, string][] = [
    [0, "#939393"],
    [10, "#9b8c7d"],
    [20, "#9e8974"],
    [30, "#a7805b"],
    [40, "#af7944"],
    [50, "#b47435"],
    [60, "#c39f2b"],
    [70, "#d2ca20"],
    [80, "#e7a811"],
    [85, "#ff8000"],
    [90, "#ff6a07"],
    [95, "#ff4812"],
    [100, "#ff0000"],
  ];
  for (let i = colors.length - 1; i >= 0; i--) {
    if (pct >= colors[i][0]) return colors[i][1];
  }
  return "#939393";
}

export function RatingField({
  value,
  onChange,
  fieldProvenance,
  fieldKey = "rating",
}: {
  value?: number;
  onChange: (value: number | undefined) => void;
  fieldProvenance?: FieldProvenance[];
  fieldKey?: string | string[];
}) {
  const options = useRatingOptions();
  const displayValue = convertToRatingFormat(value, options);

  return (
    <Field label={getRatingInputLabel(options)} fieldProvenance={fieldProvenance} fieldKey={fieldKey}>
      <div className="space-y-2">
        <RatingNumberInput value={value} onChange={onChange} options={options} />
        {options.type === "stars" && displayValue !== null && (
          <div className="flex items-center gap-2 text-sm text-secondary">
            <RatingStars value={displayValue} sizeClass="h-4 w-4" />
            <span>{formatDisplayRating(value, options)}</span>
          </div>
        )}
      </div>
    </Field>
  );
}

export function InteractiveRatingField({
  value,
  onChange,
  label,
  fieldProvenance,
  fieldKey = "rating",
}: {
  value?: number;
  onChange: (value: number | undefined) => void;
  label?: string;
  fieldProvenance?: FieldProvenance[];
  fieldKey?: string | string[];
}) {
  const options = useRatingOptions();

  return (
    <Field label={label ?? getRatingInputLabel(options)} fieldProvenance={fieldProvenance} fieldKey={fieldKey}>
      <InteractiveRating value={value} onChange={onChange} ariaLabel={label} />
    </Field>
  );
}

// The range provides one keyboard stop and exposes the configured precision to
// assistive technology. The five pointer targets retain their own hit testing.
export function StarRatingControl({
  value,
  step,
  label = "Rating",
  disabled = false,
  onChange,
  clearPreview,
  children,
}: {
  value: number;
  step: number;
  label?: string;
  disabled?: boolean;
  onChange: (value: number) => void;
  clearPreview: () => void;
  children: ReactNode;
}) {
  const slider = useRef<HTMLInputElement>(null);
  function setValue(next: number) {
    const clamped = roundToStep(Math.min(5, Math.max(0, next)), step);
    if (!disabled && clamped !== value) onChange(clamped);
  }
  return (
    <div
      className="flex items-center gap-0.5 rounded has-[:focus-visible]:ring-2 has-[:focus-visible]:ring-accent"
      onMouseLeave={clearPreview}
      onClickCapture={() => {
        if (!disabled) slider.current?.focus({ preventScroll: true });
      }}
    >
      <input
        ref={slider}
        type="range"
        min={0}
        max={5}
        step={step}
        value={value}
        aria-label={label}
        aria-valuetext={value ? trimTrailingZeros(value) + " of 5 stars" : "Unrated"}
        aria-disabled={disabled || undefined}
        tabIndex={disabled ? -1 : 0}
        className="sr-only"
        onFocus={clearPreview}
        onChange={(event) => setValue(event.currentTarget.valueAsNumber)}
        onKeyDown={(event) => {
          if (
            event.defaultPrevented ||
            event.nativeEvent.isComposing ||
            event.altKey ||
            event.metaKey ||
            event.ctrlKey ||
            event.shiftKey
          )
            return;
          let next: number;
          switch (event.key) {
            case "ArrowUp":
            case "ArrowRight":
              next = value + step;
              break;
            case "ArrowDown":
            case "ArrowLeft":
              next = value - step;
              break;
            case "Home":
            case "Delete":
            case "Backspace":
              next = 0;
              break;
            case "End":
              next = 5;
              break;
            default:
              if (!/^[0-5]$/.test(event.key)) return;
              next = Number(event.key);
          }
          event.preventDefault();
          event.stopPropagation();
          clearPreview();
          setValue(next);
        }}
      />
      {children}
    </div>
  );
}

export function InteractiveRating({
  value,
  onChange,
  readOnly = false,
  disabled = false,
  compact = false,
  pending = false,
  ariaLabel,
}: {
  ariaLabel?: string;
  /** Keep keyboard adjustments available while pointer saves are in flight. */
  pending?: boolean;
  value?: number;
  onChange?: (value: number | undefined) => void;
  readOnly?: boolean;
  /** Keeps the interactive stars in place but ignores input, for a moment such as a save in flight. */
  disabled?: boolean;
  /** Smaller stars and tap targets on phones, for overlays where width is scarce. */
  compact?: boolean;
}) {
  const options = useRatingOptions();
  const starSize = compact ? "h-4 w-4 sm:h-5 sm:w-5" : "h-5 w-5";
  const displayValue = convertToRatingFormat(value, options) ?? 0;
  const label = formatDisplayRating(value, options);
  const [hoverValue, setHoverValue] = useState<number | null>(null);

  if (options.type === "stars") {
    const step = getRatingStep(options);

    if (readOnly) {
      return (
        <div className="flex items-center gap-2">
          <RatingStars value={displayValue} sizeClass={starSize} />
          {label ? (
            <span className="text-sm text-secondary">{label}</span>
          ) : (
            <span className="text-sm text-secondary">Unrated</span>
          )}
        </div>
      );
    }
    const activeValue = hoverValue ?? displayValue;

    const getValueFromPointer = (event: MouseEvent<HTMLButtonElement>, star: number) => {
      // Measure against the visible star box (the inner element), not the larger mobile tap target —
      // otherwise a tap maps to a different value than what's shown, so "tap the same rating to clear
      // it" never matches the stored value on touch devices (where the button is wider than the star).
      const starBox =
        (event.currentTarget.querySelector("[data-rating-star]") as HTMLElement | null) ?? event.currentTarget;
      const rect = starBox.getBoundingClientRect();
      const ratio = rect.width > 0 ? (event.clientX - rect.left) / rect.width : 1;
      const clampedRatio = Math.min(1, Math.max(0, ratio));
      const segments = Math.max(1, Math.ceil(clampedRatio / step));
      const fractionalValue = Math.min(1, Math.max(step, Number((segments * step).toFixed(2))));
      return clampDisplayRating(star - 1 + fractionalValue, options);
    };

    return (
      <div className="flex items-center gap-2">
        <StarRatingControl
          label={ariaLabel}
          disabled={disabled}
          step={step}
          value={displayValue}
          clearPreview={() => setHoverValue(null)}
          onChange={(next) => onChange?.(next === 0 ? undefined : convertFromRatingFormat(next, options))}
        >
          {[1, 2, 3, 4, 5].map((star) => (
            <button
              key={star}
              type="button"
              disabled={disabled || pending}
              tabIndex={-1}
              aria-label={"Set rating to " + star}
              onMouseMove={(event) => setHoverValue(getValueFromPointer(event, star))}
              onClick={(event) => {
                const nextDisplayValue = event.detail === 0 ? star : getValueFromPointer(event, star);
                onChange?.(
                  nextDisplayValue === displayValue ? undefined : convertFromRatingFormat(nextDisplayValue, options),
                );
                // Touch devices never fire mouseleave, so a lingering hoverValue would keep the stars
                // showing the old (filled) rating after an unset until a refresh. Clear it so the display
                // falls back to the freshly-updated value. (On desktop, mousemove re-sets it immediately.)
                setHoverValue(null);
              }}
              className={`inline-flex ${compact ? "h-7 w-7" : "h-9 w-9"} items-center justify-center text-accent transition-transform hover:scale-110 disabled:cursor-default disabled:hover:scale-100 sm:h-auto sm:w-auto`}
              title="Set rating"
            >
              {/* Inner box sized exactly to the star so the fill overlay aligns to the star, not the
                  larger mobile tap target (h-9 w-9, or h-7 w-7 when compact) — otherwise the fill is offset on touch devices.
                  data-rating-star marks it as the geometry reference for pointer-to-value mapping. */}
              <span data-rating-star className={`relative inline-block shrink-0 ${starSize}`}>
                <Star className={`${starSize} text-muted`} />
                <span
                  className="absolute inset-y-0 left-0 overflow-hidden"
                  style={{ width: `${Math.max(0, Math.min(1, activeValue - (star - 1))) * 100}%` }}
                >
                  <Star className={`${starSize} max-w-none fill-current text-accent`} />
                </span>
              </span>
            </button>
          ))}
        </StarRatingControl>
      </div>
    );
  }

  if (readOnly) {
    return <span className="text-sm text-secondary">{label ?? "Unrated"}</span>;
  }

  return (
    <div className="w-20 max-w-full">
      <RatingNumberInput
        value={value}
        onChange={onChange ?? (() => {})}
        options={options}
        // Read-only rather than disabled, so a field being typed in keeps its focus.
        readOnly={disabled || pending}
        inputClassName="themed-number-input min-h-10 w-full rounded border border-border bg-card px-3 py-2 text-sm text-foreground focus:border-accent focus:outline-none sm:min-h-0"
      />
    </div>
  );
}
