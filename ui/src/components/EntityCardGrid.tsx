import { resultListProps } from "../keyboard/resultNavigation";
import type { CSSProperties, ReactNode } from "react";

interface EntityCardGridProps {
  children: ReactNode;
  minCardWidth?: string;
  gapClassName?: string;
  className?: string;
}

export function EntityCardGrid({
  children,
  minCardWidth = "var(--card-min-width, 200px)",
  gapClassName = "gap-3",
  className = "",
}: EntityCardGridProps) {
  return (
    <div
      {...resultListProps}
      className={["entity-card-grid", "grid", gapClassName, className].filter(Boolean).join(" ")}
      // min(…, 100%) lets a card narrower than its minimum fill a container that is narrower still (a
      // phone at a large card size); a bare minimum would push the column past the screen edge.
      style={{ gridTemplateColumns: `repeat(auto-fill, minmax(min(${minCardWidth}, 100%), 1fr))` } as CSSProperties}
    >
      {children}
    </div>
  );
}
