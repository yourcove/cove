import type { TimestampCriterion } from "../api/types";

export function localDay(date = new Date()) {
  return [
    String(date.getFullYear()).padStart(4, "0"),
    String(date.getMonth() + 1).padStart(2, "0"),
    String(date.getDate()).padStart(2, "0"),
  ].join("-");
}

function boundary(day: string, end: boolean) {
  const date = new Date(day + "T00:00:00");
  if (!end) return date.toISOString();
  // The server compares inclusively at PostgreSQL microsecond precision.
  date.setHours(24, 0, 0, -1);
  return date.toISOString().replace(".999Z", ".999999Z");
}

export function isDay(value?: string): value is string {
  return !!value && /^\d{4}-\d\d-\d\d$/.test(value) && localDay(new Date(value + "T00:00:00")) === value;
}

export function expandTimestampDays(input: TimestampCriterion): TimestampCriterion {
  const { modifier, value, value2 } = input;
  if (modifier === "IS_NULL" || modifier === "NOT_NULL") return input;
  if (modifier === "BETWEEN" || modifier === "NOT_BETWEEN") {
    const reversed = isDay(value) && isDay(value2) && value > value2;
    const first = reversed ? value2 : value;
    const last = reversed ? value : value2;
    return {
      ...input,
      value: isDay(first) ? boundary(first, false) : first,
      value2: isDay(last) ? boundary(last, true) : last,
    };
  }
  if (!isDay(value)) return input;
  if (modifier === "EQUALS" || modifier === "NOT_EQUALS")
    return {
      ...input,
      modifier: modifier === "EQUALS" ? "BETWEEN" : "NOT_BETWEEN",
      value: boundary(value, false),
      value2: boundary(value, true),
    };
  return { ...input, value: boundary(value, modifier === "GREATER_THAN") };
}

function displayBound(value: string, end: boolean) {
  if (!value.endsWith("Z")) return value;
  const day = localDay(new Date(value));
  return isDay(day) && boundary(day, end) === value ? day : value;
}

export function displayTimestampDays(input: TimestampCriterion, collapse = true): TimestampCriterion {
  const { modifier, value, value2 } = input;
  if (typeof value !== "string") return input;
  if ((modifier === "BETWEEN" || modifier === "NOT_BETWEEN") && typeof value2 === "string") {
    const first = displayBound(value, false);
    const last = displayBound(value2, true);
    // Keep negative ranges explicit because NOT_EQUALS can also match missing timestamps.
    if (collapse && modifier === "BETWEEN" && first !== value && first === last && isDay(first))
      return { ...input, value2: undefined, modifier: "EQUALS", value: first };
    return { ...input, value: first, value2: last };
  }
  if (modifier === "GREATER_THAN" || modifier === "LESS_THAN")
    return { ...input, value: displayBound(value, modifier === "GREATER_THAN") };
  return input;
}

function localOffset(date: Date) {
  const minutes = -date.getTimezoneOffset();
  return (
    (minutes < 0 ? "-" : "+") +
    String(Math.floor(Math.abs(minutes) / 60)).padStart(2, "0") +
    ":" +
    String(Math.abs(minutes) % 60).padStart(2, "0")
  );
}

// Native datetime-local values carry no zone. Include the offset for the selected day.
export function timestampInputValue(input: HTMLInputElement) {
  const { type, value } = input;
  return type === "datetime-local" && value ? value + localOffset(new Date(value)) : value;
}

export function localTimestamp(value: string) {
  if (!/T.*(?:Z|[+-]\d\d:\d\d)$/.test(value)) return value;
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return value;
  const time = date.toTimeString().slice(0, /T\d\d:\d\d:/.test(value) ? 8 : 5);
  const fraction = value.match(/\.\d+/)?.[0] ?? "";
  return localDay(date) + "T" + time + fraction + localOffset(date);
}

export function timestampChip(input: TimestampCriterion, collapse = true) {
  const display = displayTimestampDays(input, collapse);
  const format = (value: string) => localTimestamp(value).replace("T", " ");
  return {
    ...display,
    value: display.value && format(display.value),
    value2: display.value2 && format(display.value2),
  };
}
