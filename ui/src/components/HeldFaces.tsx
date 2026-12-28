import { ReviewIssueSection } from "./ReviewIssueSection";
import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { faces } from "../api/client";
import type { HeldFaceReviewRow } from "../api/types";
import { buildRouteUrl } from "../router/location";
import { ConfirmDialog } from "./ConfirmDialog";
import { LoadedImage } from "./LoadedImage";
import { markPerformerListsStale } from "./performerListInvalidation";

const reasons = {
  direction: "The held face would replace the main face, so this merge is unavailable.",
  separated: "A recorded separation prevents this merge.",
  weak: "The current snapshots still differ too much.",
  missing: "There are too few snapshots to compare these faces.",
  insufficient: "Fewer than two independent files support this match.",
  ready: "The current snapshots match and independent files support the link.",
};

function Preview({ id, cover, title }: { id: number; cover?: string | null; title: string }) {
  const fallback = (
    <div className="grid aspect-square place-items-center rounded-lg bg-surface text-xs">No preview</div>
  );
  return (
    <a
      className="w-24 shrink-0 text-center text-xs text-accent hover:underline"
      target="_blank"
      rel="noopener noreferrer"
      href={buildRouteUrl({ page: "face", id, detailTab: "appearances" })}
    >
      {cover ? (
        <LoadedImage
          src={cover}
          alt={title}
          className="mb-1 aspect-square w-full rounded-lg object-cover"
          loading="lazy"
          fallback={fallback}
        />
      ) : (
        fallback
      )}
      {title} #{id}
    </a>
  );
}

export function HeldFaces({ performerId, initiallyOpen }: { performerId: number; initiallyOpen: boolean }) {
  const client = useQueryClient();
  const [selected, setSelected] = useState<HeldFaceReviewRow | null>(null);
  const query = useQuery({ queryKey: ["faces", "held", performerId], queryFn: () => faces.held(performerId) });
  const merge = useMutation({
    mutationFn: (row: HeldFaceReviewRow) => faces.mergeHeld(performerId, row.evidence.faceId, row.evidence.mainFaceId!),
    onSettled: async () => {
      setSelected(null);
      markPerformerListsStale(client);
      await Promise.all(["face", "faces", "performer"].map((key) => client.invalidateQueries({ queryKey: [key] })));
    },
  });
  if (query.isLoading) return <p role="status">Comparing linked faces…</p>;
  if (query.data?.length === 0 && !query.isError && !merge.isError) {
    return merge.isSuccess ? <p role="status">Merged the selected face.</p> : null;
  }
  return (
    <ReviewIssueSection
      title="Held Apart"
      initiallyOpen={initiallyOpen}
      failed={query.isError}
      count={query.data?.length}
    >
      <section className="space-y-3 text-sm">
        <p className="text-secondary">
          An earlier check kept these linked faces separate because they looked different from the main face. The link
          can still be correct. Open either thumbnail to inspect its appearances before merging.
        </p>

        {query.isError && (
          <p role="alert">
            Could not load held faces.{" "}
            <button type="button" className="text-accent hover:underline" onClick={() => void query.refetch()}>
              Retry
            </button>
          </p>
        )}
        {merge.isError && <p role="alert">Could not confirm the merge. Check the latest evidence.</p>}
        {merge.isSuccess && <p role="status">Merged the selected face.</p>}
        {query.data?.map((row) => {
          const { faceId, mainFaceId, reason, supportingFiles } = row.evidence;
          return (
            <article key={faceId} className="flex flex-wrap items-center gap-4 rounded-xl border border-border p-3">
              <Preview id={faceId} cover={row.cover} title="Held face" />
              {mainFaceId && <Preview id={mainFaceId} cover={row.mainCover} title="Main face" />}
              <div className="min-w-48 flex-1">
                <p>{reasons[reason]}</p>
                {(reason === "ready" || reason === "insufficient") && (
                  <p className="text-xs text-muted">Supporting files from the original main face · {supportingFiles}</p>
                )}
              </div>
              {reason === "ready" && mainFaceId && (
                <button
                  className="rounded-lg border border-border px-3 py-2 hover:bg-card-hover disabled:opacity-50"
                  disabled={merge.isPending || query.isError}
                  onClick={() => setSelected(row)}
                >
                  Review merge
                </button>
              )}
            </article>
          );
        })}
        {selected && (
          <ConfirmDialog
            open
            title="Merge these two faces?"
            message={`Move the appearances of held face #${selected.evidence.faceId} into main face #${selected.evidence.mainFaceId}. Other linked faces will stay separate.`}
            confirmLabel="Merge faces"
            onCancel={() => setSelected(null)}
            isPending={merge.isPending}
            onConfirm={() => merge.mutate(selected)}
          />
        )}
      </section>
    </ReviewIssueSection>
  );
}
