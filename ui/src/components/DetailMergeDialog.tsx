import { dialogConfirmProps, handleDialogConfirm } from "../keyboard/dialog";
import { useOverlayFocus } from "../hooks/useOverlayFocus";
import { QueryKey, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { GitMerge, Loader2, Search, X } from "lucide-react";
import { useRef, useId, useMemo, useState, type ReactNode } from "react";
import { MAX_REVIEWED_ITEMS } from "./MergeDialog";
import { LoadedImage } from "./LoadedImage";
import { useBodyScrollLock } from "../hooks/useBodyScrollLock";

export interface DetailMergeCandidate {
  id: number;
  name: string;
  imagePath?: string;
  subtitle?: string;
}

interface Props {
  open: boolean;
  onClose: () => void;
  entityType: "video" | "performer" | "tag" | "studio";
  targetItem: DetailMergeCandidate;
  searchItems: (term: string) => Promise<DetailMergeCandidate[]>;
  onMerge: (targetId: number, sourceIds: number[]) => Promise<unknown>;
  invalidateQueryKeys: Array<string | QueryKey>;
  onMerged?: () => void;
  /** When given, the merge goes through a review shell instead of running from this dialog. */
  renderReview?: (targetId: number, sourceIds: number[], onBack: () => void) => ReactNode;
}

const plural = (count: number, word: string) => `${count} ${word}${count === 1 ? "" : "s"}`;

export function DetailMergeDialog({
  open,
  onClose,
  entityType,
  targetItem,
  searchItems,
  onMerge,
  invalidateQueryKeys,
  onMerged,
  renderReview,
}: Props) {
  const queryClient = useQueryClient();
  const [review, setReview] = useState(false);
  const [searchTerm, setSearchTerm] = useState("");
  const [selectedIds, setSelectedIds] = useState<number[]>([]);
  // "intoCurrent": merge other entries into this one (this one is kept).
  // "intoOther":   merge this entry into another one (the other one is kept, this is removed).
  const [direction, setDirection] = useState<"intoCurrent" | "intoOther">("intoCurrent");

  useBodyScrollLock(open);
  const panelRef = useRef<HTMLDivElement>(null);
  useOverlayFocus(open && !review, panelRef, onClose);
  const titleId = useId();

  // Clear the dialog when it closes so the next open starts fresh.
  const [prevOpen, setPrevOpen] = useState(open);
  if (open !== prevOpen) {
    setPrevOpen(open);
    if (!open) {
      setReview(false);
      setSearchTerm("");
      setSelectedIds([]);
      setDirection("intoCurrent");
    }
  }

  const { data, isLoading } = useQuery({
    queryKey: ["detail-merge", entityType, targetItem.id, searchTerm],
    queryFn: () => searchItems(searchTerm),
    enabled: open,
  });

  const candidates = useMemo(() => (data ?? []).filter((item) => item.id !== targetItem.id), [data, targetItem.id]);

  const mergeMut = useMutation({
    // intoCurrent: keep this entry, fold the selected entries into it.
    // intoOther:   keep the single selected entry, fold this entry into it.
    mutationFn: () =>
      direction === "intoCurrent" ? onMerge(targetItem.id, selectedIds) : onMerge(selectedIds[0], [targetItem.id]),
    onSuccess: async () => {
      for (const key of invalidateQueryKeys) {
        await queryClient.invalidateQueries({ queryKey: typeof key === "string" ? [key] : key });
      }
      onMerged?.();
      onClose();
    },
  });

  if (!open) return null;

  const reviewable = renderReview != null && selectedIds.length > 0 && selectedIds.length < MAX_REVIEWED_ITEMS;
  if (review && renderReview && reviewable)
    return renderReview(
      direction === "intoCurrent" ? targetItem.id : selectedIds[0],
      direction === "intoCurrent" ? selectedIds : [targetItem.id],
      () => setReview(false),
    );

  const intoOther = direction === "intoOther";
  const toggleSelection = (id: number) => {
    setSelectedIds((prev) => {
      if (prev.includes(id)) return prev.filter((item) => item !== id);
      // Merging into another entry has exactly one destination, so it's single-select.
      return intoOther ? [id] : [...prev, id];
    });
  };

  return (
    <div className="fixed inset-0 z-[110] flex items-center justify-center px-4">
      <div className="absolute inset-0 bg-black/70" onClick={onClose} />
      <div
        ref={panelRef}
        tabIndex={-1}
        role="dialog"
        onKeyDown={handleDialogConfirm}
        aria-modal="true"
        aria-labelledby={titleId}
        className="relative flex w-full max-w-2xl max-h-[85vh] flex-col overflow-hidden rounded-xl border border-border bg-background shadow-2xl"
      >
        <div className="flex items-center justify-between border-b border-border px-5 py-4">
          <div>
            <h2 id={titleId} className="flex items-center gap-2 text-lg font-semibold text-foreground">
              <GitMerge className="h-5 w-5" /> Merge {entityType.charAt(0).toUpperCase() + entityType.slice(1)}s
            </h2>
            <p className="mt-1 text-sm text-secondary">
              {intoOther
                ? `Merge this ${entityType} into another one, then remove it. The selected one is kept.`
                : `Keep this ${entityType} and merge other matching entries into it, then remove them.`}
            </p>
          </div>
          <button
            aria-label="Close merge dialog"
            onClick={onClose}
            className="rounded p-1 text-secondary hover:bg-surface hover:text-foreground"
          >
            <X className="h-5 w-5" />
          </button>
        </div>

        <div className="space-y-4 overflow-y-auto px-5 py-4">
          <div className="inline-flex rounded-lg border border-border bg-card p-0.5 text-xs font-medium">
            <button
              type="button"
              onClick={() => {
                setDirection("intoCurrent");
                setSelectedIds([]);
              }}
              className={`rounded-md px-3 py-1.5 transition-colors ${!intoOther ? "bg-accent text-white" : "text-secondary hover:text-foreground"}`}
            >
              Merge others into this
            </button>
            <button
              type="button"
              onClick={() => {
                setDirection("intoOther");
                setSelectedIds([]);
              }}
              className={`rounded-md px-3 py-1.5 transition-colors ${intoOther ? "bg-accent text-white" : "text-secondary hover:text-foreground"}`}
            >
              Merge this into another
            </button>
          </div>

          <div
            className={`rounded-lg border p-3 ${intoOther ? "border-red-600/30 bg-red-600/10" : "border-green-600/30 bg-green-600/10"}`}
          >
            <div className={`text-xs uppercase tracking-wide ${intoOther ? "text-red-300" : "text-green-300"}`}>
              {intoOther ? "Merge in, then remove" : "Keep"}
            </div>
            <div className="mt-1 text-sm font-medium text-foreground">{targetItem.name}</div>
            {targetItem.subtitle && <div className="mt-0.5 text-xs text-muted">{targetItem.subtitle}</div>}
          </div>

          <div className="relative">
            <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-muted" />
            <input
              type="text"
              value={searchTerm}
              onChange={(e) => setSearchTerm(e.target.value)}
              placeholder={intoOther ? `Search a ${entityType} to merge into...` : `Search ${entityType}s to merge...`}
              className="w-full rounded-lg border border-border bg-input py-2 pl-9 pr-3 text-sm text-foreground focus:border-accent focus:outline-none"
            />
          </div>

          <div className="space-y-2">
            {isLoading && (
              <div className="flex items-center gap-2 rounded-lg border border-border bg-card px-3 py-4 text-sm text-secondary">
                <Loader2 className="h-4 w-4 animate-spin" /> Loading candidates...
              </div>
            )}

            {!isLoading && candidates.length === 0 && (
              <div className="rounded-lg border border-border bg-card px-3 py-4 text-sm text-secondary">
                No merge candidates found.
              </div>
            )}

            {!isLoading &&
              candidates.map((candidate) => {
                const selected = selectedIds.includes(candidate.id);
                return (
                  <button
                    key={candidate.id}
                    onClick={() => toggleSelection(candidate.id)}
                    className={`flex w-full items-center gap-3 rounded-lg border px-3 py-2 text-left transition-colors ${
                      selected
                        ? "border-accent bg-accent/10"
                        : "border-border bg-card hover:border-accent/50 hover:bg-surface"
                    }`}
                  >
                    <div
                      className={`flex h-4 w-4 items-center justify-center rounded border ${selected ? "border-accent bg-accent" : "border-border bg-surface"}`}
                    >
                      {selected && <div className="h-1.5 w-1.5 rounded-full bg-white" />}
                    </div>
                    {candidate.imagePath ? (
                      <LoadedImage src={candidate.imagePath} alt="" className="h-10 w-10 rounded object-cover" />
                    ) : (
                      <div className="h-10 w-10 rounded bg-surface" />
                    )}
                    <div className="min-w-0 flex-1">
                      <div className="truncate text-sm font-medium text-foreground">{candidate.name}</div>
                      {candidate.subtitle && <div className="truncate text-xs text-muted">{candidate.subtitle}</div>}
                    </div>
                  </button>
                );
              })}
          </div>
        </div>

        <div className="flex items-center justify-between border-t border-border px-5 py-4">
          <div className="text-sm text-secondary">
            {intoOther
              ? selectedIds.length === 0
                ? `Select the ${entityType} to keep`
                : "Kept entry selected"
              : `${selectedIds.length} to merge in, then remove`}
          </div>
          <div className="flex items-center gap-2">
            <button
              onClick={onClose}
              className="rounded border border-border px-3 py-1.5 text-sm text-secondary hover:text-foreground"
            >
              Cancel
            </button>
            <button
              {...dialogConfirmProps}
              onClick={() => (reviewable ? setReview(true) : mergeMut.mutate())}
              disabled={selectedIds.length === 0 || mergeMut.isPending}
              className="inline-flex items-center gap-2 rounded bg-yellow-600 px-3 py-1.5 text-sm font-medium text-white hover:bg-yellow-500 disabled:cursor-not-allowed disabled:opacity-60"
            >
              {mergeMut.isPending ? <Loader2 className="h-4 w-4 animate-spin" /> : <GitMerge className="h-4 w-4" />}
              {reviewable
                ? "Compare metadata"
                : intoOther
                  ? `Merge & remove this ${entityType}`
                  : `Merge & remove ${plural(selectedIds.length, entityType)}`}
            </button>
          </div>
        </div>
      </div>
    </div>
  );
}
