import { DialogPanel } from "./DialogPanel";
import { dialogConfirmProps } from "../keyboard/dialog";
import { useMemo, useState } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { Loader2, Search, X } from "lucide-react";
import { performers, studios, tags } from "../api/client";
import type { MetadataServer } from "../api/types";
import { useAppConfig, useSfwMode } from "../state/AppConfigContext";
import { SFW_HIDDEN_METADATA_BATCH_FIELDS } from "./sfwPerformerFields";
import { SourceOrderList } from "./SourceOrderList";
import { useServerChoices } from "./EntityResearchShared";

type MetadataBatchEntity = "performer" | "studio" | "tag";

interface Props {
  open: boolean;
  entityType: MetadataBatchEntity;
  selectedIds: number[];
  onClose: () => void;
  onQueued?: () => void;
}

const ENTITY_COPY: Record<MetadataBatchEntity, { singular: string; plural: string }> = {
  performer: { singular: "performer", plural: "performers" },
  studio: { singular: "studio", plural: "studios" },
  tag: { singular: "tag", plural: "tags" },
};

const EXCLUDE_FIELD_OPTIONS: Record<MetadataBatchEntity, Array<{ id: string; label: string }>> = {
  performer: [
    { id: "name", label: "Name" },
    { id: "disambiguation", label: "Disambiguation" },
    { id: "gender", label: "Gender" },
    { id: "birthdate", label: "Birth date" },
    { id: "deathdate", label: "Death date" },
    { id: "country", label: "Country" },
    { id: "ethnicity", label: "Ethnicity" },
    { id: "eyecolor", label: "Eye color" },
    { id: "haircolor", label: "Hair color" },
    { id: "height", label: "Height" },
    { id: "measurements", label: "Measurements" },
    { id: "faketits", label: "Fake tits" },
    { id: "career", label: "Career dates" },
    { id: "tattoos", label: "Tattoos" },
    { id: "piercings", label: "Piercings" },
    { id: "aliases", label: "Aliases" },
    { id: "urls", label: "URLs" },
    { id: "image", label: "Image" },
  ],
  studio: [
    { id: "name", label: "Name" },
    { id: "aliases", label: "Aliases" },
    { id: "urls", label: "URLs" },
    { id: "parent", label: "Parent studio" },
    { id: "image", label: "Image" },
  ],
  tag: [
    { id: "name", label: "Name" },
    { id: "description", label: "Description" },
    { id: "aliases", label: "Aliases" },
  ],
};

// Stable fallback, so the reset below only sees a new list when the configured servers change.
const NO_METADATA_SERVERS: MetadataServer[] = [];
const NO_FIELDS: readonly string[] = [];

/**
 * Research for performers, studios and tags: queues a run that scores each one's candidates from the
 * chosen metadata servers and applies the best when it is sure enough. The video dialog's counterpart;
 * the servers and their order are the ones the Taggers and the video dialog remember.
 */
export function MetadataServerBatchDialog({ open, entityType, selectedIds, onClose, onQueued }: Props) {
  const queryClient = useQueryClient();
  const { config } = useAppConfig();
  const metadataServers = config?.scraping.metadataServers ?? NO_METADATA_SERVERS;
  // SFW mode hides the adult-oriented performer fields here and always keeps their current values.
  const sfwHiddenFields = useSfwMode() && entityType === "performer" ? SFW_HIDDEN_METADATA_BATCH_FIELDS : NO_FIELDS;
  const batchDefaults = config?.scraping.metadataBatchDefaults;

  const serverChoices = useServerChoices(metadataServers);
  const defaultMinConfidence = config?.scraping.identifyDefaults?.autoApplyMinConfidence ?? 95;
  const [minConfidence, setMinConfidence] = useState<number | undefined>(undefined);
  const [refreshAlreadyTagged, setRefreshAlreadyTagged] = useState(false);
  const [createParentStudios, setCreateParentStudios] = useState(true);
  const [excludeFields, setExcludeFields] = useState<string[]>([]);
  const [error, setError] = useState<string | null>(null);

  // Reset the form whenever the dialog opens or its inputs change while open.
  const [resetKey, setResetKey] = useState({ open: false, metadataServers, entityType, batchDefaults });
  if (
    resetKey.open !== open ||
    resetKey.metadataServers !== metadataServers ||
    resetKey.entityType !== entityType ||
    resetKey.batchDefaults !== batchDefaults
  ) {
    setResetKey({ open, metadataServers, entityType, batchDefaults });
    if (open) {
      const allowedFieldIds = new Set(EXCLUDE_FIELD_OPTIONS[entityType].map((option) => option.id));
      setMinConfidence(undefined);
      setRefreshAlreadyTagged(batchDefaults?.refreshAlreadyTagged ?? false);
      setCreateParentStudios(batchDefaults?.createParentStudios ?? true);
      setExcludeFields((batchDefaults?.excludeFields ?? []).filter((field) => allowedFieldIds.has(field)));
      setError(null);
    }
  }

  const entityCopy = ENTITY_COPY[entityType];
  const fieldOptions = useMemo(
    () => EXCLUDE_FIELD_OPTIONS[entityType].filter((option) => !sfwHiddenFields.includes(option.id)),
    [entityType, sfwHiddenFields],
  );

  const mutation = useMutation({
    meta: { suppressGlobalError: true },
    mutationFn: async () => {
      if (serverChoices.endpoints.length === 0) {
        throw new Error("Switch on at least one metadata server to research from.");
      }

      if (selectedIds.length === 0) {
        throw new Error(`Select at least one ${entityCopy.singular}.`);
      }

      const keptFields = [...new Set([...excludeFields, ...sfwHiddenFields])];
      const request = {
        sources: serverChoices.endpoints,
        minConfidence,
        ids: selectedIds,
        refreshAlreadyTagged,
        excludeFields: keptFields.length > 0 ? keptFields : undefined,
      };

      switch (entityType) {
        case "performer":
          return performers.researchRun(request);
        case "studio":
          return studios.researchRun({ ...request, createParentStudios });
        case "tag":
          return tags.researchRun(request);
      }
    },
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["jobs"] });
      onQueued?.();
      onClose();
    },
    onError: (mutationError: Error) => {
      setError(mutationError.message || "The Research run could not be queued.");
    },
  });

  if (!open) {
    return null;
  }

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/70 p-4">
      <DialogPanel
        label="Research metadata"
        onClose={onClose}
        className="flex max-h-[85vh] w-full max-w-2xl flex-col overflow-hidden rounded-2xl border border-border bg-surface shadow-2xl"
      >
        <div className="flex items-start justify-between border-b border-border px-5 py-4">
          <div>
            <h2 className="flex items-center gap-2 text-lg font-bold text-foreground">
              <Search className="h-5 w-5 text-accent" />
              Research
            </h2>
            <p className="mt-0.5 text-xs text-secondary">
              Finds and applies metadata for {selectedIds.length}{" "}
              {selectedIds.length === 1 ? entityCopy.singular : entityCopy.plural}
            </p>
          </div>
          <button onClick={onClose} className="text-muted hover:text-foreground" aria-label="Close">
            <X className="h-5 w-5" />
          </button>
        </div>

        <div className="flex-1 space-y-5 overflow-y-auto px-5 py-4">
          <div className="space-y-2">
            <h3 className="text-sm font-medium text-foreground">Metadata servers (in order of preference)</h3>
            {metadataServers.length === 0 ? (
              <div className="rounded-xl border border-dashed border-border bg-card/50 px-4 py-5 text-sm text-muted">
                No metadata servers are configured. Add one in Settings &gt; Metadata Providers.
              </div>
            ) : (
              <SourceOrderList sources={serverChoices.choices} onChange={serverChoices.save} />
            )}
            {metadataServers.length > 0 && serverChoices.endpoints.length === 0 && (
              <p className="text-xs text-muted">Select the servers to research from.</p>
            )}
          </div>

          <div className="space-y-2">
            <label className="flex items-center gap-3 text-sm text-foreground">
              <span className="font-medium">Apply matches that are at least</span>
              <input
                type="number"
                aria-label="Minimum confidence to apply (percent)"
                min={0}
                max={100}
                value={minConfidence ?? defaultMinConfidence}
                onChange={(event) => {
                  const next =
                    event.target.value === "" ? undefined : Math.min(100, Math.max(0, Number(event.target.value)));
                  setMinConfidence(next === defaultMinConfidence ? undefined : next);
                }}
                className="themed-number-input w-20 rounded-lg border border-border bg-card px-2 py-1 text-sm text-foreground focus:border-accent focus:outline-none"
              />
              <span className="text-secondary">% sure</span>
            </label>
            <p className="text-xs text-muted">
              Less certain matches are not applied. To see what a run would apply before starting one, open the Tagger
              on the same {entityCopy.plural} and use Search all: it finds the same candidates and shows the same
              confidence, with the evidence for each.
            </p>
          </div>

          <div className="space-y-2">
            <label className="flex items-center gap-2 text-sm text-secondary">
              <input
                type="checkbox"
                checked={refreshAlreadyTagged}
                onChange={(event) => setRefreshAlreadyTagged(event.target.checked)}
                className="h-4 w-4 rounded border-border bg-card text-accent focus:ring-0"
              />
              Refresh {entityCopy.plural} that are already linked to a metadata server
            </label>

            {entityType === "studio" ? (
              <label className="flex items-center gap-2 text-sm text-secondary">
                <input
                  type="checkbox"
                  checked={createParentStudios}
                  onChange={(event) => setCreateParentStudios(event.target.checked)}
                  className="h-4 w-4 rounded border-border bg-card text-accent focus:ring-0"
                />
                Create missing parent studios from the source hierarchy
              </label>
            ) : null}
          </div>

          <div className="space-y-2">
            <label className="block text-sm font-medium text-foreground">Keep current fields</label>
            <div className="grid gap-2 sm:grid-cols-2 lg:grid-cols-3">
              {fieldOptions.map((option) => {
                const selected = excludeFields.includes(option.id);
                return (
                  <label
                    key={option.id}
                    className="flex items-center gap-2 rounded-xl border border-border bg-card px-3 py-2 text-sm text-secondary"
                  >
                    <input
                      type="checkbox"
                      checked={selected}
                      onChange={(event) => {
                        setExcludeFields((current) => {
                          if (event.target.checked) {
                            return [...current, option.id];
                          }

                          return current.filter((value) => value !== option.id);
                        });
                      }}
                      className="h-4 w-4 rounded border-border bg-card text-accent focus:ring-0"
                    />
                    {option.label}
                  </label>
                );
              })}
            </div>
          </div>

          {error ? (
            <div className="rounded-xl border border-red-800/60 bg-red-950/30 px-3 py-2 text-sm text-red-300">
              {error}
            </div>
          ) : null}
        </div>

        <div className="flex items-center justify-between border-t border-border px-5 py-4">
          <div className="text-xs text-muted">
            This queues a background job. The {entityCopy.plural} stay editable while it runs.
          </div>
          <div className="flex items-center gap-2">
            <button onClick={onClose} className="rounded-xl px-4 py-2 text-sm text-secondary hover:text-foreground">
              Cancel
            </button>
            <button
              {...dialogConfirmProps}
              onClick={() => {
                setError(null);
                mutation.mutate();
              }}
              disabled={mutation.isPending || serverChoices.endpoints.length === 0 || selectedIds.length === 0}
              className="inline-flex items-center gap-2 rounded-xl bg-accent px-4 py-2 text-sm font-medium text-white hover:bg-accent-hover disabled:opacity-60"
            >
              {mutation.isPending ? <Loader2 className="h-4 w-4 animate-spin" /> : <Search className="h-4 w-4" />}
              Research
            </button>
          </div>
        </div>
      </DialogPanel>
    </div>
  );
}
