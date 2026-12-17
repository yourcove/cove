import { useCallback, useRef, useState } from "react";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { tags } from "../api/client";
import type { MetadataServer, MetadataServerTagImportRequest, MetadataServerTagMatch, Tag } from "../api/types";
import { useAppConfig } from "../state/AppConfigContext";
import {
  DEFAULT_TAGGER_DENYLIST,
  RemoteRefreshButtons,
  TaggerSettingsPanel,
  TaggerToolbar,
  cleanTaggerQueryString,
} from "./TaggerShared";
import {
  ALL_METADATA_SERVERS,
  ApplyAllNotice,
  ConfidenceBadge,
  ServerOrderMenu,
  UnlikelyMatchesToggle,
  alsoOnLabel,
  applyAllCandidate,
  hiddenBelowConfidence,
  isUnlikelyMatch,
  runWithConcurrency,
  sourceErrorsWarning,
  useApplyAll,
  useApplyMinConfidence,
  useServerChoices,
} from "./EntityResearchShared";
import { AlertCircle, Check, CloudUpload, Loader2, Search, Tag as TagIcon } from "lucide-react";
import { toggleOptionsFromEvent, withOrderedToggle, type MultiSelectToggleOptions } from "../hooks/useMultiSelect";
import { LoadedImage } from "./LoadedImage";

interface TagTaggerProps {
  tags: Tag[];
  selectedIds?: Set<number>;
  selecting?: boolean;
  onSelect?: (tagId: number, options?: MultiSelectToggleOptions) => void;
  mode?: "bulk" | "detail";
}

interface TaggerConfig {
  selectedEndpoint: string;
  showTagged: boolean;
  denylist: string[];
}

interface TagSearchState {
  loading: boolean;
  results?: MetadataServerTagMatch[];
  error?: string;
  selectedIndex?: number;
  saved?: boolean;
  warning?: string;
  /** Servers the search could not ask, so an incomplete result is not read as a complete one. */
  searchWarning?: string;
}

const CONCURRENCY_LIMIT = 5;
const TAG_TAGGER_CONFIG_KEY = "cove.tagTaggerConfig";

function loadTagTaggerConfig(): TaggerConfig {
  const fallback: TaggerConfig = {
    selectedEndpoint: ALL_METADATA_SERVERS,
    showTagged: true,
    denylist: [...DEFAULT_TAGGER_DENYLIST],
  };
  try {
    const raw = window.localStorage.getItem(TAG_TAGGER_CONFIG_KEY);
    return raw ? { ...fallback, ...(JSON.parse(raw) as Partial<TaggerConfig>) } : fallback;
  } catch {
    return fallback;
  }
}

/** Applies a server's record to the tag, with the same tag's records on the other servers. */
function importTagMatch(tag: Tag, result: MetadataServerTagMatch) {
  const request: MetadataServerTagImportRequest = {
    endpoint: result.endpoint,
    tagId: result.id,
    alsoOn: result.alsoOn,
  };
  return tags.importFromMetadataServer(tag.id, request);
}

export function TagTagger({ tags: tagList, selectedIds, selecting = false, onSelect, mode = "bulk" }: TagTaggerProps) {
  const { config } = useAppConfig();
  const metadataServers = config?.scraping?.metadataServers ?? [];
  const queryClient = useQueryClient();
  const [taggerConfig, _setTaggerConfig] = useState<TaggerConfig>(loadTagTaggerConfig);
  const setTaggerConfig = useCallback((updater: (current: TaggerConfig) => TaggerConfig) => {
    _setTaggerConfig((current) => {
      const next = updater(current);
      try {
        window.localStorage.setItem(TAG_TAGGER_CONFIG_KEY, JSON.stringify(next));
      } catch {
        // The choice still holds for this visit.
      }
      return next;
    });
  }, []);
  const serverChoices = useServerChoices(metadataServers);
  // A remembered server that is no longer configured falls back to asking them all.
  const selectedEndpoint = metadataServers.some((server) => server.endpoint === taggerConfig.selectedEndpoint)
    ? taggerConfig.selectedEndpoint
    : ALL_METADATA_SERVERS;
  const allServers = selectedEndpoint === ALL_METADATA_SERVERS;
  const [applyMinConfidence, setApplyMinConfidence] = useApplyMinConfidence();
  // For this visit only: a list that opens already narrowed would look as if rows were missing.
  const [onlyConfident, setOnlyConfident] = useState(false);
  const [searchStates, setSearchStates] = useState<Record<number, TagSearchState>>({});
  const [queryOverrides, setQueryOverrides] = useState<Record<number, string>>({});
  const [batchSearching, setBatchSearching] = useState(false);
  const [showSettings, setShowSettings] = useState(false);
  const abortRef = useRef<AbortController | null>(null);

  const updateSearchState = useCallback((tagId: number, update: Partial<TagSearchState>) => {
    setSearchStates((prev) => ({ ...prev, [tagId]: { ...prev[tagId], ...update } }));
  }, []);

  const searchTag = useCallback(
    async (tag: Tag) => {
      const defaultQuery = cleanTaggerQueryString(tag.name, taggerConfig.denylist);
      const query = queryOverrides[tag.id] ?? defaultQuery;
      updateSearchState(tag.id, {
        loading: true,
        error: undefined,
        warning: undefined,
        searchWarning: undefined,
        results: undefined,
        saved: false,
      });
      try {
        const endpoints = allServers ? serverChoices.endpoints : [selectedEndpoint];
        if (endpoints.length === 0) throw new Error("Switch on at least one metadata server to search.");
        // Research as a run would do it: the record the tag is linked to, otherwise its name. Words
        // typed over the name are searched for as they are.
        const preview = await tags.research(tag.id, {
          term: query.trim() && query.trim() !== defaultQuery.trim() ? query.trim() : undefined,
          endpoints,
        });
        updateSearchState(tag.id, {
          loading: false,
          results: preview.candidates,
          selectedIndex: preview.candidates.length > 0 ? 0 : undefined,
          searchWarning: sourceErrorsWarning(preview.sourceErrors),
        });
      } catch (err) {
        updateSearchState(tag.id, { loading: false, error: err instanceof Error ? err.message : "Search failed" });
      }
    },
    [allServers, queryOverrides, selectedEndpoint, serverChoices.endpoints, taggerConfig.denylist, updateSearchState],
  );

  const setMatchRejected = useCallback(async (tagId: number, result: MetadataServerTagMatch, rejected: boolean) => {
    if (rejected) await tags.rejectMatch(tagId, result.endpoint, result.id);
    else await tags.restoreRejectedMatch(tagId, result.endpoint, result.id);
    setSearchStates((prev) => ({
      ...prev,
      [tagId]: {
        ...prev[tagId],
        results: prev[tagId]?.results?.map((candidate) =>
          candidate.endpoint === result.endpoint && candidate.id === result.id ? { ...candidate, rejected } : candidate,
        ),
      },
    }));
  }, []);

  // The rows on the list before any narrowing by confidence. Search all and Apply all act on these and
  // no others. Detail mode was opened for this specific tag, so it always shows it (the bulk "hide
  // tagged" convenience filter would otherwise leave the dialog empty).
  const listedTags =
    mode === "detail" || taggerConfig.showTagged ? tagList : tagList.filter((tag) => !searchStates[tag.id]?.saved);
  const applyAllTargets = listedTags.filter((tag) => applyAllCandidate(searchStates[tag.id], applyMinConfidence));
  const applyAll = useApplyAll(
    useCallback(
      async (tag: Tag) => {
        const result = applyAllCandidate(searchStates[tag.id], applyMinConfidence);
        if (!result) return;
        try {
          const imported = await importTagMatch(tag, result);
          updateSearchState(tag.id, {
            saved: true,
            error: undefined,
            warning: imported.importWarnings?.length ? imported.importWarnings.join(" ") : undefined,
          });
          void queryClient.invalidateQueries({ queryKey: ["tags"] });
        } catch (err) {
          const message = err instanceof Error ? err.message : "The import failed.";
          updateSearchState(tag.id, { error: message });
          throw new Error(`${tag.name}: ${message}`);
        }
      },
      [applyMinConfidence, queryClient, searchStates, updateSearchState],
    ),
  );

  const searchAll = useCallback(async () => {
    setBatchSearching(true);
    const controller = new AbortController();
    abortRef.current = controller;
    const toSearch = listedTags.filter((tag) => !searchStates[tag.id]?.saved);
    await runWithConcurrency(toSearch, (tag) => searchTag(tag), CONCURRENCY_LIMIT, controller.signal);
    setBatchSearching(false);
    abortRef.current = null;
  }, [listedTags, searchStates, searchTag]);

  const cancelBatchSearch = useCallback(() => {
    abortRef.current?.abort();
    setBatchSearching(false);
  }, []);

  if (metadataServers.length === 0) {
    return (
      <div className="px-4 py-12 text-center">
        <AlertCircle className="w-12 h-12 mx-auto mb-3 text-muted opacity-50" />
        <p className="text-secondary text-lg">No Metadata Server Sources Configured</p>
        <p className="text-muted text-sm mt-1">
          Add a metadata server endpoint in Settings &gt; Metadata Providers to use the tagger.
        </p>
      </div>
    );
  }

  const visibleTags =
    mode === "detail" || !onlyConfident
      ? listedTags
      : listedTags.filter((tag) => !hiddenBelowConfidence(searchStates[tag.id], applyMinConfidence));
  const visibleTagIds = visibleTags.map((tag) => tag.id);

  return (
    <div className="space-y-0">
      <TaggerToolbar
        sources={[
          { value: ALL_METADATA_SERVERS, label: "All metadata servers" },
          ...metadataServers.map((server) => ({ value: server.endpoint, label: server.name || server.endpoint })),
        ]}
        selectedSource={selectedEndpoint}
        sourceExtras={
          allServers ? (
            <ServerOrderMenu
              record="tag"
              choices={serverChoices.choices}
              onChange={(next) => {
                serverChoices.save(next);
                // Results from the previous servers and order describe a search that is no longer the one made.
                setSearchStates({});
                applyAll.clearNotice();
              }}
            />
          ) : undefined
        }
        onSourceChange={(value) => {
          setTaggerConfig((current) => ({ ...current, selectedEndpoint: value }));
          setSearchStates({});
          setQueryOverrides({});
          applyAll.clearNotice();
        }}
        itemNoun="tag"
        applyAll={
          mode === "bulk"
            ? {
                onApply: () => void applyAll.apply(applyAllTargets),
                onCancel: applyAll.cancel,
                busy: applyAll.busy,
                count: applyAllTargets.length,
                minConfidence: {
                  value: applyMinConfidence,
                  onChange: setApplyMinConfidence,
                  onlyThese: {
                    value: onlyConfident,
                    onChange: setOnlyConfident,
                    hidden: listedTags.length - visibleTags.length,
                  },
                },
              }
            : undefined
        }
        showToggle={
          mode === "bulk"
            ? {
                value: taggerConfig.showTagged,
                onChange: (value) => setTaggerConfig((current) => ({ ...current, showTagged: value })),
                enabledLabel: "Hide Saved",
                disabledLabel: "Show Saved",
              }
            : undefined
        }
        batchSearching={batchSearching}
        onCancelBatch={cancelBatchSearch}
        onRunAll={searchAll}
        runAllLabel="Search all"
        showRunAll={mode === "bulk"}
        countLabel={`${visibleTags.length} tag${visibleTags.length !== 1 ? "s" : ""}`}
        settingsOpen={showSettings}
        onToggleSettings={() => setShowSettings((current) => !current)}
      />
      {showSettings && (
        <TaggerSettingsPanel
          denylist={taggerConfig.denylist}
          onDenylistChange={(items) => setTaggerConfig((current) => ({ ...current, denylist: items }))}
        />
      )}
      <ApplyAllNotice notice={applyAll.notice} onDismiss={applyAll.clearNotice} />

      <div className="divide-y divide-border">
        {visibleTags.map((tag) => (
          <TagTaggerRow
            key={tag.id}
            tag={tag}
            state={searchStates[tag.id]}
            query={queryOverrides[tag.id] ?? cleanTaggerQueryString(tag.name, taggerConfig.denylist)}
            onQueryChange={(query) => setQueryOverrides((prev) => ({ ...prev, [tag.id]: query }))}
            onSearch={() => searchTag(tag)}
            onUpdateState={(update) => updateSearchState(tag.id, update)}
            endpoint={allServers ? "" : selectedEndpoint}
            metadataServers={metadataServers}
            minConfidence={applyMinConfidence / 100}
            onSetRejected={(result, rejected) => setMatchRejected(tag.id, result, rejected)}
            locked={applyAll.busy}
            detailMode={mode === "detail"}
            selected={selectedIds?.has(tag.id) ?? false}
            selecting={selecting}
            onSelect={onSelect ? withOrderedToggle(onSelect, visibleTagIds) : undefined}
          />
        ))}
      </div>
    </div>
  );
}

function TagTaggerRow({
  tag,
  state,
  query,
  onQueryChange,
  onSearch,
  onUpdateState,
  endpoint,
  metadataServers,
  minConfidence,
  onSetRejected,
  locked = false,
  detailMode = false,
  selected,
  selecting,
  onSelect,
}: {
  tag: Tag;
  state?: TagSearchState;
  query: string;
  onQueryChange: (query: string) => void;
  onSearch: () => void;
  onUpdateState: (update: Partial<TagSearchState>) => void;
  /** The one server chosen as the source; empty when every server is asked. */
  endpoint: string;
  metadataServers: MetadataServer[];
  /** 0 to 1: the confidence at which Apply all applies a row. */
  minConfidence: number;
  onSetRejected: (result: MetadataServerTagMatch, rejected: boolean) => Promise<void>;
  /** Apply all is applying rows: this row's Save waits for it. */
  locked?: boolean;
  detailMode?: boolean;
  selected: boolean;
  selecting: boolean;
  onSelect?: (tagId: number, options?: MultiSelectToggleOptions) => void;
}) {
  const [refreshBusyEndpoint, setRefreshBusyEndpoint] = useState<string | null>(null);
  const [showUnlikely, setShowUnlikely] = useState(false);

  const refreshFromRemote = useCallback(
    async (refreshEndpoint: string, remoteId: string) => {
      setRefreshBusyEndpoint(refreshEndpoint);
      onUpdateState({
        loading: true,
        error: undefined,
        warning: undefined,
        searchWarning: undefined,
        results: undefined,
        saved: false,
      });
      try {
        const results = await tags.findMetadataServerByIds({ endpoint: refreshEndpoint, ids: [remoteId] });
        onUpdateState({
          loading: false,
          results,
          selectedIndex: results.length > 0 ? 0 : undefined,
          error: results.length === 0 ? "No metadata-server entry found for this remote id." : undefined,
        });
      } catch (err) {
        onUpdateState({ loading: false, error: err instanceof Error ? err.message : "Refresh failed" });
      } finally {
        setRefreshBusyEndpoint(null);
      }
    },
    [onUpdateState],
  );

  const importMut = useMutation({
    mutationFn: () => {
      const selectedResult = state?.results?.[state.selectedIndex ?? 0];
      if (!selectedResult) throw new Error("No result selected");
      return importTagMatch(tag, selectedResult);
    },
    onSuccess: (result) =>
      onUpdateState({
        saved: true,
        warning:
          result.importWarnings && result.importWarnings.length > 0 ? result.importWarnings.join(" ") : undefined,
      }),
  });

  const submitDraftMut = useMutation<{ draftId: string | null }, Error>({
    meta: { suppressGlobalError: true },
    mutationFn: () => {
      if (!endpoint) throw new Error("Choose one metadata server as the source to submit a draft to it.");
      return tags.submitMetadataServerDraft(tag.id, endpoint);
    },
  });

  return (
    <div className={`px-4 py-3 ${selected ? "bg-accent/5" : ""}`}>
      <div className="flex gap-4">
        {onSelect && (
          <button
            type="button"
            onClick={(event) => onSelect(tag.id, toggleOptionsFromEvent(event))}
            className={`mt-1 flex h-5 w-5 shrink-0 items-center justify-center rounded border text-[10px] ${selected ? "border-accent bg-accent text-white" : selecting ? "border-accent/60 text-accent" : "border-border text-transparent hover:border-accent hover:text-accent"}`}
            aria-label={selected ? "Deselect tag" : "Select tag"}
            title={selected ? "Deselect" : "Select"}
          >
            <Check className="h-3 w-3" />
          </button>
        )}
        <div className="flex-shrink-0 w-24">
          <div className="relative aspect-video bg-card rounded overflow-hidden flex items-center justify-center">
            {tag.imagePath ? (
              <LoadedImage src={tag.imagePath} alt="" className="w-full h-full object-cover" loading="lazy" />
            ) : (
              <TagIcon className="w-8 h-8 text-muted" />
            )}
          </div>
          <p className="text-xs text-foreground mt-1 truncate font-medium">{tag.name}</p>
          {tag.tagGroupName && <p className="text-[10px] text-muted truncate">{tag.tagGroupName}</p>}
        </div>
        <div className="flex-1 min-w-0">
          {detailMode && (
            <RemoteRefreshButtons
              remoteIds={(tag as { remoteIds?: { endpoint: string; remoteId: string }[] }).remoteIds}
              servers={metadataServers}
              busyEndpoint={refreshBusyEndpoint}
              onRefresh={refreshFromRemote}
            />
          )}
          <div className="flex gap-2 mb-2">
            <input
              type="text"
              value={query}
              onChange={(event) => onQueryChange(event.target.value)}
              onKeyDown={(event) => event.key === "Enter" && onSearch()}
              placeholder="Search query..."
              className="flex-1 min-w-0 bg-input border border-border rounded px-3 py-1.5 text-xs text-foreground focus:outline-none focus:border-accent"
            />
            <button
              onClick={onSearch}
              disabled={state?.loading}
              aria-label="Search"
              className="flex shrink-0 items-center gap-1.5 px-3 py-1.5 rounded text-xs font-medium bg-accent text-white hover:bg-accent-hover disabled:opacity-60"
            >
              {state?.loading ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : <Search className="w-3.5 h-3.5" />}
              <span className="hidden sm:inline">Search</span>
            </button>
            <button
              onClick={() => submitDraftMut.mutate()}
              disabled={submitDraftMut.isPending}
              className="flex shrink-0 items-center gap-1 px-2 py-1.5 rounded text-xs bg-surface border border-border text-muted hover:text-foreground disabled:opacity-60"
              title="Submit this tag as a draft entry to the metadata server"
            >
              {submitDraftMut.isPending ? (
                <Loader2 className="w-3.5 h-3.5 animate-spin" />
              ) : (
                <CloudUpload className="w-3.5 h-3.5" />
              )}
            </button>
          </div>

          {submitDraftMut.isError && (
            <p className="text-xs text-red-400 mb-2">
              <AlertCircle className="w-3 h-3 inline mr-1" />
              {submitDraftMut.error.message}
            </p>
          )}
          {submitDraftMut.isSuccess && (
            <p className="text-xs text-green-400 mb-2">
              <Check className="w-3 h-3 inline mr-1" />
              Tag draft submitted{submitDraftMut.data.draftId ? ` (${submitDraftMut.data.draftId})` : ""}.
            </p>
          )}

          {state?.error && (
            <p className="text-xs text-red-400 mb-2">
              <AlertCircle className="w-3 h-3 inline mr-1" />
              {state.error}
            </p>
          )}
          {state?.warning && (
            <p className="text-xs text-amber-300 mb-2">
              <AlertCircle className="w-3 h-3 inline mr-1" />
              Saved with warnings: {state.warning}
            </p>
          )}
          {state?.searchWarning && (
            <p className="text-xs text-amber-300 mb-2">
              <AlertCircle className="w-3 h-3 inline mr-1" />
              {state.searchWarning}
            </p>
          )}
          {state?.results && state.results.length === 0 && <p className="text-xs text-muted">No matches found.</p>}
          {state?.results && state.results.length > 0 && (
            <div className="flex flex-col gap-1">
              {state.results.map((result, index) =>
                showUnlikely || !isUnlikelyMatch(result) ? (
                  <TagResultRow
                    key={`${result.endpoint}-${result.id}`}
                    result={result}
                    isSelected={index === (state.selectedIndex ?? 0)}
                    onClick={() => {
                      if (!locked) onUpdateState({ selectedIndex: index });
                    }}
                    onSave={index === (state.selectedIndex ?? 0) && !locked ? () => importMut.mutate() : undefined}
                    saving={index === (state.selectedIndex ?? 0) ? importMut.isPending : false}
                    saved={state.saved}
                    minConfidence={minConfidence}
                    onSetRejected={(rejected) => onSetRejected(result, rejected)}
                  />
                ) : null,
              )}
              <UnlikelyMatchesToggle
                count={state.results.filter(isUnlikelyMatch).length}
                shown={showUnlikely}
                onToggle={() => setShowUnlikely((value) => !value)}
              />
            </div>
          )}
          {state?.saved && (
            <div className="flex items-center gap-1 mt-2 text-xs text-green-400">
              <Check className="w-3.5 h-3.5" />
              Saved successfully
            </div>
          )}
        </div>
      </div>
    </div>
  );
}

function TagResultRow({
  result,
  isSelected,
  onClick,
  onSave,
  saving,
  saved,
  minConfidence,
  onSetRejected,
}: {
  result: MetadataServerTagMatch;
  isSelected: boolean;
  onClick: () => void;
  onSave?: () => void;
  saving?: boolean;
  saved?: boolean;
  minConfidence: number;
  onSetRejected: (rejected: boolean) => Promise<void>;
}) {
  const alsoOn = alsoOnLabel(result);
  return (
    <div
      onClick={onClick}
      className={`rounded border cursor-pointer transition-colors ${isSelected ? "border-accent bg-card" : "border-border bg-surface hover:border-accent/50"}`}
    >
      <div className="flex items-center gap-3 p-2">
        <TagIcon className="h-4 w-4 text-muted flex-shrink-0" />
        <div className="flex-1 min-w-0">
          <p className="text-xs font-medium text-foreground truncate">{result.name}</p>
          <div className="flex items-center gap-2 text-[10px] text-muted">
            {result.metadataServerName && <span className="shrink-0">{result.metadataServerName}</span>}
            {alsoOn && <span className="shrink-0">{alsoOn}</span>}
            {result.description && <span className="truncate">{result.description}</span>}
            {result.aliases.length > 0 && <span className="shrink-0">{result.aliases.length} alias(es)</span>}
          </div>
          {/* A result fetched by its id (a refresh) is not a guess, so it carries no confidence. */}
          {result.confidence != null && (
            <ConfidenceBadge
              result={result}
              subject="tag"
              minConfidence={minConfidence}
              onSetRejected={onSetRejected}
            />
          )}
        </div>
      </div>
      {isSelected && !saved && (
        <div className="border-t border-border p-3">
          {result.description && <p className="text-xs text-secondary mb-2 line-clamp-3">{result.description}</p>}
          {result.aliases.length > 0 && <FieldRow label="Aliases" value={result.aliases.join(", ")} />}
          {onSave && !saved && (
            <div className="flex justify-end mt-3">
              <button
                onClick={(event) => {
                  event.stopPropagation();
                  onSave();
                }}
                disabled={saving}
                className="flex items-center gap-1.5 px-4 py-1.5 rounded text-xs font-medium bg-green-600 text-white hover:bg-green-500 disabled:opacity-60"
              >
                {saving ? <Loader2 className="w-3.5 h-3.5 animate-spin" /> : <Check className="w-3.5 h-3.5" />}
                Save
              </button>
            </div>
          )}
        </div>
      )}
    </div>
  );
}

function FieldRow({ label, value }: { label: string; value: string }) {
  return (
    <div className="flex gap-2 text-xs">
      <span className="text-muted w-24 flex-shrink-0 text-right">{label}:</span>
      <span className="text-foreground truncate">{value}</span>
    </div>
  );
}
