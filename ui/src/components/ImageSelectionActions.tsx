import { useCallback, useState } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { Clapperboard, Edit, Loader2, Play, Trash2 } from "lucide-react";
import type { BulkDeletionJobStart, DeleteEntityOptions } from "../api/types";
import { images } from "../api/client";
import { useAuth } from "../auth/AuthContext";
import { canDeleteEntity, canWriteEntity } from "../auth/visibility";
import { BulkEditDialog, IMAGE_BULK_FIELDS } from "./BulkEditDialog";
import { ConfirmDialog } from "./ConfirmDialog";
import { GenerateDialog } from "./GenerateDialog";
import { ExtensionSelectionActions } from "./ExtensionSelectionActions";
import { invalidateAfterBulkSaveForLater } from "../state/bookmarkStates";

const actionClass = "flex items-center gap-1 px-2 py-0.5 rounded text-xs";

export interface ImageSelectionActionsProps {
  selectedIds: Set<number>;
  /** Clear the selection — called after any action that consumes it. */
  onSelectNone: () => void;
  /**
   * Open the selection in a viewer. Optional because the viewer is the owning list's — it is scoped to that
   * list's items and paging — so a list without one simply doesn't offer Play.
   */
  onPlay?: () => void;
  /** React Query key to invalidate after a bulk mutation, so the owning list refetches. */
  queryKey?: string;
}

/**
 * The bulk actions offered for a multi-selection of images: play, edit, generate, whatever extensions contribute, and
 * delete — dialogs included. Shared so the native images page and any extension list (the recommendations feed)
 * offer the same actions and keep doing so as actions are added.
 */
export function ImageSelectionActions({
  selectedIds,
  onSelectNone,
  onPlay,
  queryKey = "images",
}: ImageSelectionActionsProps) {
  const { hasPermission } = useAuth();
  const queryClient = useQueryClient();
  const canWrite = canWriteEntity("image", hasPermission);
  const canDelete = canDeleteEntity("image", hasPermission);
  const canDeleteFiles = hasPermission("images.delete.file");
  const canGenerate = hasPermission("jobs.run") && canWrite;

  const [showBulkEdit, setShowBulkEdit] = useState(false);
  const [showDeleteConfirm, setShowDeleteConfirm] = useState(false);
  // The ids are captured when the dialog opens, so the job targets what was selected at that moment.
  const [generateIds, setGenerateIds] = useState<number[] | null>(null);

  const invalidate = useCallback(() => {
    queryClient.invalidateQueries({ queryKey: [queryKey] });
  }, [queryClient, queryKey]);

  const bulkDeleteMut = useMutation<BulkDeletionJobStart, Error, DeleteEntityOptions | undefined>({
    meta: { suppressGlobalError: true },
    mutationFn: async (options) => {
      return images.bulkDelete([...selectedIds], options);
    },
    onSuccess: () => {
      setShowDeleteConfirm(false);
      onSelectNone();
    },
  });

  const bulkEditMut = useMutation({
    mutationFn: (values: Record<string, unknown>) => images.bulkUpdate({ ids: [...selectedIds], ...values } as any),
    onSuccess: (_result, values) => {
      setShowBulkEdit(false);
      onSelectNone();
      invalidate();
      // Ratings and favorites set here are the user's engagement, which cards and the lightbox read separately.
      queryClient.invalidateQueries({ queryKey: ["engagement", "image"] });
      invalidateAfterBulkSaveForLater(queryClient, "image", values);
    },
  });

  return (
    <>
      {onPlay && selectedIds.size > 1 ? (
        <button onClick={onPlay} className={`${actionClass} text-accent hover:text-accent-hover hover:bg-accent/10`}>
          <Play className="w-3 h-3" />
          Play
        </button>
      ) : null}
      {canWrite && (
        <button
          onClick={() => setShowBulkEdit(true)}
          className={`${actionClass} text-accent hover:text-accent-hover hover:bg-accent/10`}
        >
          <Edit className="w-3 h-3" />
          Edit
        </button>
      )}
      {canGenerate && (
        <button
          onClick={() => setGenerateIds([...selectedIds])}
          className={`${actionClass} text-accent hover:text-accent-hover hover:bg-accent/10`}
        >
          <Clapperboard className="w-3 h-3" />
          Generate
        </button>
      )}
      <ExtensionSelectionActions entityType="image" selectedIds={selectedIds} />
      {canDelete && (
        <button
          onClick={() => setShowDeleteConfirm(true)}
          disabled={bulkDeleteMut.isPending}
          className={`${actionClass} text-red-400 hover:text-red-300 hover:bg-red-900/20`}
        >
          {bulkDeleteMut.isPending ? <Loader2 className="w-3 h-3 animate-spin" /> : <Trash2 className="w-3 h-3" />}
          Delete
        </button>
      )}

      <ConfirmDialog
        open={showDeleteConfirm}
        title={`Delete ${selectedIds.size} image${selectedIds.size === 1 ? "" : "s"}`}
        message={`Delete ${selectedIds.size} selected image${selectedIds.size === 1 ? "" : "s"}? This cannot be undone.`}
        confirmLabel={bulkDeleteMut.isPending ? "Queueing..." : "Queue deletion"}
        onConfirm={(options) => bulkDeleteMut.mutate(options)}
        onCancel={() => {
          bulkDeleteMut.reset();
          setShowDeleteConfirm(false);
        }}
        isPending={bulkDeleteMut.isPending}
        errorMessage={bulkDeleteMut.error?.message ?? null}
        showDeleteFile={canDeleteFiles}
        showDeleteGenerated
      />
      <BulkEditDialog
        open={showBulkEdit}
        onClose={() => setShowBulkEdit(false)}
        title="Edit Images"
        selectedCount={selectedIds.size}
        fields={IMAGE_BULK_FIELDS}
        onApply={(values) => bulkEditMut.mutate(values)}
        isPending={bulkEditMut.isPending}
      />
      {generateIds !== null ? (
        <GenerateDialog open imageIds={generateIds} onClose={() => setGenerateIds(null)} />
      ) : null}
    </>
  );
}
