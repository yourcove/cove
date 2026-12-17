import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { faces } from "../api/client";
import type { AssignmentEvidence } from "../api/types";
import { useFaceCapabilities } from "../hooks/useFaceCapabilities";
import { buildRouteUrl } from "../router/location";
import { ConfirmDialog } from "./ConfirmDialog";
import { LoadedImage } from "./LoadedImage";
import { formatDuration } from "./shared";

const button = "rounded-lg border border-border px-3 py-1.5 text-sm hover:bg-card-hover disabled:opacity-50";
const pageSize = 8;
type Decision = { row: AssignmentEvidence; action: "keep" | "move" | "unlink" };

export function useAssignmentCount(enabled: boolean) {
  const { canGroupSuggestions } = useFaceCapabilities(enabled);
  const { data } = useQuery({
    queryKey: ["faces", "assignments", "count"],
    queryFn: () => faces.assignments(undefined, 1, 0),
    enabled: enabled && canGroupSuggestions,
    refetchInterval: 60000,
  });
  return data?.totalCount;
}

function Crop({
  id,
  label,
  name,
  highlighted = false,
}: {
  id?: number;
  label: string;
  name: string;
  highlighted?: boolean;
}) {
  const fallback = (
    <div className="flex aspect-square items-center justify-center rounded-xl bg-surface text-xs text-muted">
      No preview
    </div>
  );
  return (
    <figure className="min-w-0 space-y-2 text-center">
      {id ? (
        <LoadedImage
          src={faces.detectionCropUrl(id, 320, 1.15)}
          alt={label}
          loading="lazy"
          className={"aspect-square w-full rounded-xl object-cover" + (highlighted ? " ring-2 ring-accent" : "")}
          fallback={fallback}
        />
      ) : (
        fallback
      )}
      <figcaption className="break-words text-sm">
        <span className={"block text-xs " + (highlighted ? "font-semibold text-accent" : "text-muted")}>{label}</span>
        {name}
      </figcaption>
    </figure>
  );
}

export function AssignmentReview({ performerId }: { performerId?: number }) {
  const client = useQueryClient();
  const { canEditOccurrences } = useFaceCapabilities();
  const [page, setPage] = useState(1);
  const [confirm, setConfirm] = useState<Decision | null>(null);
  const query = useQuery({
    queryKey: ["faces", "assignments", performerId, page],
    queryFn: () => faces.assignments(performerId, page, pageSize),
    refetchInterval: confirm ? false : 60000,
  });
  const decision = useMutation({
    mutationFn: async ({ row, action }: Decision) => {
      if (action === "keep") {
        await faces.keepAssignment(row.performerId, row.id);
        return "Kept this assignment and dismissed it for you.";
      }
      const result = await faces.moveAssignment(row.faceId, row.id, action === "unlink");
      const outcome = result.outcomes[0];
      if (!outcome || outcome.error) throw new Error(outcome?.error || "No move result was returned.");
      if (outcome.alreadyMoved) return "This appearance has already moved.";
      return outcome.linkedPerformerName
        ? "Moved to " + outcome.linkedPerformerName + "."
        : "Separated the appearance. Check its current link before making further changes.";
    },
    onSettled: async (_data, _error, { row, action }) => {
      setConfirm(null);
      if (action !== "keep") {
        void client.invalidateQueries({ queryKey: ["face"] });
        void client.invalidateQueries({ queryKey: ["performer"] });
        void client.invalidateQueries({ queryKey: [row.hostType, row.hostId] });
      }
      await client.invalidateQueries({ queryKey: ["faces"] });
      if (
        page > 1 &&
        client.getQueryData<{ items: AssignmentEvidence[] }>(["faces", "assignments", performerId, page])?.items
          .length === 0
      )
        setPage(page - 1);
    },
  });
  const total = query.data?.totalCount ?? 0;
  const busy = decision.isPending;
  return (
    <section className="space-y-4" aria-label="Review suspicious assignments">
      <p className="text-sm text-secondary">
        Review the middle image. The images on either side are examples already linked to each performer. Inspect the
        source before moving an appearance. Keeping the assignment dismisses this finding only for you.
      </p>
      {query.isLoading && <p role="status">Loading assignments…</p>}
      {query.isError && (
        <p role="alert">
          Could not refresh assignments.{" "}
          <button className={button} onClick={() => void query.refetch()}>
            Retry
          </button>
        </p>
      )}
      {decision.isError && (
        <p role="alert" className="text-sm text-red-400">
          {decision.error.message}
        </p>
      )}
      {decision.isSuccess && (
        <p role="status" className="text-sm text-secondary">
          {decision.data}
        </p>
      )}
      {query.data && !total && (
        <p className="rounded-xl border border-dashed border-border p-8 text-center text-sm text-secondary">
          No suspicious assignments to review. Checks run in the background when enough evidence is available.
        </p>
      )}
      {(total > pageSize || page > 1) && (
        <div className="flex items-center gap-3 text-sm">
          <button className={button} disabled={busy || page === 1} onClick={() => setPage(page - 1)}>
            Previous
          </button>
          <span>
            Page {page} of {Math.max(1, Math.ceil(total / pageSize))} · {total} assignments
          </span>
          <button className={button} disabled={busy || page * pageSize >= total} onClick={() => setPage(page + 1)}>
            Next
          </button>
        </div>
      )}
      <div className="grid gap-4 xl:grid-cols-2">
        {query.data?.items.map((row) => (
          <article key={row.id} className="space-y-4 rounded-2xl border border-border bg-card p-4">
            <h3 className="text-center font-semibold text-foreground">
              Does the middle appearance belong to {row.performerName}?
            </h3>
            <div className="mx-auto grid max-w-lg grid-cols-3 gap-3">
              <Crop id={row.ownDetectionId} label="Current reference" name={row.performerName} />
              <Crop
                id={row.detectionId}
                label="Appearance to review"
                highlighted
                name={row.hostType === "image" ? "Image" : row.seconds != null ? formatDuration(row.seconds) : "Video"}
              />
              <Crop id={row.otherDetectionId} label="Suggested reference" name={row.otherName} />
            </div>
            <p className="text-sm text-secondary">
              The middle image looks more like samples linked to {row.otherName} from {row.supportingFiles} other files.
            </p>
            <div className="flex flex-wrap gap-2">
              <a
                className={button}
                target="_blank"
                rel="noopener noreferrer"
                href={buildRouteUrl(
                  row.hostType === "video"
                    ? { page: "video", id: row.hostId, seekTo: row.seconds }
                    : { page: "image", id: row.hostId },
                )}
              >
                Inspect source
              </a>
              <button
                className={button}
                disabled={busy || query.isError}
                onClick={() => decision.mutate({ row, action: "keep" })}
              >
                Keep assignment
              </button>
              {canEditOccurrences && (
                <>
                  <button
                    className={button}
                    disabled={busy || query.isError}
                    onClick={() => setConfirm({ row, action: "unlink" })}
                  >
                    Separate appearance
                  </button>
                  <button
                    className={button + " text-accent"}
                    disabled={busy || query.isError}
                    onClick={() => setConfirm({ row, action: "move" })}
                  >
                    Move to {row.otherName}
                  </button>
                </>
              )}
            </div>
          </article>
        ))}
      </div>
      {confirm && (
        <ConfirmDialog
          open
          title={confirm.action === "move" ? "Move to " + confirm.row.otherName + "?" : "Separate this appearance?"}
          message={
            "This will separate the flagged appearance from " +
            confirm.row.performerName +
            ". The face provider may also move related appearances or reuse an existing face."
          }
          confirmLabel={confirm.action === "move" ? "Move appearance" : "Separate appearance"}
          onCancel={() => setConfirm(null)}
          isPending={busy}
          onConfirm={() => decision.mutate(confirm)}
        />
      )}
    </section>
  );
}
