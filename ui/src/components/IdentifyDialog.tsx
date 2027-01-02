import { DialogPanel } from "./DialogPanel";
import { dialogConfirmProps } from "../keyboard/dialog";
import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { metadata, system } from "../api/client";
import type { MetadataServer, ScraperSummary, VideoFilteredQueryRequest } from "../api/types";
import { useAppConfig } from "../state/AppConfigContext";
import { AlertTriangle, X, Loader2, ChevronDown, ChevronUp, Info } from "lucide-react";
import { ResearchIcon } from "./ResearchIcon";
import { SourceOrderList } from "./SourceOrderList";
import { ResearchScopeChoice, useResearchRunScope, type ResearchScope } from "./ResearchRunScope";
import { FieldsToBringInList } from "./FieldsToBringInList";
import {
  FIELDS_TO_BRING_IN,
  sameFieldsToBringIn,
  saveFieldsToBringIn,
  useFieldsToBringIn,
  type FieldsToBringIn,
  type FieldToBringIn,
} from "./fieldsToBringIn";
import {
  PERFORMER_GENDER_OPTIONS,
  buildAllowedGenderKeys,
  isGenderOptionChecked,
  toggleGenderOption,
} from "../utils/performerGenders";
import {
  applySavedSources,
  loadIdentifyPreferences,
  metadataServerSourceEndpoint,
  rememberedSources,
  saveIdentifyPreferences,
  type FieldStrategy,
  type IdentifyPreferences,
  type IdentifySource,
} from "./identifyPreferences";

interface Props {
  open: boolean;
  onClose: () => void;
  videoIds?: number[];
  /** The list the dialog was opened from. With it the run can take the list's videos, not only `videoIds`. */
  list?: VideoFilteredQueryRequest;
  onStarted?: (run: { jobId: string }) => void;
}

// How a ticked field treats a value that the video already has. The cover has no such choice.
const LIST_FIELDS = new Set<FieldToBringIn>(["performers", "tags", "urls"]);

/** What a run sends: an unticked field is left alone, for every source. */
function runFieldStrategies(fields: FieldsToBringIn, existing: Record<string, FieldStrategy>) {
  return Object.fromEntries(
    FIELDS_TO_BRING_IN.filter(({ key }) => key !== "image").map(({ key }) => [
      key,
      !fields[key] ? "ignore" : existing[key] === "overwrite" ? "overwrite" : "merge",
    ]),
  ) as Record<string, FieldStrategy>;
}

const DEFAULT_IDENTIFY_DEFAULTS = {
  createTags: true,
  createPerformers: true,
  createStudios: true,
  markOrganized: false,
  autoApplyMinConfidence: 95,
};

function buildIdentifySources(metadataServers: MetadataServer[], scrapers: ScraperSummary[]): IdentifySource[] {
  const sources: IdentifySource[] = [];
  metadataServers.forEach((box) => {
    sources.push({
      id: `metadata-server:${box.endpoint}`,
      name: box.name || box.endpoint,
      type: "metadata-server",
      enabled: true,
    });
  });
  // URL-capable video scrapers can identify any video that already has a matching URL (no fingerprint
  // needed — the URL is the identity). Fragment/title search needs human review, so it stays in the
  // tagger, not this hands-off flow.
  scrapers
    .filter(
      (scraper) =>
        scraper.entityType.toLowerCase() === "video" &&
        scraper.supportedScrapes.some((kind) => kind.toLowerCase() === "url"),
    )
    .forEach((scraper) => {
      sources.push({
        id: `scraper:${scraper.id}`,
        name: scraper.name,
        type: "scraper",
        enabled: true,
      });
    });
  return sources;
}

// Stable fallbacks, so the reset below only sees a new list when the real data changes.
const NO_METADATA_SERVERS: MetadataServer[] = [];
const NO_SCRAPERS: ScraperSummary[] = [];

export function IdentifyDialog({ open, onClose, videoIds, list, onStarted }: Props) {
  const queryClient = useQueryClient();
  const { config } = useAppConfig();

  const metadataServers = config?.scraping?.metadataServers ?? NO_METADATA_SERVERS;
  const identifyDefaults = config?.scraping?.identifyDefaults ?? DEFAULT_IDENTIFY_DEFAULTS;
  const { data: scrapers = NO_SCRAPERS } = useQuery({
    queryKey: ["scrapers"],
    queryFn: system.listScrapers,
    enabled: open,
  });

  // The last run's choices; re-read on every open so a run from another dialog instance is picked up.
  const [saved, setSaved] = useState<IdentifyPreferences>(loadIdentifyPreferences);
  const [sources, setSources] = useState<IdentifySource[]>(() =>
    applySavedSources(buildIdentifySources(metadataServers, []), saved.sources),
  );

  const selectedCount = videoIds?.length ?? 0;
  const [scope, setScope] = useState<ResearchScope>(selectedCount > 0 || !list ? "selected" : "withoutResult");
  const [includeLinked, setIncludeLinked] = useState(false);
  const [dryRun, setDryRun] = useState(!saved.applyByDefault);
  const run = useResearchRunScope({
    list,
    selectedIds: videoIds,
    scope,
    includeLinked,
    endpoints: sources
      .filter((source) => source.enabled && source.type === "metadata-server")
      .map(metadataServerSourceEndpoint),
    enabled: open,
  });
  // Without a list and without ids the run is for the whole library, which no ids can say.
  const researchesNamedVideos = list != null || videoIds != null;

  const [showOptions, setShowOptions] = useState(false);
  const defaultFields = useFieldsToBringIn();
  const [fields, setFields] = useState(defaultFields);
  const [organizedOverride, setOrganizedOverride] = useState<boolean>();
  const markOrganized = organizedOverride ?? saved.markOrganized ?? identifyDefaults.markOrganized;
  const [minConfidence, setMinConfidence] = useState<number | undefined>(saved.minConfidence);
  const [skipSingleNamePerformers, setSkipSingleNamePerformers] = useState(saved.skipSingleNamePerformers);
  const [createTags, setCreateTags] = useState(saved.createTags ?? identifyDefaults.createTags);
  const [createPerformers, setCreatePerformers] = useState(saved.createPerformers ?? identifyDefaults.createPerformers);
  const [createStudios, setCreateStudios] = useState(saved.createStudios ?? identifyDefaults.createStudios);
  const [fieldStrategies, setFieldStrategies] = useState<Record<string, FieldStrategy>>(() => ({
    ...saved.fieldStrategies,
  }));
  const [performerGenders, setPerformerGenders] = useState<string[]>(() => [...saved.performerGenders]);

  // Reset the sources and options to the last-used ones whenever the dialog opens or its inputs change
  // while open.
  const {
    createTags: defaultCreateTags,
    createPerformers: defaultCreatePerformers,
    createStudios: defaultCreateStudios,
  } = identifyDefaults;
  const [resetKey, setResetKey] = useState({
    open: false,
    metadataServers,
    scrapers,
    defaultCreateTags,
    defaultCreatePerformers,
    defaultCreateStudios,
  });
  if (
    resetKey.open !== open ||
    resetKey.metadataServers !== metadataServers ||
    resetKey.scrapers !== scrapers ||
    resetKey.defaultCreateTags !== defaultCreateTags ||
    resetKey.defaultCreatePerformers !== defaultCreatePerformers ||
    resetKey.defaultCreateStudios !== defaultCreateStudios
  ) {
    setResetKey({
      open,
      metadataServers,
      scrapers,
      defaultCreateTags,
      defaultCreatePerformers,
      defaultCreateStudios,
    });
    if (open) {
      const last = resetKey.open ? saved : loadIdentifyPreferences();
      setSaved(last);
      if (!resetKey.open) setDryRun(!last.applyByDefault);
      setSources(applySavedSources(buildIdentifySources(metadataServers, scrapers), last.sources));
      setMinConfidence(last.minConfidence);
      setSkipSingleNamePerformers(last.skipSingleNamePerformers);
      setCreateTags(last.createTags ?? defaultCreateTags);
      setCreatePerformers(last.createPerformers ?? defaultCreatePerformers);
      setCreateStudios(last.createStudios ?? defaultCreateStudios);
      // Only on opening: a list of scrapers that arrives late must not undo a tick already changed.
      if (!resetKey.open) {
        setFields(defaultFields);
        setOrganizedOverride(undefined);
      }
      setFieldStrategies({ ...last.fieldStrategies });
      setPerformerGenders([...last.performerGenders]);
    }
  }

  // It leaves the scrapers out, so with nothing but scrapers it would only replace results with "No candidates".
  const dryRunAsksNothing =
    dryRun &&
    sources.some((source) => source.enabled) &&
    !sources.some((source) => source.enabled && source.type === "metadata-server");

  const identifyMut = useMutation({
    mutationFn: () => {
      saveIdentifyPreferences({
        sources: rememberedSources(sources, saved.sources),
        markOrganized,
        skipSingleNamePerformers,
        applyByDefault: saved.applyByDefault,
        minConfidence,
        createTags,
        createPerformers,
        createStudios,
        fieldStrategies,
        performerGenders,
      });
      const enabledSources = sources.filter((s) => s.enabled).map((s) => s.name);
      return metadata.identify({
        sources: enabledSources.length > 0 ? enabledSources : undefined,
        videoIds: researchesNamedVideos ? run.videoIds : undefined,
        dryRun: dryRun || undefined,
        setCoverImage: fields.image,
        markOrganized,
        skipSingleNamePerformers,
        minConfidence,
        createTags,
        createPerformers,
        createStudios,
        fieldStrategies: runFieldStrategies(fields, fieldStrategies),
        // Omitted while every option is checked, so a gender outside this list is kept rather than
        // filtered out by an allow-list that only knows the seven the dialog shows.
        performerGenders: buildAllowedGenderKeys(performerGenders) ? performerGenders : undefined,
      });
    },
    onSuccess: (started) => {
      queryClient.invalidateQueries({ queryKey: ["jobs"] });
      onStarted?.(started);
      onClose();
    },
  });

  // The source selection is remembered as soon as it changes, not only when a run starts, so closing the
  // dialog without running keeps it too.
  const updateSources = (next: IdentifySource[]) => {
    setSources(next);
    const remembered = { ...saved, sources: rememberedSources(next, saved.sources) };
    setSaved(remembered);
    saveIdentifyPreferences(remembered);
  };

  const setApplyByDefault = (applyByDefault: boolean) => {
    const remembered = { ...saved, applyByDefault: applyByDefault || undefined };
    setSaved(remembered);
    saveIdentifyPreferences(remembered);
  };

  const setFieldStrategy = (key: string, strategy: FieldStrategy) => {
    setFieldStrategies((current) => ({ ...current, [key]: strategy }));
  };

  const togglePerformerGender = (gender: string) => {
    setPerformerGenders((current) => toggleGenderOption(current, gender, !isGenderOptionChecked(current, gender)));
  };

  const defaultMinConfidence = identifyDefaults.autoApplyMinConfidence ?? 95;
  const shownMinConfidence = minConfidence ?? defaultMinConfidence;

  // Nothing to name while the videos are still counted, or when there are none.
  const startCount = researchesNamedVideos ? run.videoIds.length : undefined;
  const startLabel = [
    dryRun ? "Preview" : "Research",
    startCount == null
      ? "all videos"
      : startCount > 0
        ? `${startCount.toLocaleString()} video${startCount !== 1 ? "s" : ""}`
        : "",
  ]
    .filter(Boolean)
    .join(" ");

  if (!open) return null;

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/70">
      <DialogPanel
        label="Identify"
        onClose={onClose}
        className="bg-surface border border-border rounded-2xl shadow-2xl w-full max-w-2xl max-h-[85vh] overflow-hidden flex flex-col"
      >
        {/* Header */}
        <div className="flex items-center justify-between px-5 py-4 border-b border-border">
          <div>
            <h2 className="text-lg font-bold text-foreground flex items-center gap-2">
              <ResearchIcon className="w-5 h-5 text-accent" />
              Research
            </h2>
            <p className="text-xs text-secondary mt-0.5">
              {list
                ? "Finds metadata for many videos at once"
                : videoIds
                  ? `Finds metadata for ${videoIds.length} video${videoIds.length !== 1 ? "s" : ""}`
                  : "Finds metadata for all videos"}
            </p>
          </div>
          <button onClick={onClose} className="text-muted hover:text-foreground">
            <X className="w-5 h-5" />
          </button>
        </div>

        {/* Body */}
        <div className="flex-1 overflow-y-auto px-5 py-4 space-y-5">
          {list && (
            <ResearchScopeChoice
              scope={scope}
              onScopeChange={setScope}
              selectedCount={selectedCount}
              includeLinked={includeLinked}
              onIncludeLinkedChange={setIncludeLinked}
              run={run}
              noSource={!sources.some((source) => source.enabled)}
            />
          )}

          {/* What to do with the matches, and how sure one must be: above the sources, so it is always in view */}
          <fieldset className="space-y-2">
            <legend className="mb-2 text-sm font-medium text-foreground">What to do with the matches</legend>
            <div className="flex items-center gap-2 text-sm text-secondary">
              <label className="flex items-center gap-2">
                <input
                  type="radio"
                  name="research-action"
                  checked={!dryRun}
                  onChange={() => setDryRun(false)}
                  className="h-4 w-4 border-border bg-card text-accent focus:ring-0"
                />
                Apply matches at
              </label>
              <input
                type="number"
                aria-label="Minimum confidence to apply (percent)"
                min={0}
                max={100}
                value={shownMinConfidence}
                onChange={(e) => {
                  const next = e.target.value === "" ? undefined : Math.min(100, Math.max(0, Number(e.target.value)));
                  setMinConfidence(next === defaultMinConfidence ? undefined : next);
                }}
                className="themed-number-input w-20 rounded-lg border border-border bg-card px-2 py-1 text-sm text-foreground focus:border-accent focus:outline-none"
              />
              <span>% or higher</span>
            </div>
            {!dryRun && (
              <label className="ml-6 flex items-center gap-2 text-xs text-secondary">
                <input
                  type="checkbox"
                  checked={saved.applyByDefault ?? false}
                  onChange={(event) => setApplyByDefault(event.target.checked)}
                  className="h-3.5 w-3.5 rounded border-border bg-card text-accent focus:ring-0"
                />
                Select this choice every time I open Research
              </label>
            )}
            <label className="flex items-center gap-2 text-sm text-secondary">
              <input
                type="radio"
                name="research-action"
                checked={dryRun}
                onChange={() => setDryRun(true)}
                className="h-4 w-4 border-border bg-card text-accent focus:ring-0"
              />
              Don't apply anything, only show what would be applied
            </label>
            {shownMinConfidence < defaultMinConfidence && !dryRun && (
              <p role="status" className="flex items-start gap-1.5 text-xs text-amber-300">
                <AlertTriangle className="mt-0.5 h-3.5 w-3.5 shrink-0" />
                This is lower than your default of {defaultMinConfidence}%. Research applies these matches before you
                see them, and more of them can be wrong.
              </p>
            )}
            <p className="text-xs text-muted">
              {dryRun
                ? `Matches at ${shownMinConfidence}% or higher are marked "Would apply". URL scrapers are not asked.`
                : "Less certain matches are kept for you to review."}{" "}
              Matches that earlier runs found stay, unless this run checks them again.
            </p>
          </fieldset>

          {/* Sources */}
          <div>
            <h3 className="text-sm font-medium text-foreground mb-2">Sources (in order of preference)</h3>
            <SourceOrderList sources={sources} onChange={updateSources} />
            {sources.length > 0 && !sources.some((s) => s.enabled) && (
              <p className="mt-2 text-xs text-muted">Select the sources to research from.</p>
            )}
            {dryRunAsksNothing && (
              <p role="alert" className="mt-2 text-xs text-amber-300">
                A run that applies nothing asks only metadata servers. Select at least one.
              </p>
            )}
            {sources.length === 0 && (
              <div className="text-sm text-muted text-center py-4">
                No sources available. Configure MetadataServer endpoints in Settings &gt; Metadata Providers.
              </div>
            )}
          </div>

          {/* Fields */}
          <div className="space-y-2">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <h3 className="text-sm font-medium text-foreground">Fields to bring in</h3>
              {sameFieldsToBringIn(fields, defaultFields) ? null : (
                <button
                  type="button"
                  onClick={() => saveFieldsToBringIn(fields)}
                  className="text-xs text-accent hover:underline"
                >
                  Save as default
                </button>
              )}
            </div>
            <FieldsToBringInList
              value={fields}
              onChange={setFields}
              renderOption={(key, label) =>
                key === "image" ? null : (
                  <select
                    value={fieldStrategies[key] === "overwrite" ? "overwrite" : "merge"}
                    onChange={(e) => setFieldStrategy(key, e.target.value as FieldStrategy)}
                    aria-label={`${label}: when the video already has a value`}
                    className="rounded border border-border bg-surface px-2 py-1 text-xs text-foreground outline-none focus:border-accent"
                  >
                    <option value="merge">{LIST_FIELDS.has(key) ? "Add to existing" : "Only if empty"}</option>
                    <option value="overwrite">Overwrite</option>
                  </select>
                )
              }
            />
            <p className="text-xs text-muted">
              The ticks start from the list in the Tagger settings. A tick that you change here applies to this run
              only, unless you save it as the default, which changes the Tagger too. Research remembers Overwrite and
              the other choices beside the ticks.
            </p>
          </div>

          {/* Options */}
          <div>
            <button
              onClick={() => setShowOptions(!showOptions)}
              className="flex items-center gap-1.5 text-sm font-medium text-secondary hover:text-foreground"
            >
              {showOptions ? <ChevronUp className="w-4 h-4" /> : <ChevronDown className="w-4 h-4" />}
              Options
            </button>
            {showOptions && (
              <div className="mt-3 space-y-2 pl-1">
                <label className="flex items-center gap-2 text-sm text-secondary">
                  <input
                    type="checkbox"
                    checked={markOrganized}
                    onChange={(e) => setOrganizedOverride(e.target.checked)}
                    className="h-4 w-4 rounded border-border bg-card text-accent focus:ring-0"
                  />
                  Mark researched videos as organized
                </label>
                <label className="flex items-center gap-2 text-sm text-secondary">
                  <input
                    type="checkbox"
                    checked={skipSingleNamePerformers}
                    onChange={(e) => setSkipSingleNamePerformers(e.target.checked)}
                    className="h-4 w-4 rounded border-border bg-card text-accent focus:ring-0"
                  />
                  Skip single-name performers
                </label>

                <div className="border-t border-border my-2 pt-2">
                  <span className="text-xs font-medium text-muted uppercase tracking-wide">Performer Genders</span>
                </div>
                <div className="grid gap-2 sm:grid-cols-2">
                  {PERFORMER_GENDER_OPTIONS.map((gender) => (
                    <label key={gender} className="flex items-center gap-2 text-sm text-secondary">
                      <input
                        type="checkbox"
                        checked={isGenderOptionChecked(performerGenders, gender)}
                        onChange={() => togglePerformerGender(gender)}
                        className="h-4 w-4 rounded border-border bg-card text-accent focus:ring-0"
                      />
                      {gender}
                    </label>
                  ))}
                </div>
                {buildAllowedGenderKeys(performerGenders)?.size === 0 && (
                  <p className="mt-1 text-xs text-muted">
                    With no gender checked, performers are left as they are — none are added, and none are removed.
                  </p>
                )}

                <div className="border-t border-border my-2 pt-2">
                  <span className="text-xs font-medium text-muted uppercase tracking-wide">Entity Creation</span>
                </div>
                <label className="flex items-center gap-2 text-sm text-secondary">
                  <input
                    type="checkbox"
                    checked={createPerformers}
                    onChange={(e) => setCreatePerformers(e.target.checked)}
                    className="h-4 w-4 rounded border-border bg-card text-accent focus:ring-0"
                  />
                  Create new performers
                </label>
                <label className="flex items-center gap-2 text-sm text-secondary">
                  <input
                    type="checkbox"
                    checked={createStudios}
                    onChange={(e) => setCreateStudios(e.target.checked)}
                    className="h-4 w-4 rounded border-border bg-card text-accent focus:ring-0"
                  />
                  Create new studios
                </label>
                <label className="flex items-center gap-2 text-sm text-secondary">
                  <input
                    type="checkbox"
                    checked={createTags}
                    onChange={(e) => setCreateTags(e.target.checked)}
                    className="h-4 w-4 rounded border-border bg-card text-accent focus:ring-0"
                  />
                  Create new tags
                </label>
                <div className="flex items-start gap-2 mt-2 p-2 bg-accent/10 border border-accent/20 rounded-lg">
                  <Info className="w-4 h-4 text-accent mt-0.5 flex-shrink-0" />
                  <div className="text-xs text-secondary space-y-1">
                    <p>
                      A title, code, details, director, date, production date or studio you entered yourself is kept
                      even with Overwrite.
                    </p>
                    <p>
                      Metadata servers are searched by fingerprint, and each candidate gets a confidence from all the
                      evidence: fingerprints, duration, file name, URLs, faces and neighbouring files. When several
                      servers hold the same scene, the order above decides which is preferred. Scraper sources apply
                      only to videos no server matched that already have a URL the scraper recognizes.
                    </p>
                  </div>
                </div>
              </div>
            )}
          </div>
        </div>

        {/* Footer */}
        <div className="flex justify-end gap-2 px-5 py-4 border-t border-border">
          <button
            onClick={onClose}
            className="px-4 py-2 text-sm text-secondary hover:text-foreground transition-colors"
          >
            Cancel
          </button>
          <button
            {...dialogConfirmProps}
            onClick={() => identifyMut.mutate()}
            disabled={
              identifyMut.isPending ||
              sources.filter((s) => s.enabled).length === 0 ||
              dryRunAsksNothing ||
              (researchesNamedVideos && run.videoIds.length === 0)
            }
            className="inline-flex items-center gap-2 px-5 py-2 bg-accent hover:bg-accent-hover text-white rounded-lg font-medium disabled:opacity-50 transition-colors"
          >
            {identifyMut.isPending ? (
              <Loader2 className="w-4 h-4 animate-spin" />
            ) : (
              <ResearchIcon className="w-4 h-4" />
            )}
            {startLabel}
          </button>
        </div>
      </DialogPanel>
    </div>
  );
}
