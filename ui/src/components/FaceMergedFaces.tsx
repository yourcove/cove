import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { faces } from "../api/client";
import type { FaceMergedFace } from "../api/types";
import type { Route } from "../router/location";
import { formatDateTime } from "../utils/dateFormat";
import { getLoadError } from "../utils/queryLoadState";
import { createRouteLinkProps } from "./cardNavigation";
import { ConfirmDialog } from "./ConfirmDialog";
import { ListLoadError } from "./ListLoadError";
import { markPerformerListsStale } from "./performerListInvalidation";

interface Props {
  faceId: number;
  canWrite: boolean;
  onNavigate: (route: any) => void;
  /** Told whether an undo is being confirmed or is running, so the page does not leave meanwhile. */
  onBusyChange?: (busy: boolean) => void;
}

/** The server's own explanation from a failed request, without the transport wrapping. */
function apiErrorMessage(error: unknown) {
  const message = error instanceof Error ? error.message : String(error);
  const match = /^API Error \d+: ?([\s\S]*)$/.exec(message);
  if (!match) return message || "The request failed.";
  try {
    const parsed = JSON.parse(match[1]);
    return parsed?.error || parsed?.detail || parsed?.title || match[1];
  } catch {
    return match[1] || message;
  }
}

const nameOf = (face: Pick<FaceMergedFace, "id" | "label">) => face.label?.trim() || `Face #${face.id}`;

/**
 * The faces that were merged into this face, each with a way to undo its merge. A merge can be made in the
 * background by a face extension, so this is where a wrong one is found and taken back.
 */
export function FaceMergedFaces({ faceId, canWrite, onNavigate, onBusyChange }: Props) {
  const queryClient = useQueryClient();
  const [confirming, setConfirming] = useState<FaceMergedFace | null>(null);
  const [restored, setRestored] = useState<FaceMergedFace | null>(null);
  const {
    data: merged,
    error,
    refetch,
  } = useQuery({
    queryKey: ["face", faceId, "merged-faces"],
    queryFn: () => faces.mergedFaces(faceId),
  });

  const undoMutation = useMutation({
    meta: { suppressGlobalError: true },
    mutationFn: (face: FaceMergedFace) => faces.undoMerge(face.id),
    onMutate: () => setRestored(null),
    onSuccess: (updated, face) => {
      // A cached redirect would send the restored face straight back to the survivor.
      queryClient.setQueryData(["face", face.id], updated);
      setRestored(face);
    },
    onError: (_error, face) => {
      // Separation can persist even when refreshing derived evidence fails. Drop any cached redirect.
      queryClient.removeQueries({ queryKey: ["face", face.id], exact: true, type: "inactive" });
    },
    onSettled: (_data, _error, face) => {
      void queryClient.invalidateQueries({ queryKey: ["face", faceId] });
      void queryClient.invalidateQueries({ queryKey: ["face", face.id] });
      void queryClient.invalidateQueries({ queryKey: ["faces"] });
      void queryClient.invalidateQueries({ queryKey: ["performer"] });
      markPerformerListsStale(queryClient);
      onBusyChange?.(false);
    },
  });

  // A missing undo record or unavailable provider can leave many merges without an undo action.
  const undoable = (merged ?? [])
    .filter((face) => face.canUndo)
    .sort((left, right) => (right.mergedAt ?? "").localeCompare(left.mergedAt ?? ""));
  const unavailableCount = (merged?.length ?? 0) - undoable.length;
  const loadError = getLoadError(merged, error);

  const restoredRoute = restored ? ({ page: "face", id: restored.id } as Route) : null;
  return (
    <section className="rounded-2xl border border-border bg-card/70 p-5" aria-label="Merged faces">
      <h2 className="text-sm font-semibold uppercase tracking-wide text-muted">Merged Faces</h2>
      {merged?.length ? (
        <p className="mt-1 text-sm text-secondary">
          Undoing a merge makes the merged face a face of its own again, with the appearances it brought.
        </p>
      ) : loadError ? (
        <ListLoadError error={loadError} onRetry={() => void refetch()} title="Could not load merged faces" />
      ) : (
        <p className="mt-1 text-sm text-secondary">
          {merged ? "No other faces are merged into this face." : "Loading merged faces..."}
        </p>
      )}

      {restored && restoredRoute ? (
        <p className="mt-3 text-sm text-secondary" role="status">
          <a
            {...createRouteLinkProps<HTMLAnchorElement>(restoredRoute, () => onNavigate(restoredRoute))}
            className="text-accent hover:underline"
          >
            {nameOf(restored)}
          </a>{" "}
          is a face of its own again. It kept the link it had when it was merged.
        </p>
      ) : null}
      {undoMutation.isError ? (
        <p className="mt-3 text-sm text-red-200" role="alert">
          {apiErrorMessage(undoMutation.error)}
        </p>
      ) : null}

      {undoable.length ? (
        <ul className="mt-4 divide-y divide-border">
          {undoable.map((face) => (
            <li key={face.id} className="flex flex-wrap items-center justify-between gap-3 py-2 text-sm">
              <div className="min-w-0">
                <span className="text-foreground">{nameOf(face)}</span>
                <span className="ml-2 text-secondary">
                  {[face.cause, face.mergedAt ? formatDateTime(face.mergedAt) : null].filter(Boolean).join(" · ")}
                </span>
              </div>
              {canWrite ? (
                <button
                  type="button"
                  aria-label={`Undo the merge of ${nameOf(face)}`}
                  onClick={() => {
                    setConfirming(face);
                    onBusyChange?.(true);
                  }}
                  disabled={undoMutation.isPending}
                  className="rounded-lg border border-border px-3 py-1.5 text-sm text-foreground transition-colors hover:border-accent disabled:cursor-not-allowed disabled:opacity-50"
                >
                  {undoMutation.isPending && undoMutation.variables?.id === face.id ? "Undoing..." : "Undo merge"}
                </button>
              ) : null}
            </li>
          ))}
        </ul>
      ) : null}
      {unavailableCount > 0 ? (
        <p className="mt-3 text-sm text-muted">
          Undo is currently unavailable for {unavailableCount === 1 ? "1 merge" : `${unavailableCount} merges`}.
        </p>
      ) : null}

      <ConfirmDialog
        open={confirming != null}
        title={confirming ? `Undo the merge of ${nameOf(confirming)}?` : ""}
        message="The face becomes a face of its own again and takes back the appearances it brought. It keeps the link it had when it was merged; change that on its own page if the link was the mistake."
        confirmLabel="Undo merge"
        destructive={false}
        onCancel={() => {
          setConfirming(null);
          onBusyChange?.(false);
        }}
        onConfirm={() => {
          const face = confirming;
          setConfirming(null);
          if (face) undoMutation.mutate(face);
        }}
      />
    </section>
  );
}
