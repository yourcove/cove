import { ReviewIssueSection } from "./ReviewIssueSection";
import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { faces } from "../api/client";
import type { AssignmentEvidence } from "../api/types";
import { useFaceCapabilities } from "../hooks/useFaceCapabilities";
import { buildRouteUrl } from "../router/location";
import { PerformerChoice } from "./FaceAppearanceBreakdown";
import { ConfirmDialog } from "./ConfirmDialog";
import { LoadedImage } from "./LoadedImage";
import { formatDuration } from "./shared";

const button = "rounded-lg border border-border px-3 py-1.5 text-sm hover:bg-card-hover disabled:opacity-50";
const pageSize = 8;
type Decision = {
  row: AssignmentEvidence;
  action: "keep" | "move" | "unlink" | "relink";
  selection?: number[];
  performer?: { id: number; name: string };
};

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
  id?: number | null;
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

function DisagreementCard({
  row,
  disabled,
  canEdit,
  onKeep,
  onConfirm,
}: {
  row: AssignmentEvidence;
  disabled: boolean;
  canEdit: boolean;
  onKeep: () => void;
  onConfirm: (decision: Decision) => void;
}) {
  const [selected, setSelected] = useState<number[]>([]);
  const [choosing, setChoosing] = useState(false);
  const mixed = row.concern === "mixed";
  const samples = [...(row.samples ?? [])].sort((a, b) => Number(!!a.flagged) - Number(!!b.flagged));
  const flagged = samples.find((s) => s.flagged);
  const selection = samples.filter((s) => selected.includes(s.appearanceId)).map((s) => s.appearanceId);
  return (
    <article className="space-y-4 rounded-2xl border border-border bg-card p-4">
      <div className="flex items-start gap-4">
        <div className="w-24 shrink-0">
          <Crop id={row.ownDetectionId} label="Reference" name={row.performerName} />
        </div>
        <div className="space-y-2 text-sm text-secondary">
          <h3 className="font-semibold text-foreground">
            {mixed ? "Possible mixed identity" : "Possibly incorrect link"} · {row.performerName}
          </h3>
          <p>
            {mixed
              ? "Some appearances match the performer closely. Others look very different."
              : "These appearances resemble one another but differ from the linked performer."}
          </p>
          <p>
            Compared {row.sampleCount} samples from {row.fileCount} files.{" "}
            {samples.length !== row.sampleCount && "Showing the strongest and weakest matches."}
          </p>
          <a
            className="text-accent hover:underline"
            target="_blank"
            rel="noopener noreferrer"
            href={buildRouteUrl({ page: "face", id: row.faceId, detailTab: "appearances" })}
          >
            Review all appearances on face #{row.faceId}
          </a>
        </div>
      </div>
      <p className="text-xs text-muted">
        Similarity to {row.performerName} · Higher scores mean a closer match. Open a time or image to inspect the
        source.
      </p>
      <div className="grid grid-cols-2 gap-3 sm:grid-cols-3">
        {samples.map((sample, index) => {
          const checked = selection.includes(sample.appearanceId);
          const title =
            sample.hostType === "image" ? "Image" : sample.seconds != null ? formatDuration(sample.seconds) : "Video";
          return (
            <div key={sample.appearanceId} className="min-w-0 text-center text-sm">
              <label className={canEdit ? "block cursor-pointer" : "block"}>
                <Crop
                  id={sample.detectionId}
                  label={sample.flagged ? "Weakest sample" : index === 0 ? "Closest sample" : "Sample " + (index + 1)}
                  name={sample.similarity.toFixed(3)}
                  highlighted={checked}
                />
                {canEdit && (
                  <span className="inline-flex items-center gap-1 py-1">
                    <input
                      type="checkbox"
                      aria-label={"Select sample " + (index + 1)}
                      disabled={disabled}
                      checked={checked}
                      onChange={() =>
                        setSelected(
                          checked
                            ? selection.filter((id) => id !== sample.appearanceId)
                            : [...selection, sample.appearanceId],
                        )
                      }
                    />
                    Select
                  </span>
                )}
              </label>
              <a
                className="block text-accent hover:underline"
                target="_blank"
                rel="noopener noreferrer"
                href={buildRouteUrl(
                  sample.hostType === "video"
                    ? { page: "video", id: sample.hostId, seekTo: sample.seconds }
                    : { page: "image", id: sample.hostId },
                )}
              >
                {title} ↗
              </a>
            </div>
          );
        })}
      </div>
      {row.otherName && flagged && (
        <div className="flex items-center gap-3 text-sm text-secondary">
          <div className="w-24 shrink-0">
            <Crop id={row.otherDetectionId} label="Alternative" name={row.otherName} />
          </div>
          <p>
            The suggested alternative applies only to the weakest sample. {row.supportingFiles} other files support{" "}
            {row.otherName}.
          </p>
        </div>
      )}
      <div className="flex flex-wrap gap-2">
        {canEdit && (
          <button
            className={button}
            disabled={disabled || selection.length === 0}
            onClick={() => onConfirm({ row, action: "unlink", selection })}
          >
            Separate selected ({selection.length})
          </button>
        )}
        {canEdit && row.otherName && flagged && (
          <button
            className={button}
            disabled={disabled || selection.length !== 1 || selection[0] !== flagged.appearanceId}
            onClick={() => onConfirm({ row, action: "move", selection })}
          >
            Move weakest to {row.otherName}
          </button>
        )}
        <button className={button} disabled={disabled || selection.length > 0} onClick={() => setChoosing(!choosing)}>
          {choosing ? "Cancel change" : "Change performer for whole face"}
        </button>
        <button className={button} disabled={disabled || selection.length > 0} onClick={onKeep}>
          Keep assignment
        </button>
      </div>
      {choosing && !disabled && !selection.length && (
        <PerformerChoice
          onChoose={(performer) => {
            if (performer.id !== row.performerId) onConfirm({ row, action: "relink", performer });
          }}
        />
      )}
    </article>
  );
}

export function AssignmentReview({ performerId, initiallyOpen }: { performerId?: number; initiallyOpen?: boolean }) {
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
    mutationFn: async ({ row, action, selection, performer }: Decision) => {
      if (action === "keep") {
        await faces.keepAssignment(row.performerId, row.id);
        return "Kept this assignment and dismissed it for you.";
      }
      if (action === "relink" && performer) {
        await faces.link(row.faceId, {
          performerId: performer.id,
          assignmentFindingId: row.id,
          assignmentVersion: row.assignmentVersion,
        });
        return "Changed the face link to " + performer.name + ".";
      }
      const result = await faces.moveAssignment(row.faceId, row.id, action === "unlink", selection);
      if (result.outcomes.length > 1) {
        const errors = result.outcomes.filter((o) => o.error);
        if (errors.length)
          throw new Error(
            "Could not separate appearances on " +
              errors.length +
              " of " +
              result.outcomes.length +
              " files. Review the current face before retrying.",
          );
        return "Processed " + result.outcomes.length + " files. Check the resulting face links.";
      }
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
        for (const host of row.samples?.length ? row.samples : [row])
          void client.invalidateQueries({ queryKey: [host.hostType, host.hostId] });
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
  if (performerId != null && page === 1 && query.isLoading) return <p role="status">Loading assignments…</p>;
  if (performerId != null && query.data && !total && !query.isError && !decision.isError) {
    return decision.isSuccess ? <p role="status">{decision.data}</p> : null;
  }
  const content = (
    <section className="space-y-4" aria-label="Review suspicious assignments">
      <p className="text-sm text-secondary">
        Compare each appearance with the reference before making changes. Keeping an assignment dismisses that finding
        only for you.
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
        {query.data?.items.map((row) =>
          row.concern ? (
            <DisagreementCard
              key={row.id}
              row={row}
              canEdit={canEditOccurrences}
              disabled={busy || query.isError}
              onKeep={() => decision.mutate({ row, action: "keep" })}
              onConfirm={setConfirm}
            />
          ) : (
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
                  name={
                    row.hostType === "image" ? "Image" : row.seconds != null ? formatDuration(row.seconds) : "Video"
                  }
                />
                <Crop id={row.otherDetectionId} label="Suggested reference" name={row.otherName ?? ""} />
              </div>
              <p className="text-sm text-secondary">
                The middle image looks more like samples linked to {row.otherName} from {row.supportingFiles} other
                files.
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
          ),
        )}
      </div>
      {confirm && (
        <ConfirmDialog
          open
          title={
            confirm.action === "relink"
              ? "Change the whole face link?"
              : confirm.action === "move"
                ? "Move to " + confirm.row.otherName + "?"
                : confirm.selection
                  ? "Separate selected appearances?"
                  : "Separate this appearance?"
          }
          message={
            confirm.action === "relink"
              ? "All appearances on face #" +
                confirm.row.faceId +
                " will change from " +
                confirm.row.performerName +
                " to " +
                confirm.performer?.name +
                ". If the face contains different people, separate them first."
              : (confirm.selection
                  ? confirm.selection.length === 1
                    ? "This will separate the selected appearance from "
                    : "This will separate " + confirm.selection.length + " selected appearances from "
                  : "This will separate the flagged appearance from ") +
                confirm.row.performerName +
                ". The face provider may also move related appearances or reuse an existing face."
          }
          confirmLabel={
            confirm.action === "relink"
              ? "Change performer"
              : confirm.action === "move"
                ? "Move appearance"
                : confirm.selection
                  ? "Separate selected"
                  : "Separate appearance"
          }
          onCancel={() => setConfirm(null)}
          isPending={busy}
          onConfirm={() => decision.mutate(confirm)}
        />
      )}
    </section>
  );
  return performerId == null ? (
    content
  ) : (
    <ReviewIssueSection
      title="Suspicious Assignments"
      initiallyOpen={initiallyOpen}
      failed={query.isError}
      count={query.data?.totalCount}
    >
      {content}
    </ReviewIssueSection>
  );
}
