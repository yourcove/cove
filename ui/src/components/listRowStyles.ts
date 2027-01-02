export const listFrameClass = "w-full overflow-hidden rounded-xl border border-border bg-card";
export const listInsetClass = "px-2 sm:px-4";
export const listTitleClass = "truncate text-sm font-medium text-foreground";

export function listRowStateClass(selected = false) {
  return `cursor-pointer transition-colors ${selected ? "bg-accent/10" : "hover:bg-surface/40"}`;
}

export function listRowPadding(level: number) {
  return level >= 3 ? "py-2" : "py-1.5";
}
