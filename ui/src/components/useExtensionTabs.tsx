import { useMemo, useState, useEffect, type ReactNode } from "react";
import { useExtensions } from "../extensions/ExtensionLoader";
import { extensionTabIcon } from "../extensions/extensionIcon";
import { ExtensionErrorBoundary } from "./ExtensionErrorBoundary";
import { serverAwareFetch } from "../state/serverAvailability";

interface Tab {
  key: string;
  label: string;
  icon?: ReactNode;
  count?: number;
  order?: number;
  manualContexts?: string[];
}

/**
 * Hook to merge built-in tabs with extension-contributed tabs for a detail page.
 * Returns the merged tab list and a renderer for extension tab content.
 *
 * Pass `entityId` to enable dynamic count fetching for extension tabs that declare a `countEndpoint`.
 */
export function useExtensionTabs(pageType: string, builtInTabs: Tab[], entityId?: number) {
  const { getTabsForPage, getExtensionRevision, resolveComponent } = useExtensions();

  const extTabs = useMemo(() => getTabsForPage(pageType), [getTabsForPage, pageType]);

  // Fetch counts for extension tabs with countEndpoint
  const [extCounts, setExtCounts] = useState<Record<string, number>>({});
  // With no record or no counted tabs, drop counts left over from a previous record or tab set.
  if ((entityId == null || !extTabs.some((t) => t.countEndpoint)) && Object.keys(extCounts).length !== 0) {
    setExtCounts({});
  }
  useEffect(() => {
    if (entityId == null) return;

    const toFetch = extTabs.filter((t) => t.countEndpoint);
    if (toFetch.length === 0) return;

    let cancelled = false;
    Promise.all(
      toFetch.map(async (t) => {
        try {
          const url = t.countEndpoint!.replace("{entityId}", String(entityId));
          const res = await serverAwareFetch(url);
          if (res.ok) {
            const data = await res.json();
            // A null count means the extension has no measurement for this record.
            return typeof data.count === "number" ? { key: t.key, count: data.count } : null;
          }
          console.warn(`[Extensions] Count endpoint failed for tab ${t.key}: ${res.status} ${res.statusText}`);
        } catch (error) {
          console.warn(`[Extensions] Count endpoint failed for tab ${t.key}`, error);
        }
        return null;
      }),
    ).then((results) => {
      if (cancelled) return;
      const counts: Record<string, number> = {};
      for (const r of results) {
        if (r) counts[r.key] = r.count;
      }
      setExtCounts((current) => {
        const currentKeys = Object.keys(current);
        const nextKeys = Object.keys(counts);
        if (currentKeys.length === nextKeys.length && nextKeys.every((key) => current[key] === counts[key])) {
          return current;
        }
        return counts;
      });
    });
    return () => {
      cancelled = true;
    };
  }, [entityId, extTabs]);

  const allTabs = useMemo((): Tab[] => {
    // Assign implicit orders to built-in tabs based on array position
    const withOrder = builtInTabs.map((t, i) => ({
      ...t,
      order: t.order ?? i * 10,
    }));
    const ext = extTabs.map((t) => ({
      key: `ext:${t.key}`,
      label: t.label,
      icon: extensionTabIcon(t.icon),
      count: extCounts[t.key],
      order: t.order,
      manualContexts: t.manualContexts,
    }));
    return [...withOrder, ...ext].sort((a, b) => (a.order ?? 100) - (b.order ?? 100));
  }, [builtInTabs, extTabs, extCounts]);

  // Extension tab counts for rendering CountCards in stats areas
  const extensionCounts = useMemo(
    () =>
      extTabs
        .filter((t) => t.countEndpoint && extCounts[t.key] != null)
        .map((t) => ({ key: t.key, label: t.label, count: extCounts[t.key], icon: extensionTabIcon(t.icon) })),
    [extTabs, extCounts],
  );

  const renderExtensionTab = (activeTab: string, entityId: number, onNavigate?: (r: any) => void) => {
    if (!activeTab.startsWith("ext:")) return null;
    const extTabKey = activeTab.replace("ext:", "");
    const extTab = extTabs.find((t) => t.key === extTabKey);
    if (!extTab) return null;
    const Component = resolveComponent(extTab.extensionId, extTab.componentName);
    if (!Component) {
      return <div className="p-4 text-muted">Extension component not found: {extTab.componentName}</div>;
    }
    return (
      <ExtensionErrorBoundary extensionId={extTab.extensionId} resetKey={getExtensionRevision(extTab.extensionId)}>
        <Component entityId={entityId} onNavigate={onNavigate} />
      </ExtensionErrorBoundary>
    );
  };

  return { allTabs, renderExtensionTab, extensionCounts };
}
