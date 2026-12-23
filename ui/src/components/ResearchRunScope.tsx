import { useQuery } from "@tanstack/react-query";
import { Loader2 } from "lucide-react";
import { videos } from "../api/client";
import type { VideoFilteredQueryRequest } from "../api/types";

export type ResearchScope = "withoutResult" | "matching" | "selected";

/**
 * Which videos a run started from the Research view would take. The ids are always counted and named
 * before the run: a request without ids means the whole library, so there is nothing to send until
 * `videoIds` has at least one.
 */
export function useResearchRunScope({
  list,
  selectedIds,
  scope,
  includeLinked,
  endpoints,
  enabled,
}: {
  /** The list the run is started from; absent when only given ids can be researched. */
  list?: VideoFilteredQueryRequest;
  selectedIds?: number[];
  scope: ResearchScope;
  includeLinked: boolean;
  /** The metadata servers switched on for the run: a video linked to any of them is skipped. */
  endpoints: string[];
  enabled: boolean;
}) {
  const counted = enabled && list != null && scope !== "selected";
  const query = useQuery({
    // Under "videos", so an apply or a finished run counts again.
    queryKey: ["videos", "research-scope", list, scope, endpoints],
    queryFn: () => videos.researchScope({ ...list, endpoints, withoutResult: scope === "withoutResult" }),
    enabled: counted,
  });
  if (!counted) return { videoIds: selectedIds ?? [], linkedCount: 0, loading: false, failed: false };
  const unlinked = query.data?.videoIds ?? [];
  const linked = query.data?.linkedVideoIds ?? [];
  return {
    videoIds: includeLinked ? [...unlinked, ...linked] : unlinked,
    linkedCount: linked.length,
    loading: query.isPending,
    failed: query.isError,
  };
}

const count = (value: number) => `${value.toLocaleString()} video${value === 1 ? "" : "s"}`;

export function ResearchScopeChoice({
  scope,
  onScopeChange,
  selectedCount,
  includeLinked,
  onIncludeLinkedChange,
  run,
  noSource,
}: {
  scope: ResearchScope;
  onScopeChange: (scope: ResearchScope) => void;
  selectedCount: number;
  includeLinked: boolean;
  onIncludeLinkedChange: (include: boolean) => void;
  run: ReturnType<typeof useResearchRunScope>;
  /** No source is switched on, so which videos are already linked to one cannot be said yet. */
  noSource: boolean;
}) {
  const options: { value: ResearchScope; label: string }[] = [
    { value: "withoutResult", label: "Only videos with no stored result" },
    { value: "matching", label: "All videos matching the filters" },
    ...(selectedCount > 0
      ? [{ value: "selected" as const, label: `Selected videos (${selectedCount.toLocaleString()})` }]
      : []),
  ];
  return (
    <fieldset className="space-y-2">
      <legend className="mb-2 text-sm font-medium text-foreground">Videos to research</legend>
      {options.map((option) => (
        <label key={option.value} className="flex items-center gap-2 text-sm text-secondary">
          <input
            type="radio"
            name="research-scope"
            checked={scope === option.value}
            onChange={() => onScopeChange(option.value)}
            className="h-4 w-4 border-border bg-card text-accent focus:ring-0"
          />
          {option.label}
        </label>
      ))}
      <div className="rounded-lg border border-border bg-card px-3 py-2 text-sm">
        <p role="status" className="text-foreground">
          {noSource ? (
            <span className="text-secondary">Select a source below to see how many videos the run includes.</span>
          ) : run.loading ? (
            <span className="inline-flex items-center gap-2 text-secondary">
              <Loader2 className="h-3.5 w-3.5 animate-spin" /> Counting videos…
            </span>
          ) : run.failed ? (
            <span className="text-red-400">The videos could not be counted, so a run cannot start.</span>
          ) : (
            <>
              This run includes <strong>{count(run.videoIds.length)}</strong>
              {scope !== "selected" && run.linkedCount > 0 && !includeLinked
                ? ` and skips ${count(run.linkedCount)} already linked to a selected server.`
                : "."}
            </>
          )}
        </p>
        {scope !== "selected" && (
          <>
            <label className="mt-2 flex items-center gap-2 text-secondary">
              <input
                type="checkbox"
                checked={includeLinked}
                onChange={(event) => onIncludeLinkedChange(event.target.checked)}
                className="h-4 w-4 rounded border-border bg-card text-accent focus:ring-0"
              />
              Include videos already linked to a selected server
            </label>
            {!includeLinked && (
              <p className="mt-1 text-xs text-muted">
                Skipped videos do not get their links checked, or missing links to other servers added.
              </p>
            )}
          </>
        )}
      </div>
    </fieldset>
  );
}
