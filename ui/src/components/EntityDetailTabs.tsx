import { SubviewMenu } from "./SubviewMenu";
import { type ReactNode, useLayoutEffect, useRef } from "react";
import { getBuiltInNavigationIcon } from "./navigationItems";

export interface EntityDetailTab {
  key: string;
  label: string;
  icon?: ReactNode;
  count?: number;
  disabled?: boolean;
}

interface EntityDetailTabsProps {
  tabs: EntityDetailTab[];
  activeTab: string;
  onTabChange: (key: string) => void;
  className?: string;
}

export function EntityDetailTabs({ tabs, activeTab, onTabChange, className = "" }: EntityDetailTabsProps) {
  const scrollerRef = useRef<HTMLDivElement>(null);
  const activeTabIndex = tabs.findIndex((tab) => tab.key === activeTab);
  // Counts may arrive after the initial render. Ignore unrelated rerenders and tabs to the right.
  const tabLayout = JSON.stringify(
    tabs.slice(0, activeTabIndex + 1).map(({ key, label, count }) => [key, label, count]),
  );

  useLayoutEffect(() => {
    const scroller = scrollerRef.current;
    const activeButton = scroller?.querySelector('[role="tab"][aria-selected="true"]');
    if (!scroller || !activeButton) {
      return;
    }

    const { left, right, width } = activeButton.getBoundingClientRect();
    const visibleLeft = scroller.getBoundingClientRect().left + scroller.clientLeft;
    const visibleRight = visibleLeft + scroller.clientWidth;
    if (left < visibleLeft || width > scroller.clientWidth) {
      scroller.scrollLeft += left - visibleLeft;
    } else if (right > visibleRight) {
      scroller.scrollLeft += right - visibleRight;
    }
  }, [activeTab, tabLayout]);

  if (tabs.length === 0) {
    return null;
  }

  return (
    <div data-entity-detail-tabs className={["w-full border-b border-border", className].filter(Boolean).join(" ")}>
      <SubviewMenu
        includeToolbar
        items={tabs.map((tab, index) => ({
          label: tab.label,
          active: tab.key === activeTab,
          disabled: tab.disabled,
          select: () => {
            scrollerRef.current?.querySelectorAll<HTMLButtonElement>('[role="tab"]')[index]?.focus();
            onTabChange(tab.key);
          },
        }))}
      />
      <div
        ref={scrollerRef}
        className="overflow-x-auto px-1 [mask-image:linear-gradient(to_right,transparent,black_12px,black_calc(100%-12px),transparent)] sm:px-0 sm:[mask-image:none]"
      >
        <div className="flex w-max min-w-full gap-1 sm:min-w-max" role="tablist" aria-label="Detail tabs">
          {tabs.map((tab) => {
            const isActive = activeTab === tab.key;
            const NavigationIcon = tab.icon ? undefined : getBuiltInNavigationIcon(tab.key);
            const icon = tab.icon ?? (NavigationIcon ? <NavigationIcon className="h-4 w-4" /> : null);
            return (
              <button
                key={tab.key}
                type="button"
                role="tab"
                aria-selected={isActive}
                aria-label={tab.label}
                disabled={tab.disabled}
                onClick={() => onTabChange(tab.key)}
                className={[
                  "inline-flex min-h-11 shrink-0 items-center justify-center gap-2 border-b-2 px-3 py-3 text-sm font-medium transition-colors sm:min-h-10 sm:px-4",
                  isActive
                    ? "border-accent text-foreground"
                    : "border-transparent text-secondary hover:border-muted hover:text-foreground",
                  tab.disabled ? "cursor-not-allowed opacity-50" : "cursor-pointer",
                ].join(" ")}
              >
                {icon ? <span className="shrink-0 text-current">{icon}</span> : null}
                <span className="max-w-[8.5rem] truncate sm:max-w-none">{tab.label}</span>
                {typeof tab.count === "number" ? (
                  <span className="rounded-full bg-card px-2 py-0.5 text-xs text-muted">{tab.count}</span>
                ) : null}
              </button>
            );
          })}
        </div>
      </div>
    </div>
  );
}
