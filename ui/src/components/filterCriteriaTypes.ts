import type { ListCategory, AffinityHostType, CriterionModifier } from "../api/types";
import type { ReactNode } from "react";
import type { GroupFilterHost } from "../utils/groupFilterSupport";

export type CriterionType =
  | "string"
  | "country"
  | "path"
  | "remoteId"
  | "number"
  | "bool"
  | "date"
  | "timestamp"
  | "duration"
  | "tagDuration"
  | "aiAnalysis"
  | "careerLength"
  | "rating"
  | "resolution"
  | "multiId"
  | "enum"
  | "hash"
  | "related";
export type EntityType =
  | "tags"
  | "tagGroups"
  | "performers"
  | "studios"
  | "groups"
  | "galleries"
  | "videos"
  | "audios"
  | "faces";
/** What a related criterion can point at: a listed entity type, or segments, which have no picker of their own. */
export type RelatedEntityType = EntityType | "segments";
export const MAX_DISTINCT_RELATED_CONDITIONS = 8;

export interface CriterionDefinition<TFilterKey extends string = string> {
  id: string;
  label: string;
  type: CriterionType;
  entityType?: RelatedEntityType;
  filterKey: TFilterKey;
  category?: ListCategory | "related";
  extensionName?: string;
  activityGroup?: string;
  propertyLabel?: string;
  /** Lazily resolves the criteria available inside a related-entity workspace. */
  relatedCriteria?: () => CriterionDefinition[];
  /** Criteria evaluated against the relationship host rather than the related entity itself. */
  relatedContextCriteria?: CriterionDefinition[];
  /** Plural name of the listed items a related criterion filters, such as "segments"; defaults by related entity type. */
  relatedResultLabel?: string;
  /** Enables distinct sibling matching for repeated instances of this related criterion. */
  supportsDistinctSiblingMatches?: boolean;
  customFieldKey?: string;
  customFieldType?: string;
  modifiers?: CriterionModifier[];
  expressionSupported?: boolean;
  /** Modifier used for a new numeric criterion when the editor default is not offered. */
  defaultModifier?: CriterionModifier;
  /** Bounds and granularity for numeric inputs; declaring both bounds enables a slider. */
  min?: number;
  max?: number;
  step?: number;
  hint?: string;
  options?: { value: string; label: string }[];
  /** Names an option value that is not in options yet, such as a filter applied before its options load. */
  formatOptionValue?: (value: string) => string;
  /** Loads the options of an "enum" criterion when the editor opens, for values only the library knows. */
  loadOptions?: { queryKey: readonly unknown[]; load: () => Promise<{ value: string; label: string }[]> };
  multiSelectOptions?: boolean;
  hierarchyToggleLabel?: string;
  /** For a Groups criterion: which items the list matches, so the picker offers only the dynamic groups it can filter by. */
  groupFilterHost?: GroupFilterHost;
  auxiliaryToggleKey?: TFilterKey;
  auxiliaryToggleLabel?: string;
  secondaryFilterKey?: TFilterKey;
  supported?: boolean;
  unsupportedReason?: string;
  /** Extra words the filter search matches besides the label, such as "failed" for AI analysis. */
  searchTerms?: string[];
  /** Which items an "aiAnalysis" criterion filters, selecting the AI run target type. */
  aiTargetType?: "video" | "image";
  /** Permission needed to add this criterion; without it the criterion is hidden unless already active. */
  requiredPermission?: string;
  /** Offered only to users who can save items of this type for later, unless already active. */
  bookmarkHostType?: AffinityHostType;
  /** Adult-oriented criterion: SFW mode hides it from the criteria on offer unless it is already active. */
  hiddenInSfwMode?: boolean;
}

export type CriteriaDefinitionList<TFilterCriteria> = CriterionDefinition<Extract<keyof TFilterCriteria, string>>[];

export interface FilterDialogCustomSection {
  id: string;
  label: string;
  filterKey: string;
  defaultValue: unknown;
  isActive: (value: unknown) => boolean;
  shouldKeepDraft?: (value: unknown) => boolean;
  sanitize?: (value: unknown) => unknown;
  renderEditor: (value: unknown, onChange: (value: unknown) => void) => ReactNode;
  summarize?: (value: unknown) => string;
}
