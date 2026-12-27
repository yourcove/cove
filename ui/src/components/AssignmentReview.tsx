import { ReviewIssueSection } from "./ReviewIssueSection";
import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { faces } from "../api/client";
import type { SuspiciousAppearance, SuspiciousFace } from "../api/types";
import { useFaceCapabilities } from "../hooks/useFaceCapabilities";
import type { Route } from "../router/location";
import { createRouteLinkProps } from "./cardNavigation";
import { moveFaceAppearances, PerformerChoice } from "./faceAppearanceMoves";
import { appearanceSourceUrl } from "./FaceSuspiciousAppearances";
import { ConfirmDialog } from "./ConfirmDialog";
import { LoadedImage } from "./LoadedImage";
import { formatDuration } from "./shared";

const button = "rounded-lg border border-border px-3 py-1.5 text-sm hover:bg-card-hover disabled:opacity-50";
const pageSize = 8;
type PerformerRef = { id: number; name: string };
type Decision =
  | { row: SuspiciousFace; action: "keep" | "unlink" }
  | { row: SuspiciousFace; action: "move" | "relink"; performer: PerformerRef };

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

const sourceLabel = (item: SuspiciousAppearance) =>
  item.hostType === "image" ? "Image" : item.seconds != null ? formatDuration(item.seconds) : "Video";

function SourceLink({
  item,
  className,
  children,
}: {
  item: SuspiciousAppearance;
  className: string;
  children: string;
}) {
  return (
    <a className={className} target="_blank" rel="noopener noreferrer" href={appearanceSourceUrl(item)}>
      {children}
    </a>
  );
}

/** Opens the face on its suspicious appearances, where they are corrected. */
function ReviewLink({
  row,
  className,
  onNavigate,
}: {
  row: SuspiciousFace;
  className: string;
  onNavigate: (r: any) => void;
}) {
  const route: Route = { page: "face", id: row.faceId, detailTab: "appearances", appearanceView: "suspicious" };
  return (
    <a {...createRouteLinkProps<HTMLAnchorElement>(route, () => onNavigate(route))} className={className}>
      {row.suspiciousCount === 1 ? "Open face" : `Review ${row.suspiciousCount.toLocaleString()} appearances`}
    </a>
  );
}

interface CardProps {
  row: SuspiciousFace;
  disabled: boolean;
  onDecide: (decision: Decision) => void;
  onNavigate: (r: any) => void;
}

/** A face with several suspicious appearances. It only shows them; selecting and moving happens on the face. */
function FaceCard({ row, disabled, onDecide, onNavigate }: CardProps) {
  const [choosing, setChoosing] = useState(false);
  return (
    <article className="space-y-4 rounded-2xl border border-border bg-card p-4">
      <div className="flex items-start gap-4">
        <div className="w-24 shrink-0">
          <Crop id={row.referenceDetectionId} label="Reference" name={row.performerName} />
        </div>
        <div className="min-w-0 space-y-2 text-sm text-secondary">
          <h3 className="font-semibold text-foreground">
            {row.concern === "mixed"
              ? "Possible mixed identity"
              : row.concern === "weakLink"
                ? "Possibly incorrect link"
                : "Possible other performers"}{" "}
            · {row.performerName}
          </h3>
          <p className="text-foreground">
            {row.suspiciousCount.toLocaleString()} suspicious of {row.comparedCount.toLocaleString()} compared
          </p>
          <p>
            {row.concern === "mixed"
              ? "Some appearances match the performer closely. Others look very different."
              : row.concern === "weakLink"
                ? "These appearances resemble one another but differ from the linked performer."
                : "Some appearances look more like another performer."}
          </p>
        </div>
      </div>
      <div className="grid grid-cols-3 gap-3">
        {row.preview.map((item) => (
          <div key={item.appearanceId} className="min-w-0 text-center text-sm">
            <Crop id={item.detectionId} label="Similarity" name={item.similarity.toFixed(2)} />
            {item.otherName && <p className="break-words text-xs text-secondary">Possibly {item.otherName}</p>}
            <SourceLink item={item} className="block text-accent hover:underline">
              {sourceLabel(item) + " ↗"}
            </SourceLink>
          </div>
        ))}
      </div>
      <div className="flex flex-wrap gap-2">
        <ReviewLink row={row} className={button + " text-accent"} onNavigate={onNavigate} />
        <button className={button} disabled={disabled} onClick={() => onDecide({ row, action: "keep" })}>
          Keep assignment
        </button>
        {row.concern && (
          <button
            className={button}
            disabled={disabled}
            aria-expanded={choosing}
            onClick={() => setChoosing(!choosing)}
          >
            {choosing ? "Cancel change" : "Change performer for whole face"}
          </button>
        )}
      </div>
      {choosing && !disabled && (
        <PerformerChoice
          onChoose={(performer) => {
            if (performer.id !== row.performerId) onDecide({ row, action: "relink", performer });
          }}
        />
      )}
    </article>
  );
}

/** A face with one suspicious appearance, which is quick to judge right here. */
function SingleCard({ row, disabled, canEdit, onDecide, onNavigate }: CardProps & { canEdit: boolean }) {
  const [choosing, setChoosing] = useState<"move" | "relink" | null>(null);
  const item = row.preview[0];
  const other =
    item.otherPerformerId != null && item.otherName ? { id: item.otherPerformerId, name: item.otherName } : null;
  return (
    <article className="space-y-4 rounded-2xl border border-border bg-card p-4">
      <h3 className="text-center font-semibold text-foreground">
        Does {other ? "the middle" : "the second"} appearance belong to {row.performerName}?
      </h3>
      <div className={"mx-auto grid max-w-lg gap-3 " + (other ? "grid-cols-3" : "grid-cols-2")}>
        <Crop id={row.referenceDetectionId} label="Current reference" name={row.performerName} />
        <Crop id={item.detectionId} label="Appearance to review" highlighted name={sourceLabel(item)} />
        {other && <Crop id={item.otherDetectionId} label="Suggested reference" name={other.name} />}
      </div>
      <p className="text-sm text-secondary">
        {other
          ? `The middle image looks more like samples linked to ${other.name} from ${item.supportingFiles} other files.`
          : `This is the only appearance left to review of ${row.comparedCount.toLocaleString()} compared. It looks very different from ${row.performerName}.`}
      </p>
      {canEdit && !item.groupKey && (
        <p className="text-sm text-secondary">
          This appearance cannot be told from another one in the same {item.hostType}, so it cannot be moved on its own.
        </p>
      )}
      <div className="flex flex-wrap gap-2">
        <SourceLink item={item} className={button}>
          Inspect source
        </SourceLink>
        <ReviewLink row={row} className={button} onNavigate={onNavigate} />
        <button className={button} disabled={disabled} onClick={() => onDecide({ row, action: "keep" })}>
          Keep assignment
        </button>
        {canEdit && item.groupKey && (
          <>
            <button className={button} disabled={disabled} onClick={() => onDecide({ row, action: "unlink" })}>
              Separate appearance
            </button>
            {other ? (
              <button
                className={button + " text-accent"}
                disabled={disabled}
                onClick={() => onDecide({ row, action: "move", performer: other })}
              >
                Move to {other.name}
              </button>
            ) : (
              <button
                className={button}
                disabled={disabled}
                aria-expanded={choosing === "move"}
                onClick={() => setChoosing(choosing === "move" ? null : "move")}
              >
                Move to...
              </button>
            )}
          </>
        )}
        {row.concern === "weakLink" && (
          <button
            className={button}
            disabled={disabled}
            aria-expanded={choosing === "relink"}
            onClick={() => setChoosing(choosing === "relink" ? null : "relink")}
          >
            Change performer for whole face
          </button>
        )}
      </div>
      {choosing && !disabled && (
        <PerformerChoice
          onChoose={(performer) => {
            if (performer.id !== row.performerId) onDecide({ row, action: choosing, performer });
          }}
        />
      )}
    </article>
  );
}

function describeDecision(decision: Decision) {
  const { row } = decision;
  switch (decision.action) {
    case "keep":
      return {
        title: `Keep all ${row.suspiciousCount.toLocaleString()} appearances?`,
        message: `This says that they all show ${row.performerName}. Cove no longer shows them to you as suspicious. The face returns to this list only when a new suspicious appearance is found.`,
        confirmLabel: "Keep assignment",
      };
    case "relink":
      return {
        title: "Change the whole face link?",
        message: `All appearances on face #${row.faceId} will change from ${row.performerName} to ${decision.performer.name}. If the face contains different people, separate them first.`,
        confirmLabel: "Change performer",
      };
    case "move":
      return {
        title: `Move to ${decision.performer.name}?`,
        message: `Only this appearance leaves ${row.performerName}. If it becomes a new face, that face is linked to ${decision.performer.name}. If it matches a face that already exists, it joins that face, which is left as it is.`,
        confirmLabel: "Move appearance",
      };
    default:
      return {
        title: "Separate this appearance?",
        message: `Only this appearance leaves ${row.performerName}. It joins the face it matches, or becomes a new face.`,
        confirmLabel: "Separate appearance",
      };
  }
}

export function AssignmentReview({
  performerId,
  initiallyOpen,
  onNavigate,
}: {
  performerId?: number;
  initiallyOpen?: boolean;
  onNavigate: (r: any) => void;
}) {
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
    mutationFn: async (choice: Decision) => {
      const { row } = choice;
      if (choice.action === "keep") {
        const { keptCount } = await faces.keepSuspiciousAppearances(
          row.faceId,
          row.suspiciousCount === 1 ? { appearanceIds: [row.preview[0].appearanceId] } : { all: true },
        );
        if (keptCount === 0) return "Nothing to keep: these appearances are no longer suspicious.";
        return `Kept this assignment. ${keptCount.toLocaleString()} ${keptCount === 1 ? "appearance is" : "appearances are"} no longer suspicious to you.`;
      }
      if (choice.action === "relink") {
        await faces.link(row.faceId, {
          performerId: choice.performer.id,
          assignmentFindingId: row.id,
          assignmentVersion: row.assignmentVersion ?? undefined,
        });
        return "Changed the face link to " + choice.performer.name + ".";
      }
      const item = row.preview[0];
      const [outcome] = await moveFaceAppearances(
        row.faceId,
        [
          {
            host: { hostType: item.hostType, hostId: item.hostId, title: item.title ?? "" },
            groupKeys: [item.groupKey!],
            appearanceIds: [item.appearanceId],
            wholeHost: false,
          },
        ],
        choice.action === "move" ? choice.performer : undefined,
      );
      if (outcome.error) throw new Error(outcome.error);
      if (outcome.alreadyMoved) return "This appearance has already moved.";
      return outcome.linkedPerformerName
        ? "Moved to " + outcome.linkedPerformerName + "."
        : "Separated the appearance. Check its current link before making further changes.";
    },
    onSettled: async (_data, _error, { row, action }) => {
      setConfirm(null);
      if (action === "keep") {
        void client.invalidateQueries({ queryKey: ["face", row.faceId, "suspicious-appearances"] });
      } else {
        void client.invalidateQueries({ queryKey: ["face"] });
        void client.invalidateQueries({ queryKey: ["performer"] });
        for (const host of row.preview) void client.invalidateQueries({ queryKey: [host.hostType, host.hostId] });
      }
      await client.invalidateQueries({ queryKey: ["faces"] });
      if (
        page > 1 &&
        client.getQueryData<{ items: SuspiciousFace[] }>(["faces", "assignments", performerId, page])?.items.length ===
          0
      )
        setPage(page - 1);
    },
  });
  const decide = (choice: Decision) =>
    choice.action === "keep" && choice.row.suspiciousCount === 1 ? decision.mutate(choice) : setConfirm(choice);
  const total = query.data?.totalCount ?? 0;
  const busy = decision.isPending;
  if (performerId != null && page === 1 && query.isLoading) return <p role="status">Loading assignments…</p>;
  if (performerId != null && query.data && !total && !query.isError && !decision.isError) {
    return decision.isSuccess ? <p role="status">{decision.data}</p> : null;
  }
  const content = (
    <section className="space-y-4" aria-label="Review suspicious assignments">
      <p className="text-sm text-secondary">
        Each entry is a face with appearances that may not show its performer. Keeping an assignment dismisses them only
        for you.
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
          No suspicious assignments to review. This does not mean that every link is correct.
        </p>
      )}
      {(total > pageSize || page > 1) && (
        <div className="flex items-center gap-3 text-sm">
          <button className={button} disabled={busy || page === 1} onClick={() => setPage(page - 1)}>
            Previous
          </button>
          <span>
            Page {page} of {Math.max(1, Math.ceil(total / pageSize))} · {total} faces
          </span>
          <button className={button} disabled={busy || page * pageSize >= total} onClick={() => setPage(page + 1)}>
            Next
          </button>
        </div>
      )}
      <div className="grid gap-4 xl:grid-cols-2">
        {query.data?.items.map((row) =>
          row.suspiciousCount === 1 ? (
            <SingleCard
              key={row.faceId}
              row={row}
              canEdit={canEditOccurrences}
              disabled={busy || query.isError}
              onDecide={decide}
              onNavigate={onNavigate}
            />
          ) : (
            <FaceCard
              key={row.faceId}
              row={row}
              disabled={busy || query.isError}
              onDecide={decide}
              onNavigate={onNavigate}
            />
          ),
        )}
      </div>
      {confirm && (
        <ConfirmDialog
          open
          {...describeDecision(confirm)}
          destructive={false}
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
