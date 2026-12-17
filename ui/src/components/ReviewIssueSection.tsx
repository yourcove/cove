import { useState, type ReactNode } from "react";

export function ReviewIssueSection({
  title,
  count,
  initiallyOpen,
  failed,
  children,
}: {
  title: string;
  count?: number;
  initiallyOpen?: boolean;
  failed: boolean;
  children: ReactNode;
}) {
  const [open, setOpen] = useState(initiallyOpen ?? false);
  return (
    <details
      open={open || failed}
      onToggle={(event) => setOpen(event.currentTarget.open)}
      className="rounded-xl border border-border"
    >
      <summary className="cursor-pointer rounded-xl bg-surface px-4 py-3 text-sm font-semibold text-foreground hover:bg-card-hover">
        {title}{" "}
        {failed ? (
          <span className="text-xs text-red-400">Unavailable</span>
        ) : count == null ? (
          <span className="text-xs font-normal text-secondary">Checking…</span>
        ) : (
          <span className="ml-2 rounded-full bg-accent/10 px-2 py-0.5 text-xs text-accent">
            {count.toLocaleString()}
          </span>
        )}
      </summary>
      {(open || failed) && <div className="space-y-4 p-4">{children}</div>}
    </details>
  );
}
