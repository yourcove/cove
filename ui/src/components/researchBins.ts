import type { CriterionModifier, ResearchBin } from "../api/types";

export interface ResearchBinDefinition {
  id: string;
  label: string;
  title: string;
  outcome: string;
  /** Whole percent, as a row shows it. Only for the results that wait for a person. */
  from?: number;
  to?: number;
  /** The person has something to decide here, best first. */
  review?: boolean;
}

/** Every stored result is in exactly one of these, and so is every item without one. */
export const RESEARCH_BINS: ResearchBinDefinition[] = [
  {
    id: "would-apply",
    label: "Would apply",
    title: "A run that applied nothing would have applied these",
    outcome: "WouldApply",
    review: true,
  },
  {
    id: "95",
    label: "95% and above",
    title: "Waiting for review. The best match is at least 95% sure",
    outcome: "BelowThreshold",
    from: 95,
    to: 100,
    review: true,
  },
  {
    id: "80",
    label: "80–94%",
    title: "Waiting for review. The best match is 80% to 94% sure",
    outcome: "BelowThreshold",
    from: 80,
    to: 94,
    review: true,
  },
  {
    id: "50",
    label: "50–79%",
    title: "Waiting for review. The best match is 50% to 79% sure",
    outcome: "BelowThreshold",
    from: 50,
    to: 79,
    review: true,
  },
  {
    id: "0",
    label: "Under 50%",
    title: "Waiting for review. The best match is more likely wrong than right",
    outcome: "BelowThreshold",
    from: 0,
    to: 49,
    review: true,
  },
  {
    id: "link",
    label: "Link in question",
    title: "Research doubts a link these already have",
    outcome: "LinkQuestioned",
  },
  {
    id: "none",
    label: "No candidates",
    title: "No server had a match, or you ruled every match out",
    outcome: "NoCandidates",
  },
  { id: "failed", label: "Failed", title: "Research could not finish these", outcome: "Failed" },
  { id: "applied", label: "Applied", title: "A match was applied", outcome: "Applied" },
  {
    id: "unstored",
    label: "No stored result",
    title: "No run has stored a result for these",
    outcome: "NoStoredResult",
  },
];

export function binCount(bin: ResearchBinDefinition, bins: ResearchBin[] | undefined): number {
  return (
    bins?.find((entry) => entry.outcome === bin.outcome && (entry.fromPercent ?? undefined) === bin.from)?.count ?? 0
  );
}

type Criterion = { value?: unknown; value2?: unknown; modifier?: CriterionModifier } | undefined;

/** The bin the page's own filter amounts to, so a filter set by hand or from the address shows here too. */
export function activeResearchBin(objectFilter: Record<string, unknown>): ResearchBinDefinition | undefined {
  const outcome = objectFilter.researchOutcomeCriterion as Criterion;
  const confidence = objectFilter.researchConfidenceCriterion as Criterion;
  if (!outcome || (outcome.modifier && outcome.modifier !== "EQUALS")) return undefined;
  return RESEARCH_BINS.find(
    (bin) =>
      bin.outcome === outcome.value &&
      (bin.from == null
        ? !confidence
        : confidence?.modifier === "BETWEEN" &&
          Number(confidence.value) === bin.from &&
          Number(confidence.value2) === bin.to),
  );
}

/** The page's filter with its research criteria set to one bin, or taken off. Every other criterion stays. */
export function withResearchBin(objectFilter: Record<string, unknown>, bin: ResearchBinDefinition | undefined) {
  const { researchOutcomeCriterion: _outcome, researchConfidenceCriterion: _confidence, ...rest } = objectFilter;
  if (!bin) return rest;
  return {
    ...rest,
    researchOutcomeCriterion: { value: bin.outcome, modifier: "EQUALS" },
    ...(bin.from == null
      ? {}
      : { researchConfidenceCriterion: { value: bin.from, value2: bin.to, modifier: "BETWEEN" } }),
  };
}

/** The bin to look at next: the surest one that waits for a person, other than the one just worked through. */
export function nextReviewBin(bins: ResearchBin[] | undefined, current?: ResearchBinDefinition) {
  return RESEARCH_BINS.find((bin) => bin.review && bin.id !== current?.id && binCount(bin, bins) > 0);
}
