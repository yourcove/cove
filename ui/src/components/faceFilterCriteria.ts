import type { CriterionModifier } from "../api/types";
import { getRelatedCriteria } from "./filterCriteriaCatalogs";
import type { CriterionDefinition } from "./filterCriteriaTypes";

/** Path modifiers the faces API evaluates; IS_NULL/NOT_NULL have no meaning for a face's appearances. */
export const FACE_PATH_MODIFIERS: CriterionModifier[] = [
  "UNDER_PATH",
  "NOT_UNDER_PATH",
  "INCLUDES",
  "EXCLUDES",
  "MATCHES_REGEX",
  "NOT_MATCHES_REGEX",
];

/**
 * Faces have no file of their own: this matches the files of the videos and images a face appears in, so
 * "under D:\Videos\Jane" lists every face seen in Jane's folder.
 */
export const FACE_PATH_CRITERION: CriterionDefinition = {
  id: "path",
  label: "Path",
  type: "path",
  filterKey: "pathCriterion",
  modifiers: FACE_PATH_MODIFIERS,
};

/**
 * A face stands for at most one performer: the one it is linked to, or for an unlinked face its top
 * suggestion. The nested performer filter matches that performer, so the Linked criterion picks which.
 */
export const FACE_PERFORMER_FILTER_CRITERION: CriterionDefinition = {
  id: "relatedPerformers",
  label: "Related Performers",
  type: "related",
  entityType: "performers",
  filterKey: "performerFilterCriterion",
  category: "related",
  relatedCriteria: () => getRelatedCriteria("performers"),
  relatedResultLabel: "faces",
  searchTerms: ["linked", "suggestion", "suggested", "gender", "favorite"],
};
