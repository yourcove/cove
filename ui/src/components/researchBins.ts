import type { ResearchBin } from "../api/types";

/** A range of how sure the best match is, in whole percent as a row shows it. */
export interface ResearchRange {
  label: string;
  title: string;
  from: number;
  to: number;
}

export interface ResearchOutcome {
  label: string;
  title: string;
  outcome: string;
}

/** Surest first. They leave no gap and do not overlap. */
export const RESEARCH_RANGES: ResearchRange[] = [
  { label: "95% and above", title: "The best match is at least 95% sure", from: 95, to: 100 },
  { label: "80–94%", title: "The best match is 80% to 94% sure", from: 80, to: 94 },
  { label: "50–79%", title: "The best match is 50% to 79% sure", from: 50, to: 79 },
  { label: "Under 50%", title: "The best match is more likely wrong than right", from: 0, to: 49 },
];

export const RESEARCH_OUTCOMES: ResearchOutcome[] = [
  { label: "Would apply", title: "A run that applied nothing would have applied these", outcome: "WouldApply" },
  {
    label: "Not sure enough",
    title: "Research found matches, but none was sure enough, or they point at different scenes",
    outcome: "BelowThreshold",
  },
  { label: "Link in question", title: "Research doubts a link these already have", outcome: "LinkQuestioned" },
  {
    label: "No candidates",
    title: "No server had a match, or you ruled every match out",
    outcome: "NoCandidates",
  },
  { label: "Failed", title: "Research could not finish these", outcome: "Failed" },
  { label: "Applied", title: "A match was applied", outcome: "Applied" },
  { label: "No stored result", title: "No run has stored a result for these", outcome: "NoStoredResult" },
];

/** What a person has to decide on; the same outcomes as the server's waiting filter. */
export const WAITING_OUTCOMES = ["WouldApply", "BelowThreshold"];

export interface ResearchFilter {
  waiting: boolean;
  range?: ResearchRange;
  outcome?: ResearchOutcome;
}

type ObjectFilter = Record<string, unknown>;
type Criterion = { value?: unknown; value2?: unknown; modifier?: string } | undefined;

/** How many items have this kind of result. */
export function researchCount(
  bins: ResearchBin[] | undefined,
  { waiting = false, range, outcome }: Partial<ResearchFilter>,
): number {
  return (bins ?? [])
    .filter(
      (bin) =>
        (!waiting || WAITING_OUTCOMES.includes(bin.outcome)) &&
        (!range || bin.fromPercent === range.from) &&
        (!outcome || bin.outcome === outcome.outcome),
    )
    .reduce((sum, bin) => sum + bin.count, 0);
}

/** What the page's own filter says about research, so one set by hand or from the address shows here too. */
export function readResearchFilter(objectFilter: ObjectFilter): ResearchFilter {
  const waiting = objectFilter.researchWaitingCriterion as Criterion;
  const confidence = objectFilter.researchConfidenceCriterion as Criterion;
  const outcome = objectFilter.researchOutcomeCriterion as Criterion;
  return {
    waiting: waiting?.value === true,
    range:
      confidence?.modifier === "BETWEEN"
        ? RESEARCH_RANGES.find(
            (range) => Number(confidence.value) === range.from && Number(confidence.value2) === range.to,
          )
        : undefined,
    outcome:
      outcome && (!outcome.modifier || outcome.modifier === "EQUALS")
        ? RESEARCH_OUTCOMES.find((entry) => entry.outcome === outcome.value)
        : undefined,
  };
}

/** The page's filter with the research criteria named in `changes` set, or taken off. Every other one stays. */
export function withResearchFilter(objectFilter: ObjectFilter, changes: Partial<ResearchFilter>): ObjectFilter {
  const next = { ...objectFilter };
  const set = (key: string, criterion: object | undefined) => {
    if (criterion) next[key] = criterion;
    else delete next[key];
  };
  if ("waiting" in changes) set("researchWaitingCriterion", changes.waiting ? { value: true } : undefined);
  if ("range" in changes)
    set(
      "researchConfidenceCriterion",
      changes.range && { value: changes.range.from, value2: changes.range.to, modifier: "BETWEEN" },
    );
  if ("outcome" in changes)
    set("researchOutcomeCriterion", changes.outcome && { value: changes.outcome.outcome, modifier: "EQUALS" });
  return next;
}

/** The range to review next: the surest with waiting matches of this result, other than the current one. */
export function nextReviewRange(bins: ResearchBin[] | undefined, current?: ResearchRange, outcome?: ResearchOutcome) {
  return RESEARCH_RANGES.find(
    (range) => range !== current && researchCount(bins, { waiting: true, range, outcome }) > 0,
  );
}
