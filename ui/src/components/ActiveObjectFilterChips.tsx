import { useQueries, useQuery } from "@tanstack/react-query";
import { Film, Headphones, Users, X } from "lucide-react";
import { useEffect, useId, useMemo, useRef, useState, type KeyboardEvent, type ReactNode } from "react";
import { groups, performers, studios, tagGroups, tags } from "../api/client";
import { formatHumanDuration } from "../utils/durationFormat";
import type { CriterionDefinition, EntityType, FilterDialogCustomSection } from "./filterCriteriaTypes";
import { multiIdEntityLabelQuery } from "./MultiIdFilterEditor";
import { supportsRelativeDateInput } from "./filterCriterionState";
import { formatAiAnalysisSummary } from "./aiAnalysisFilter";
import { getMultiIdModifierLabel } from "../utils/filterModifierLabels";
import type { MetadataServer, RatingSystemOptions } from "../api/types";
import {
  convertToRatingFormat,
  formatDisplayRating,
  normalizeRatingOptions,
  RatingStars,
  useRatingOptions,
} from "./Rating";
import { RESOLUTION_FILTER_OPTIONS } from "../utils/resolutionBuckets";
import { useOptionalAppConfig } from "../state/AppConfigContext";
import { CountryLabel, useSortedCountryValues } from "./Country";
import {
  FILTER_EXPRESSION_OPERATOR_PRESENTATION,
  getFilterExpressionPresentationChildren,
  getFilterExpressionPresentationOperator,
  sortFilterExpressionChildrenForDisplay,
} from "../utils/filterExpressionPresentation";
import { isFilterEligibleForRelatedScope, repairRelatedScopes } from "../utils/filterExpressionTree";
import {
  describeRelativeDate,
  parseRelativeDateExpression,
  RELATIVE_UNIT_LABELS,
  type RelativeDateExpression,
} from "../utils/relativeDate";

export type RelatedFilterChipFacet = "criterion" | "search" | "existence" | "mode";

export type FilterChipTarget =
  | { kind: "root"; key: string; path?: number[] }
  | {
      kind: "expression";
      parentKey: "_filterExpression";
      path: number[];
      criterionId?: string;
      relatedFacet?: RelatedFilterChipFacet;
      nestedCriterionId?: string;
    }
  | {
      kind: "related";
      parentKey: string;
      facet: RelatedFilterChipFacet;
      nestedKey?: string;
      nestedCriterionId?: string;
    };

const CHIP_MODIFIER_LABELS: Record<string, string> = {
  EQUALS: "=",
  NOT_EQUALS: "≠",
  GREATER_THAN: ">",
  LESS_THAN: "<",
  INCLUDES: "Includes",
  EXCLUDES: "Excludes",
  INCLUDES_ALL: "Includes All",
  EXCLUDES_ALL: "Excludes All",
  IS_NULL: "Is Null",
  NOT_NULL: "Not Null",
  BETWEEN: "Between",
  NOT_BETWEEN: "Not Between",
  MATCHES_REGEX: "Regex",
  NOT_MATCHES_REGEX: "Not Regex",
  UNDER_PATH: "Under",
  NOT_UNDER_PATH: "Not Under",
};

function formatChipScalar(value: unknown): string {
  if (typeof value === "boolean") return value ? "Yes" : "No";
  if (value == null) return "";
  if (typeof value === "object") {
    const candidate = value as { label?: string; name?: string; title?: string; value?: string | number };
    return candidate.label ?? candidate.name ?? candidate.title ?? String(candidate.value ?? "");
  }
  return String(value);
}

function formatChipEntityId(value: unknown, nameMap?: Map<number, string>): string {
  if (typeof value === "number") return nameMap?.get(value) ?? "Unavailable item";
  if (value && typeof value === "object") {
    const candidate = value as { id?: number | string; label?: string; name?: string; title?: string };
    if (candidate.label ?? candidate.name ?? candidate.title)
      return (candidate.label ?? candidate.name ?? candidate.title)!;
    if (candidate.id != null && typeof candidate.id === "number")
      return nameMap?.get(candidate.id) ?? "Unavailable item";
    return candidate.id != null ? "Unavailable item" : "";
  }
  return String(value ?? "");
}

// Entity types whose chips look names up per ID instead of listing every entity.
const ID_LOOKUP_ENTITY_TYPES: ReadonlySet<string> = new Set<EntityType>(["galleries", "videos", "audios", "faces"]);

function unnamedCriterionIds(value: unknown): number[] {
  if (!value || typeof value !== "object") return [];
  const criterion = value as {
    value?: unknown;
    excludes?: unknown;
    modifier?: string;
    _names?: Record<string, string>;
  };
  if (criterion.modifier === "IS_NULL" || criterion.modifier === "NOT_NULL") return [];
  // Items carrying their own label display it without a lookup.
  const ids = [criterion.value, criterion.excludes].flatMap((list) =>
    Array.isArray(list)
      ? list.map((item) => {
          if (typeof item === "number") return item;
          const entity = item as { id?: unknown; label?: string; name?: string; title?: string } | null;
          return (entity?.label ?? entity?.name ?? entity?.title) ? undefined : entity?.id;
        })
      : [],
  );
  return ids.filter((id): id is number => typeof id === "number" && !criterion._names?.[String(id)]);
}

function formatPercentChipValue(value: unknown): string {
  return typeof value === "number" && Number.isFinite(value) ? `${Number(value.toFixed(1))}%` : "";
}

function formatRatingChipScalar(value: unknown, options?: RatingSystemOptions): string {
  if (typeof value !== "number" || !Number.isFinite(value)) return formatChipScalar(value);
  const label = formatDisplayRating(value, options);
  if (label === null) return "0";
  if (normalizeRatingOptions(options).type !== "stars") return label;
  return `${label} ${label === "1" ? "star" : "stars"}`;
}

function formatOptionLabel(def: CriterionDefinition | undefined, value: unknown): string {
  const option = def?.options?.find((candidate) => candidate.value === String(value ?? ""));
  if (option) return option.label;
  if (def?.formatOptionValue && value != null && value !== "") return def.formatOptionValue(String(value));
  return formatChipScalar(value);
}

function getMultiEnumOptionValues(
  def: CriterionDefinition,
  criterion: { value?: unknown; modifier?: string; _selectedValues?: string[] },
): string[] {
  if (Array.isArray(criterion._selectedValues) && criterion._selectedValues.length > 0) {
    return criterion._selectedValues;
  }

  if (typeof criterion.value !== "string" || !criterion.value) return [];
  if (criterion.modifier !== "MATCHES_REGEX" && criterion.modifier !== "NOT_MATCHES_REGEX") {
    return [criterion.value];
  }

  const generatedPattern = criterion.value.match(/^\^\(\?:([\s\S]*)\)\$$/);
  if (!generatedPattern) return [];
  return generatedPattern[1].split(/(?<!\\)\|/).map((item) => item.replace(/\\([.*+?^${}()|[\]\\])/g, "$1"));
}

function formatCareerLength(value: unknown): string {
  if (typeof value !== "number" || !Number.isFinite(value)) return formatChipScalar(value);
  return `${value} ${value === 1 ? "year" : "years"}`;
}

function readRelativeDateChipValue(value: unknown, allowTime = true): RelativeDateExpression | undefined {
  if (typeof value !== "string") return undefined;
  return parseRelativeDateExpression(value, allowTime);
}

function formatCompactRelativeDateRange(value: unknown, value2: unknown, dateOnly: boolean): string | undefined {
  const first = readRelativeDateChipValue(value, !dateOnly);
  const second = readRelativeDateChipValue(value2, !dateOnly);
  if (!first || !second || first.parts.length !== 1 || second.parts.length !== 1) return undefined;
  const firstPart = first.parts[0];
  const secondPart = second.parts[0];
  if (first.sign !== second.sign || firstPart.unit !== secondPart.unit) return undefined;
  if (firstPart.amount === 0 || secondPart.amount === 0) return undefined;

  const lowerAmount = Math.min(firstPart.amount, secondPart.amount);
  const upperAmount = Math.max(firstPart.amount, secondPart.amount);
  const plural = firstPart.amount === 1 && secondPart.amount === 1 ? "" : "s";
  const suffix = first.sign === "-" ? "ago" : "from now";
  return `${lowerAmount} and ${upperAmount} ${RELATIVE_UNIT_LABELS[firstPart.unit]}${plural} ${suffix}`;
}

function formatMetadataServiceLabel(endpoint: string, metadataServers: MetadataServer[]): string {
  if (!endpoint) return "Any metadata service";
  const configured = metadataServers.find((server) => server.endpoint.trim().toLowerCase() === endpoint.toLowerCase());
  if (!configured) return `${endpoint} (unconfigured)`;
  return configured.name?.trim() || configured.endpoint.trim();
}

export function formatRemoteIdFilterChipValue(
  value: unknown,
  endpointValue: unknown,
  metadataServers: MetadataServer[] = [],
): string {
  const valueCriterion =
    value && typeof value === "object" ? (value as { value?: unknown; modifier?: string }) : undefined;
  const endpointCriterion =
    endpointValue && typeof endpointValue === "object"
      ? (endpointValue as { value?: unknown; modifier?: string })
      : undefined;
  const endpoint = typeof endpointCriterion?.value === "string" ? endpointCriterion.value.trim() : "";
  const service = formatMetadataServiceLabel(endpoint, metadataServers);
  const modifierKey = valueCriterion?.modifier ?? endpointCriterion?.modifier ?? "EQUALS";
  const modifier = CHIP_MODIFIER_LABELS[modifierKey] ?? modifierKey;

  if (modifierKey === "IS_NULL" || modifierKey === "NOT_NULL") return `${service} ${modifier}`;
  const remoteId = formatChipScalar(valueCriterion?.value);
  return remoteId ? `${service} ${modifier} ${remoteId}` : service;
}

type MultiIdChipCriterion = {
  value?: unknown;
  excludes?: unknown[];
  modifier?: string;
  depth?: number;
  _names?: Record<string, string>;
};

function formatNaturalList(values: string[], conjunction: "and" | "or" | "nor"): string {
  if (values.length < 2) return values[0] ?? "";
  if (values.length === 2) return `${values[0]} ${conjunction} ${values[1]}`;
  return `${values.slice(0, -1).join(", ")}, ${conjunction} ${values.at(-1)}`;
}

function formatExcludedValues(values: string[]): string {
  if (values.length === 0) return "";
  if (values.length === 1) return `not ${values[0]}`;
  if (values.length === 2) return `neither ${formatNaturalList(values, "nor")}`;
  return `none of ${formatNaturalList(values, "or")}`;
}

function formatHierarchySuffix(entityType: CriterionDefinition["entityType"]): string {
  return entityType === "studios" ? "with sub-studios" : "with sub-tags";
}

function formatMultiIdSummary(
  includedValues: string[],
  excludedValues: string[],
  modifier: string | undefined,
  depth: number | undefined,
  hierarchySuffix: string,
): string {
  const included = formatNaturalList(includedValues, modifier === "INCLUDES_ALL" ? "and" : "or");
  const excluded = formatExcludedValues(excludedValues);
  const selection = included && excluded ? `${included} but ${excluded}` : included || excluded;
  return [selection, depth === -1 ? hierarchySuffix : ""].filter(Boolean).join(" ");
}

export function formatFilterChipValue(
  def: CriterionDefinition | undefined,
  value: unknown,
  nameMap?: Map<number, string>,
  ratingOptions?: RatingSystemOptions,
): string {
  if (Array.isArray(value)) return value.map((item) => formatChipScalar(item)).join(", ");
  if (!value || typeof value !== "object") return String(value ?? "");

  const criterion = value as {
    value?: unknown;
    values?: string[];
    value2?: unknown;
    tagId?: number;
    unit?: string;
    clauses?: Array<{ tagId?: number; value?: unknown; value2?: unknown; modifier?: string; unit?: string }>;
    excludes?: unknown[];
    modifier?: string;
    depth?: number;
    _names?: Record<string, string>;
    type?: string;
    _selectedValues?: string[];
    findFilter?: { q?: string };
    objectFilter?: Record<string, unknown>;
    mode?: "atLeastOne" | "every" | "none";
    exclude?: boolean;
    _savedFilterName?: string;
    _matchAll?: boolean;
  };
  const modifier = criterion.modifier ? (CHIP_MODIFIER_LABELS[criterion.modifier] ?? criterion.modifier) : "";
  const resolveEntityName = (id: unknown): string => {
    if (typeof id === "number") return criterion._names?.[String(id)] ?? nameMap?.get(id) ?? "Unavailable item";
    return formatChipEntityId(id, nameMap);
  };

  if (
    def?.type === "country" &&
    (criterion.modifier === "INCLUDES" || criterion.modifier === "EXCLUDES") &&
    criterion.values
  )
    return `${modifier} ${criterion.values.join(", ")}`.trim();

  if (def?.type === "related") {
    const singular =
      def.entityType === "performers"
        ? "performer"
        : def.entityType === "videos"
          ? "video"
          : def.entityType === "audios"
            ? "audio"
            : "item";
    const q = criterion.findFilter?.q?.trim();
    const conditionCount = criterion.objectFilter ? Object.keys(criterion.objectFilter).length : 0;
    const details =
      criterion._savedFilterName?.trim() ||
      [
        q ? `search “${q}”` : "",
        conditionCount > 0 ? `${conditionCount} ${conditionCount === 1 ? "condition" : "conditions"}` : "",
      ]
        .filter(Boolean)
        .join(" · ") ||
      (criterion._matchAll ? `any ${singular}` : `matching ${singular}`);
    const mode = criterion.mode ?? (criterion.exclude ? "none" : "atLeastOne");
    if (mode === "every") return `Every ${singular} · ${details}`;
    if (mode === "none") return `No ${singular} matches · ${details}`;
    return details;
  }

  if (def?.type === "aiAnalysis") return formatAiAnalysisSummary(value);

  if (def?.type === "tagDuration") {
    const clauses = Array.isArray(criterion.clauses) && criterion.clauses.length > 0 ? criterion.clauses : [criterion];
    const parts = clauses
      .map((clause) => {
        if (!clause.tagId || typeof clause.value !== "number") return "";
        const clauseModifier = clause.modifier ? (CHIP_MODIFIER_LABELS[clause.modifier] ?? clause.modifier) : "";
        const formatValue = (clause.unit ?? "seconds") === "percent" ? formatPercentChipValue : formatHumanDuration;
        const valueText = formatValue(clause.value);
        const value2Text = formatValue(clause.value2);
        if (clause.modifier === "BETWEEN" || clause.modifier === "NOT_BETWEEN") {
          return `${resolveEntityName(clause.tagId)} ${clauseModifier} ${valueText} and ${value2Text}`.trim();
        }
        return `${resolveEntityName(clause.tagId)} ${clauseModifier} ${valueText}`.trim();
      })
      .filter(Boolean);
    return parts.join(" · ") || JSON.stringify(value);
  }

  if (def?.type === "multiId") {
    const hierarchySuffix = formatHierarchySuffix(def.entityType);
    if (criterion.modifier === "IS_NULL" || criterion.modifier === "NOT_NULL") {
      return getMultiIdModifierLabel(criterion.modifier, def.entityType, modifier);
    }
    const includedValues = Array.isArray(criterion.value) ? criterion.value.map(resolveEntityName).filter(Boolean) : [];
    const excludedValues = Array.isArray(criterion.excludes)
      ? criterion.excludes.map(resolveEntityName).filter(Boolean)
      : [];
    if (criterion.modifier === "INCLUDES" || criterion.modifier === "INCLUDES_ALL") {
      return formatMultiIdSummary(includedValues, excludedValues, criterion.modifier, criterion.depth, hierarchySuffix);
    }
    if (criterion.modifier === "EXCLUDES") {
      return formatMultiIdSummary(
        [],
        [...includedValues, ...excludedValues],
        criterion.modifier,
        criterion.depth,
        hierarchySuffix,
      );
    }
    if (criterion.modifier === "EXCLUDES_ALL") {
      const values = [...includedValues, ...excludedValues];
      return [`not all of ${formatNaturalList(values, "and")}`, criterion.depth === -1 ? hierarchySuffix : ""]
        .filter(Boolean)
        .join(" ");
    }
    const included = includedValues.join(", ");
    return [included ? `${modifier} ${included}`.trim() : "", criterion.depth === -1 ? hierarchySuffix : ""]
      .filter(Boolean)
      .join(" · ");
  }

  if (def?.type === "hash") {
    const algorithm = formatOptionLabel(def, criterion.type);
    if (criterion.modifier === "IS_NULL" || criterion.modifier === "NOT_NULL") return `${algorithm} ${modifier}`.trim();
    const hashValue = formatChipScalar(criterion.value);
    return hashValue ? `${algorithm} ${modifier} ${hashValue}`.trim() : algorithm;
  }

  if (def?.type === "enum" && def.multiSelectOptions) {
    if (criterion.modifier === "IS_NULL") return "No Value";
    if (criterion.modifier === "NOT_NULL") return "Has Value";
    const values = getMultiEnumOptionValues(def, criterion);
    if (values.length > 0) {
      const labels = values.map((item) => formatOptionLabel(def, item));
      const valueList = formatNaturalList(labels, "or");
      return criterion.modifier === "NOT_MATCHES_REGEX" ? `None of ${valueList}` : valueList;
    }
  }

  if (criterion.modifier === "IS_NULL" || criterion.modifier === "NOT_NULL") return modifier;
  const supportsRelativeDates = (def?.type === "date" || def?.type === "timestamp") && supportsRelativeDateInput(def);
  if (supportsRelativeDates) {
    const valueText = describeRelativeDate(criterion.value, def.type === "date");
    const value2Text = describeRelativeDate(criterion.value2, def.type === "date");
    const isRange = criterion.modifier === "BETWEEN" || criterion.modifier === "NOT_BETWEEN";
    if (valueText || (isRange && value2Text)) {
      const first = valueText ?? formatChipScalar(criterion.value);
      const second = value2Text ?? formatChipScalar(criterion.value2);
      if (isRange) {
        const compactRange = formatCompactRelativeDateRange(criterion.value, criterion.value2, def.type === "date");
        return `${modifier} ${compactRange ?? `${first} and ${second}`}`.trim();
      }
      const relativeModifier =
        criterion.modifier === "GREATER_THAN"
          ? "Later than"
          : criterion.modifier === "LESS_THAN"
            ? "Earlier than"
            : criterion.modifier === "NOT_EQUALS"
              ? "Not"
              : "";
      return `${relativeModifier} ${first}`.trim();
    }
  }
  const formatValue =
    def?.type === "duration"
      ? formatHumanDuration
      : def?.type === "rating"
        ? (raw: unknown) => formatRatingChipScalar(raw, ratingOptions)
        : def?.type === "resolution"
          ? (raw: unknown) =>
              RESOLUTION_FILTER_OPTIONS.find((option) => option.value === raw)?.label ?? formatChipScalar(raw)
          : def?.type === "careerLength"
            ? formatCareerLength
            : def?.type === "enum"
              ? (raw: unknown) => formatOptionLabel(def, raw)
              : formatChipScalar;
  const valueText = formatValue(criterion.value);
  const value2Text = formatValue(criterion.value2);
  if (criterion.modifier === "BETWEEN" || criterion.modifier === "NOT_BETWEEN") {
    return `${modifier} ${valueText} and ${value2Text}`.trim();
  }
  return valueText ? `${modifier} ${valueText}`.trim() : JSON.stringify(value);
}

function MultiIdFilterChipDisplay({
  def,
  value,
  nameMap,
  fallback,
}: {
  def: CriterionDefinition;
  value: unknown;
  nameMap?: Map<number, string>;
  fallback: string;
}) {
  if (!value || typeof value !== "object") return <>{fallback}</>;
  const criterion = value as MultiIdChipCriterion;
  const isLegacyExcluded = criterion.modifier === "EXCLUDES" || criterion.modifier === "EXCLUDES_ALL";
  if (criterion.modifier !== "INCLUDES" && criterion.modifier !== "INCLUDES_ALL" && !isLegacyExcluded)
    return <>{fallback}</>;

  const resolveEntityName = (id: unknown): string => {
    if (typeof id === "number") return criterion._names?.[String(id)] ?? nameMap?.get(id) ?? "Unavailable item";
    return formatChipEntityId(id, nameMap);
  };
  const primaryValues = Array.isArray(criterion.value) ? criterion.value.map(resolveEntityName).filter(Boolean) : [];
  const explicitExcludedValues = Array.isArray(criterion.excludes)
    ? criterion.excludes.map(resolveEntityName).filter(Boolean)
    : [];
  const includedValues = isLegacyExcluded ? [] : primaryValues;
  const excludedValues = isLegacyExcluded ? [...primaryValues, ...explicitExcludedValues] : explicitExcludedValues;
  if (includedValues.length === 0 && excludedValues.length === 0) return <>{fallback}</>;

  const renderValues = (values: string[], kind: "included" | "excluded", conjunction: "and" | "or" | "nor") =>
    values.map((name, index) => {
      let connector = "";
      if (index > 0) {
        connector =
          values.length === 2 ? `\u00a0${conjunction} ` : index === values.length - 1 ? `,\u00a0${conjunction} ` : ", ";
      }
      const colorClass = kind === "included" ? "text-green-300" : "text-red-300";
      return (
        <span key={`${kind}-${index}-${name}`}>
          {connector}
          <span data-filter-value-kind={kind} className={`inline font-medium ${colorClass}`} title={name}>
            {name}
          </span>
        </span>
      );
    });

  const excludedPrefix =
    criterion.modifier === "EXCLUDES_ALL"
      ? "not all of "
      : excludedValues.length === 1
        ? "not "
        : excludedValues.length === 2
          ? "neither "
          : "none of ";
  const excludedConjunction =
    criterion.modifier === "EXCLUDES_ALL" ? "and" : excludedValues.length === 2 ? "nor" : "or";
  return (
    <span className="inline-flex min-w-0 max-w-full flex-wrap items-center py-0.5 leading-5">
      {includedValues.length > 0
        ? renderValues(includedValues, "included", criterion.modifier === "INCLUDES_ALL" ? "and" : "or")
        : null}
      {includedValues.length > 0 && excludedValues.length > 0 ? <span>&nbsp;but&nbsp;</span> : null}
      {excludedValues.length > 0 ? <span data-filter-excluded-prefix>{excludedPrefix.trim()} </span> : null}
      {excludedValues.length > 0 ? renderValues(excludedValues, "excluded", excludedConjunction) : null}
      {criterion.depth === -1 ? <span>&nbsp;{formatHierarchySuffix(def.entityType)}</span> : null}
    </span>
  );
}

function RatingFilterChipDisplay({
  value,
  options,
  fallback,
}: {
  value: unknown;
  options: RatingSystemOptions;
  fallback: string;
}) {
  if (normalizeRatingOptions(options).type !== "stars" || !value || typeof value !== "object") return <>{fallback}</>;
  const criterion = value as { value?: unknown; value2?: unknown; modifier?: string };
  const modifier = criterion.modifier ? (CHIP_MODIFIER_LABELS[criterion.modifier] ?? criterion.modifier) : "";
  if (criterion.modifier === "IS_NULL" || criterion.modifier === "NOT_NULL") return <>{modifier}</>;

  const renderStars = (raw: unknown) => {
    if (typeof raw !== "number") return <span>{formatChipScalar(raw)}</span>;
    const displayValue = convertToRatingFormat(raw, options);
    return displayValue === null ? <span>0</span> : <RatingStars value={displayValue} sizeClass="h-3 w-3" />;
  };

  if (criterion.modifier === "BETWEEN" || criterion.modifier === "NOT_BETWEEN") {
    return (
      <span className="inline-flex items-center gap-1">
        {modifier} {renderStars(criterion.value)} <span>and</span> {renderStars(criterion.value2)}
      </span>
    );
  }
  return (
    <span className="inline-flex items-center gap-1">
      {modifier} {renderStars(criterion.value)}
    </span>
  );
}

function CountryFilterChipDisplay({ value, fallback }: { value: unknown; fallback: string }) {
  const criterion =
    value && typeof value === "object"
      ? (value as { value?: unknown; values?: string[]; modifier?: string })
      : undefined;
  const sortedCountries = useSortedCountryValues(criterion?.values ?? []);
  if (!criterion) return <span title={fallback}>{fallback}</span>;
  if ((criterion.modifier === "INCLUDES" || criterion.modifier === "EXCLUDES") && criterion.values?.length)
    return (
      <span className="inline-flex flex-wrap items-center gap-1">
        <span>{CHIP_MODIFIER_LABELS[criterion.modifier]}</span>
        {sortedCountries.map((country, index) => (
          <span key={country}>
            {index > 0 ? ", " : ""}
            <CountryLabel value={country} />
          </span>
        ))}
      </span>
    );
  if (
    criterion.modifier === "IS_NULL" ||
    criterion.modifier === "NOT_NULL" ||
    typeof criterion.value !== "string" ||
    !criterion.value
  )
    return <span title={fallback}>{fallback}</span>;
  const modifier = criterion.modifier ? (CHIP_MODIFIER_LABELS[criterion.modifier] ?? criterion.modifier) : "";
  return (
    <span className="inline-flex items-center gap-1">
      {modifier ? <span>{modifier}</span> : null}
      <CountryLabel value={criterion.value} />
    </span>
  );
}

/**
 * A restriction the page applies outside its object filter, shown in the same chip row so it is never silent.
 * It has no editor: the chip can only be removed.
 */
export interface ExtraFilterChip {
  key: string;
  label: string;
  value: string;
  onRemove: () => void;
}

interface ActiveObjectFilterChipsProps {
  criteriaDefinitions: CriterionDefinition[];
  extraChips?: ExtraFilterChip[];
  objectFilter: Record<string, unknown>;
  onRemove: (target: FilterChipTarget) => void;
  onEdit: (target: FilterChipTarget) => void;
  onClearAll?: () => void;
  customFilterSections?: FilterDialogCustomSection[];
  className?: string;
  ariaLabel?: string;
  rovingKeyboardAccess?: boolean;
  embeddedInToolbar?: boolean;
  onFocusFallback?: () => void;
  onFocusKey?: (key: string) => void;
  expressionReturnFocusKeys?: boolean;
  hideRootAndOperator?: boolean;
  expressionPathOffset?: number;
  primaryEditAriaLabel?: string;
  compactRelatedMode?: boolean;
  removable?: boolean;
}

function findCriterionDefinition(criteriaDefinitions: CriterionDefinition[], key: string) {
  return criteriaDefinitions.find(
    (item) =>
      item.id === key || item.filterKey === key || item.secondaryFilterKey === key || item.auxiliaryToggleKey === key,
  );
}

export function getFilterChipTargetKey(target: FilterChipTarget): string {
  return target.kind === "root" ? target.key : target.parentKey;
}

function removeFilterExpressionLeaf(
  expression: ChipFilterExpression,
  path: number[],
): ChipFilterExpression | undefined {
  const [index, ...rest] = path;
  if (index === undefined) return expression;
  const child = expression.children?.[index];
  if (!child) return expression;

  const children = [...(expression.children ?? [])];
  if (rest.length === 0) {
    if (!child.filter) return expression;
    children.splice(index, 1);
  } else {
    if (!child.group) return expression;
    const group = removeFilterExpressionLeaf(child.group, rest);
    if (group) children[index] = { group };
    else children.splice(index, 1);
  }

  return children.length > 0
    ? repairRelatedScopes({
        ...expression,
        operator: expression.operator as "AND" | "OR" | "NOT" | "JUST_ONE",
        children,
      } as Parameters<typeof repairRelatedScopes>[0])
    : undefined;
}

export function removeObjectFilterChipTarget(
  objectFilter: Record<string, unknown>,
  criteriaDefinitions: CriterionDefinition[],
  target: FilterChipTarget,
): Record<string, unknown> {
  const next = { ...objectFilter };
  if (target.kind === "expression") {
    const expression = next[target.parentKey] as ChipFilterExpression | undefined;
    if (!expression) return next;
    const updatedExpression = removeFilterExpressionLeaf(expression, target.path);
    if (updatedExpression) next[target.parentKey] = updatedExpression;
    else delete next[target.parentKey];
    return next;
  }
  if (target.kind === "root") {
    const criterion = findCriterionDefinition(criteriaDefinitions, target.key);
    if (criterion && criterion.auxiliaryToggleKey !== target.key) {
      delete next[criterion.filterKey];
      if (criterion.secondaryFilterKey) delete next[criterion.secondaryFilterKey];
      if (criterion.auxiliaryToggleKey) delete next[criterion.auxiliaryToggleKey];
    } else {
      delete next[target.key];
    }
    return next;
  }

  const parentDefinition = findCriterionDefinition(criteriaDefinitions, target.parentKey);
  const rawRelated = next[target.parentKey];
  if (!parentDefinition || parentDefinition.type !== "related" || !rawRelated || typeof rawRelated !== "object") {
    return next;
  }

  const related = { ...(rawRelated as Record<string, unknown>) };
  delete related._savedFilterName;
  if (target.facet === "search") {
    delete related.findFilter;
  } else if (target.facet === "existence") {
    delete related._matchAll;
  } else if (target.facet === "criterion" && target.nestedKey) {
    const contextDefinition = findCriterionDefinition(parentDefinition.relatedContextCriteria ?? [], target.nestedKey);
    if (contextDefinition) {
      delete related[contextDefinition.filterKey];
      if (contextDefinition.secondaryFilterKey) delete related[contextDefinition.secondaryFilterKey];
      if (contextDefinition.auxiliaryToggleKey) delete related[contextDefinition.auxiliaryToggleKey];
    } else {
      const nestedObjectFilter =
        related.objectFilter && typeof related.objectFilter === "object"
          ? { ...(related.objectFilter as Record<string, unknown>) }
          : {};
      const nestedDefinition = findCriterionDefinition(parentDefinition.relatedCriteria?.() ?? [], target.nestedKey);
      if (nestedDefinition && nestedDefinition.auxiliaryToggleKey !== target.nestedKey) {
        delete nestedObjectFilter[nestedDefinition.filterKey];
        if (nestedDefinition.secondaryFilterKey) delete nestedObjectFilter[nestedDefinition.secondaryFilterKey];
        if (nestedDefinition.auxiliaryToggleKey) delete nestedObjectFilter[nestedDefinition.auxiliaryToggleKey];
      } else {
        delete nestedObjectFilter[target.nestedKey];
      }
      if (Object.keys(nestedObjectFilter).length > 0) related.objectFilter = nestedObjectFilter;
      else delete related.objectFilter;
    }
  }

  const q =
    typeof (related.findFilter as { q?: unknown } | undefined)?.q === "string"
      ? (related.findFilter as { q: string }).q.trim()
      : "";
  const hasConditions = Boolean(
    related.objectFilter &&
    typeof related.objectFilter === "object" &&
    Object.keys(related.objectFilter as Record<string, unknown>).length > 0,
  );
  const hasContextConditions = (parentDefinition.relatedContextCriteria ?? []).some((criterion) =>
    Object.hasOwn(related, criterion.filterKey),
  );
  if (!q && !hasConditions && !hasContextConditions && related._matchAll !== true) delete next[target.parentKey];
  else next[target.parentKey] = related;
  return next;
}

export function countActiveObjectFilters(
  criteriaDefinitions: CriterionDefinition[],
  objectFilter: Record<string, unknown>,
): number {
  const processedKeys = new Set<string>();
  let count = 0;
  for (const key of Object.keys(objectFilter)) {
    if (processedKeys.has(key)) continue;
    if (key === "_filterExpression") {
      const expression = objectFilter[key] as ChipFilterExpression | undefined;
      count += countFilterExpressionLeaves(expression);
      processedKeys.add(key);
      continue;
    }
    const def = findCriterionDefinition(criteriaDefinitions, key);
    if (def?.type === "remoteId" && def.secondaryFilterKey) {
      processedKeys.add(def.filterKey);
      processedKeys.add(def.secondaryFilterKey);
    } else {
      processedKeys.add(key);
    }
    count += 1;
  }
  return count;
}

export function ActiveObjectFilterChips(props: ActiveObjectFilterChipsProps) {
  const { criteriaDefinitions, objectFilter } = props;
  const dependencies = useMemo(() => {
    const types = new Set<string>();
    const lookupIds: Record<string, number[]> = {};
    let hasRemoteId = false;
    const inspect = (definitions: CriterionDefinition[], filter: Record<string, unknown>) => {
      for (const [key, value] of Object.entries(filter)) {
        if (key === "_filterExpression" && value && typeof value === "object") {
          const inspectExpression = (expression: ChipFilterExpression) => {
            for (const child of expression.children ?? []) {
              if (child.filter) inspect(definitions, child.filter);
              if (child.group) inspectExpression(child.group);
            }
          };
          inspectExpression(value as ChipFilterExpression);
          continue;
        }
        const def = findCriterionDefinition(definitions, key);
        if ((def?.type === "multiId" || def?.type === "tagDuration") && def.entityType) types.add(def.entityType);
        if (def?.type === "multiId" && def.entityType && ID_LOOKUP_ENTITY_TYPES.has(def.entityType))
          (lookupIds[def.entityType] ??= []).push(...unnamedCriterionIds(value));
        if (def?.type === "remoteId") hasRemoteId = true;
        if (def?.type === "related" && value && typeof value === "object") {
          if (def.relatedContextCriteria) inspect(def.relatedContextCriteria, value as Record<string, unknown>);
          const nestedFilter = (value as { objectFilter?: unknown }).objectFilter;
          if (nestedFilter && typeof nestedFilter === "object")
            inspect(def.relatedCriteria?.() ?? [], nestedFilter as Record<string, unknown>);
        }
      }
    };
    inspect(criteriaDefinitions, objectFilter);
    return { activeEntityTypes: types, lookupIds, hasRemoteId };
  }, [criteriaDefinitions, objectFilter]);

  if (Object.keys(objectFilter).length === 0 && !props.extraChips?.length) return null;

  if (dependencies.hasRemoteId) {
    return (
      <ActiveObjectFilterChipsWithMetadata
        {...props}
        activeEntityTypes={dependencies.activeEntityTypes}
        lookupIds={dependencies.lookupIds}
      />
    );
  }

  if (dependencies.activeEntityTypes.size === 0) {
    return <ActiveObjectFilterChipsContent {...props} entityNameMaps={{}} metadataServers={[]} />;
  }

  return (
    <ActiveObjectFilterChipsWithEntityNames
      {...props}
      activeEntityTypes={dependencies.activeEntityTypes}
      lookupIds={dependencies.lookupIds}
      metadataServers={[]}
    />
  );
}

function ActiveObjectFilterChipsWithMetadata(
  props: ActiveObjectFilterChipsProps & { activeEntityTypes: Set<string>; lookupIds: Record<string, number[]> },
) {
  const appConfig = useOptionalAppConfig();
  const metadataServers = appConfig?.config?.scraping?.metadataServers ?? [];
  if (props.activeEntityTypes.size === 0) {
    return <ActiveObjectFilterChipsContent {...props} entityNameMaps={{}} metadataServers={metadataServers} />;
  }

  return <ActiveObjectFilterChipsWithEntityNames {...props} metadataServers={metadataServers} />;
}

function ActiveObjectFilterChipsWithEntityNames(
  props: ActiveObjectFilterChipsProps & {
    activeEntityTypes: Set<string>;
    lookupIds: Record<string, number[]>;
    metadataServers: MetadataServer[];
  },
) {
  const { activeEntityTypes, lookupIds } = props;
  const { data: tagEntities } = useQuery({
    queryKey: ["tags", "all"],
    queryFn: async () =>
      (await tags.find({ perPage: 5000, sort: "name", direction: "asc" }, { includeCounts: false })).items,
    staleTime: 60000,
    enabled: activeEntityTypes.has("tags"),
  });
  const { data: performerEntities } = useQuery({
    queryKey: ["performers", "all"],
    queryFn: async () => (await performers.find({ perPage: 5000, sort: "name", direction: "asc" })).items,
    staleTime: 60000,
    enabled: activeEntityTypes.has("performers"),
  });
  const { data: studioEntities } = useQuery({
    queryKey: ["studios", "all"],
    queryFn: async () => (await studios.find({ perPage: 5000, sort: "name", direction: "asc" })).items,
    staleTime: 60000,
    enabled: activeEntityTypes.has("studios"),
  });
  const { data: groupEntities } = useQuery({
    queryKey: ["groups", "all"],
    queryFn: async () => (await groups.find({ perPage: 5000, sort: "name", direction: "asc" })).items,
    staleTime: 60000,
    enabled: activeEntityTypes.has("groups"),
  });
  const { data: tagGroupEntities } = useQuery({
    queryKey: ["tag-groups"],
    queryFn: () => tagGroups.list(),
    staleTime: 60000,
    enabled: activeEntityTypes.has("tagGroups"),
  });
  // Galleries, videos, audios and faces are too many to list, so look up only the IDs a criterion names without a stored name.
  const lookups = Object.entries(lookupIds).flatMap(([entityType, ids]) =>
    [...new Set(ids)].map((id) => ({ entityType: entityType as EntityType, id })),
  );
  const lookupLabels = useQueries({
    queries: lookups.map(({ entityType, id }) => multiIdEntityLabelQuery(entityType, id)),
    combine: (results) =>
      results.flatMap((result, index) => (result.data ? [{ ...lookups[index], label: result.data.label }] : [])),
  });

  const entityNameMaps = useMemo(() => {
    const maps: Record<string, Map<number, string>> = {};
    const buildMap = (entities: any[] | undefined) =>
      new Map((entities ?? []).map((entity) => [entity.id, entity.name || entity.title || "Untitled item"]));
    if (tagEntities) maps.tags = buildMap(tagEntities);
    if (performerEntities) maps.performers = buildMap(performerEntities);
    if (studioEntities) maps.studios = buildMap(studioEntities);
    if (groupEntities) maps.groups = buildMap(groupEntities);
    if (tagGroupEntities) maps.tagGroups = buildMap(tagGroupEntities);
    for (const { entityType, id, label } of lookupLabels) (maps[entityType] ??= new Map()).set(id, label);
    return maps;
  }, [groupEntities, lookupLabels, performerEntities, studioEntities, tagEntities, tagGroupEntities]);

  return <ActiveObjectFilterChipsContent {...props} entityNameMaps={entityNameMaps} />;
}

type LogicalFilterEntry = {
  key: string;
  value: unknown;
  endpointValue?: unknown;
  customSection?: FilterDialogCustomSection;
  def?: CriterionDefinition;
  expressionPath?: number[];
};

function getLogicalFilterEntries(
  criteriaDefinitions: CriterionDefinition[],
  objectFilter: Record<string, unknown>,
  customFilterSections?: FilterDialogCustomSection[],
): LogicalFilterEntry[] {
  const processedKeys = new Set<string>();
  const entries: LogicalFilterEntry[] = [];

  for (const [objectKey, value] of Object.entries(objectFilter)) {
    if (objectKey === "_criterionId") continue;
    if (processedKeys.has(objectKey)) continue;
    const customSection = customFilterSections?.find((section) => section.filterKey === objectKey);
    if (objectKey === "_filterExpression" && value && typeof value === "object") {
      const expression = value as ChipFilterExpression;
      const expressionChildren = expression.children ?? [];
      const flatAnd =
        !hasLegacyAssignment(expression) &&
        !expression.relatedScope &&
        expression.operator === "AND" &&
        expressionChildren.every((child) => child.filter && !child.group);
      if (flatAnd) {
        expressionChildren.forEach((child, index) => {
          const filter = child.filter as Record<string, unknown>;
          const filterKey = Object.keys(filter).find((key) => key !== "_criterionId");
          entries.push({
            key: `${objectKey}:${index}`,
            value: filter,
            def: filterKey ? findCriterionDefinition(criteriaDefinitions, filterKey) : undefined,
            expressionPath: [index],
          });
        });
        processedKeys.add(objectKey);
        continue;
      }
    }
    const def = findCriterionDefinition(criteriaDefinitions, objectKey);
    if (def?.type === "remoteId" && def.secondaryFilterKey) {
      const primaryKey = def.filterKey;
      const secondaryKey = def.secondaryFilterKey;
      processedKeys.add(primaryKey);
      processedKeys.add(secondaryKey);
      entries.push({
        key: Object.hasOwn(objectFilter, primaryKey) ? primaryKey : secondaryKey,
        value: objectFilter[primaryKey],
        endpointValue: objectFilter[secondaryKey],
        def,
      });
      continue;
    }

    processedKeys.add(objectKey);
    entries.push({ key: objectKey, value, customSection, def });
  }

  return entries;
}

function relatedFallbackLabel(key: string): string {
  return key
    .replace(/Criterion$|Interval$/i, "")
    .replace(/([a-z0-9])([A-Z])/g, "$1 $2")
    .replace(/^./, (character) => character.toUpperCase());
}

function countFilterExpressionLeaves(value: unknown): number {
  if (!value || typeof value !== "object") return 0;
  const children = (value as { children?: unknown }).children;
  if (!Array.isArray(children)) return 0;
  return children.reduce((count, child) => {
    if (!child || typeof child !== "object") return count;
    const node = child as { filter?: unknown; group?: unknown };
    return count + (node.filter ? 1 : countFilterExpressionLeaves(node.group));
  }, 0);
}

type ChipFilterExpression = {
  operator?: string;
  distinctRelatedMatches?: boolean;
  relatedScope?: { filterKey?: string; matchMode?: "reuse" | "distinct" };
  children?: Array<{ filter?: Record<string, unknown>; group?: ChipFilterExpression }>;
};

function hasLegacyAssignment(expression: ChipFilterExpression) {
  return (
    expression.distinctRelatedMatches &&
    expression.operator === "AND" &&
    (expression.children?.filter((child) => isFilterEligibleForRelatedScope(child.filter, "performerFilterCriterion"))
      .length ?? 0) >= 2
  );
}

function isIncompleteExpressionDraft(filter: Record<string, unknown>): boolean {
  const keys = Object.keys(filter);
  return keys.length === 1 && keys[0] === "_criterionId";
}

function expressionEntrySummary(
  def: CriterionDefinition | undefined,
  value: unknown,
  endpointValue: unknown,
  entityNameMaps: Record<string, Map<number, string>>,
  metadataServers: MetadataServer[],
  ratingOptions: RatingSystemOptions,
) {
  const nameMap = def?.entityType ? entityNameMaps[def.entityType] : undefined;
  return def?.type === "remoteId"
    ? formatRemoteIdFilterChipValue(value, endpointValue, metadataServers)
    : formatFilterChipValue(def, value, nameMap, ratingOptions);
}

function ExpressionEntryValue({
  def,
  value,
  endpointValue,
  entityNameMaps,
  metadataServers,
  ratingOptions,
}: {
  def: CriterionDefinition | undefined;
  value: unknown;
  endpointValue: unknown;
  entityNameMaps: Record<string, Map<number, string>>;
  metadataServers: MetadataServer[];
  ratingOptions: RatingSystemOptions;
}) {
  const nameMap = def?.entityType ? entityNameMaps[def.entityType] : undefined;
  const fallback = expressionEntrySummary(def, value, endpointValue, entityNameMaps, metadataServers, ratingOptions);
  return def?.type === "multiId" ? (
    <MultiIdFilterChipDisplay def={def} value={value} nameMap={nameMap} fallback={fallback} />
  ) : def?.type === "country" ? (
    <CountryFilterChipDisplay value={value} fallback={fallback} />
  ) : (
    <>{fallback}</>
  );
}

function ExpressionLeafSummary({
  filter,
  criteriaDefinitions,
  entityNameMaps,
  metadataServers,
  ratingOptions,
  compact = false,
  contained = false,
}: {
  filter: Record<string, unknown>;
  criteriaDefinitions: CriterionDefinition[];
  entityNameMaps: Record<string, Map<number, string>>;
  metadataServers: MetadataServer[];
  ratingOptions: RatingSystemOptions;
  compact?: boolean;
  contained?: boolean;
}) {
  const entries = getLogicalFilterEntries(criteriaDefinitions, filter);
  return (
    <span
      className={
        compact
          ? "flex min-w-0 flex-wrap items-center gap-1"
          : `flex min-w-0 flex-wrap items-center gap-1 px-1.5 py-1 ${contained ? "" : "rounded-md border border-border/80 bg-surface"}`
      }
    >
      {entries.map(({ key, value, endpointValue, def }, entryIndex) => {
        if (def?.type === "related") {
          const RelatedIcon = def.entityType === "performers" ? Users : def.entityType === "audios" ? Headphones : Film;
          const related = value && typeof value === "object" ? (value as Record<string, unknown>) : {};
          const nestedCriteria = [...(def.relatedContextCriteria ?? []), ...(def.relatedCriteria?.() ?? [])];
          const nestedObject =
            related.objectFilter && typeof related.objectFilter === "object"
              ? (related.objectFilter as Record<string, unknown>)
              : {};
          const contextObject = Object.fromEntries(
            (def.relatedContextCriteria ?? []).flatMap((criterion) =>
              Object.hasOwn(related, criterion.filterKey) ? [[criterion.filterKey, related[criterion.filterKey]]] : [],
            ),
          );
          const nestedEntries = getLogicalFilterEntries(nestedCriteria, { ...contextObject, ...nestedObject });
          const q =
            typeof (related.findFilter as { q?: unknown } | undefined)?.q === "string"
              ? (related.findFilter as { q: string }).q.trim()
              : "";
          return (
            <span
              key={key}
              className="inline-flex min-w-0 flex-wrap items-center gap-1"
              aria-label={`${def.label} condition`}
            >
              <span className="inline-flex items-center gap-1 rounded bg-accent/10 px-1.5 py-0.5 font-medium text-foreground">
                <RelatedIcon className="h-3 w-3" aria-hidden="true" />
                {related.mode === "every"
                  ? `Every ${def.label}`
                  : related.mode === "none" || related.exclude
                    ? `No ${def.label}`
                    : def.label}
                {related.conditionOperator === "or" ? " · any condition" : ""}
              </span>
              {q ? <span className="rounded bg-card px-1.5 py-0.5">Search “{q}”</span> : null}
              {nestedEntries.map(
                ({ key: nestedKey, value: nestedValue, endpointValue: nestedEndpoint, def: nestedDef }) => (
                  <span key={nestedKey} className="rounded bg-card px-1.5 py-0.5">
                    <span className="text-muted">{nestedDef?.label ?? relatedFallbackLabel(nestedKey)} </span>
                    <ExpressionEntryValue
                      def={nestedDef}
                      value={nestedValue}
                      endpointValue={nestedEndpoint}
                      entityNameMaps={entityNameMaps}
                      metadataServers={metadataServers}
                      ratingOptions={ratingOptions}
                    />
                  </span>
                ),
              )}
              {related._matchAll === true && !q && nestedEntries.length === 0 ? (
                <span className="rounded bg-card px-1.5 py-0.5">
                  Any related{" "}
                  {def.entityType === "performers" ? "performer" : def.entityType === "audios" ? "audio" : "video"}
                </span>
              ) : null}
            </span>
          );
        }
        const showCompactLabel = compact && (entryIndex > 0 || def?.auxiliaryToggleKey === key);
        const entryLabel =
          def?.auxiliaryToggleKey === key
            ? (def.auxiliaryToggleLabel ?? def.label)
            : (def?.label ?? relatedFallbackLabel(key));
        const entryValue =
          def?.auxiliaryToggleKey === key && typeof value === "boolean" ? (
            value ? (
              "Yes"
            ) : (
              "No"
            )
          ) : (
            <ExpressionEntryValue
              def={def}
              value={value}
              endpointValue={endpointValue}
              entityNameMaps={entityNameMaps}
              metadataServers={metadataServers}
              ratingOptions={ratingOptions}
            />
          );
        return (
          <span key={key} className={compact ? "" : "rounded bg-card px-1.5 py-0.5"}>
            {!compact || showCompactLabel ? <span className="text-muted">{entryLabel} </span> : null}
            {entryValue}
          </span>
        );
      })}
    </span>
  );
}

function FilterExpressionChipDisplay({
  expression,
  criteriaDefinitions,
  entityNameMaps,
  metadataServers,
  ratingOptions,
  nested = false,
  path = [],
  onEdit,
  onRemove,
  expressionReturnFocusKeys = false,
  hideRootAndOperator = false,
}: {
  expression: ChipFilterExpression;
  criteriaDefinitions: CriterionDefinition[];
  entityNameMaps: Record<string, Map<number, string>>;
  metadataServers: MetadataServer[];
  ratingOptions: RatingSystemOptions;
  nested?: boolean;
  path?: number[];
  onEdit?: (target: FilterChipTarget) => void;
  onRemove?: (
    target: Extract<FilterChipTarget, { kind: "expression" }>,
    label: string,
    button: HTMLButtonElement,
  ) => void;
  expressionReturnFocusKeys?: boolean;
  hideRootAndOperator?: boolean;
}) {
  const operator = getFilterExpressionPresentationOperator(expression);
  const presentation = FILTER_EXPRESSION_OPERATOR_PRESENTATION[operator];
  const presentationChildren = getFilterExpressionPresentationChildren(expression);
  const presentationPath = presentationChildren === expression.children ? path : [...path, 0];
  const hasNestedGroup = presentationChildren.some((child) => Boolean(child.group));
  const showOperator =
    nested || operator !== "AND" || !hideRootAndOperator || hasNestedGroup || Boolean(expression.relatedScope);
  const operatorText =
    operator === "NOT" ? presentation.label : `${presentation.label} of ${presentationChildren.length}`;
  const relatedScopeCriterion = expression.relatedScope
    ? criteriaDefinitions.find((criterion) => criterion.filterKey === expression.relatedScope?.filterKey)
    : undefined;
  const groupText = relatedScopeCriterion ? `${relatedScopeCriterion.label} · ${operatorText}` : operatorText;
  return (
    <div
      data-filter-operator={operator}
      data-filter-group-label={presentation.label}
      data-filter-outline-group={operator}
      className="flex w-full min-w-0 gap-1.5"
    >
      <span aria-hidden="true" className={`w-0.5 shrink-0 self-stretch rounded-full ${presentation.railClassName}`} />
      <div className="min-w-0 flex-1 space-y-1">
        {showOperator && onEdit ? (
          <button
            type="button"
            onClick={() => onEdit({ kind: "root", key: "_filterExpression", path })}
            data-simple-return-focus={
              expressionReturnFocusKeys ? `expression-group-${path.join(".") || "root"}` : undefined
            }
            className={`rounded px-1.5 py-0.5 font-semibold ${presentation.labelClassName}`}
            aria-label={`Edit ${presentation.label} group in Combine Filters`}
          >
            {groupText}
          </button>
        ) : showOperator ? (
          <span className={`inline-block rounded px-1.5 py-0.5 font-semibold ${presentation.labelClassName}`}>
            {groupText}
          </span>
        ) : null}
        {relatedScopeCriterion ? (
          <span className="ml-1 inline-block rounded bg-card px-1.5 py-0.5 text-xs text-secondary">
            {expression.relatedScope?.matchMode === "distinct" ? "Must be different" : "May be the same"}
          </span>
        ) : null}
        {hasLegacyAssignment(expression) && !relatedScopeCriterion && (
          <span className="ml-1 text-xs text-secondary">Different performers</span>
        )}
        <div className="flex min-w-0 flex-wrap items-start gap-1 max-sm:flex-col">
          {sortFilterExpressionChildrenForDisplay(presentationChildren, operator)
            .filter(({ child }) => child.group || (child.filter && !isIncompleteExpressionDraft(child.filter)))
            .map(({ child, index }, position) => {
              if (child.group)
                return (
                  <div key={index} className="w-full pl-1 sm:pl-2">
                    <FilterExpressionChipDisplay
                      expression={child.group}
                      criteriaDefinitions={criteriaDefinitions}
                      entityNameMaps={entityNameMaps}
                      metadataServers={metadataServers}
                      ratingOptions={ratingOptions}
                      nested
                      path={[...presentationPath, index]}
                      onEdit={onEdit}
                      onRemove={onRemove}
                      expressionReturnFocusKeys={expressionReturnFocusKeys}
                      hideRootAndOperator={hideRootAndOperator}
                    />
                  </div>
                );
              if (!child.filter || isIncompleteExpressionDraft(child.filter)) return null;
              if (!onEdit)
                return (
                  <ExpressionLeafSummary
                    key={index}
                    filter={child.filter}
                    criteriaDefinitions={criteriaDefinitions}
                    entityNameMaps={entityNameMaps}
                    metadataServers={metadataServers}
                    ratingOptions={ratingOptions}
                  />
                );

              const childPath = [...presentationPath, index];
              const label = filterExpressionLeafAccessibleSummary(
                child.filter,
                criteriaDefinitions,
                entityNameMaps,
                metadataServers,
                ratingOptions,
              );
              const entries = getLogicalFilterEntries(criteriaDefinitions, child.filter);
              const relatedEntry = entries.length === 1 && entries[0].def?.type === "related" ? entries[0] : undefined;
              return (
                <span
                  key={index}
                  className="inline-flex min-w-0 items-stretch overflow-hidden rounded-md border border-border/80 bg-surface max-sm:w-full"
                >
                  {relatedEntry?.def ? (
                    <RelatedExpressionLeafDisplay
                      cardNumber={relatedScopeCriterion ? position + 1 : undefined}
                      contained
                      path={childPath}
                      def={relatedEntry.def}
                      value={child.filter}
                      entityNameMaps={entityNameMaps}
                      metadataServers={metadataServers}
                      ratingOptions={ratingOptions}
                      onEdit={onEdit}
                      expressionReturnFocusKeys={expressionReturnFocusKeys}
                    />
                  ) : (
                    <button
                      type="button"
                      onClick={() => onEdit({ kind: "expression", parentKey: "_filterExpression", path: childPath })}
                      data-simple-return-focus={
                        expressionReturnFocusKeys ? `expression-${childPath.join(".")}` : undefined
                      }
                      className="relative min-w-0 text-left hover:bg-background/40 focus-visible:after:pointer-events-none focus-visible:after:absolute focus-visible:after:inset-0 focus-visible:after:ring-2 focus-visible:after:ring-inset focus-visible:after:ring-accent focus-visible:after:content-['']"
                      aria-label={`Edit filter: ${label}`}
                    >
                      <ExpressionLeafSummary
                        contained
                        filter={child.filter}
                        criteriaDefinitions={criteriaDefinitions}
                        entityNameMaps={entityNameMaps}
                        metadataServers={metadataServers}
                        ratingOptions={ratingOptions}
                      />
                    </button>
                  )}
                  {onRemove ? (
                    <button
                      type="button"
                      onClick={(event) =>
                        onRemove(
                          { kind: "expression", parentKey: "_filterExpression", path: childPath },
                          label,
                          event.currentTarget,
                        )
                      }
                      className="flex w-7 shrink-0 items-center justify-center border-l border-border text-muted hover:bg-red-500/10 hover:text-red-300"
                      title={`Remove filter: ${label}`}
                      aria-label={`Remove filter: ${label}`}
                    >
                      <X className="h-3 w-3" />
                    </button>
                  ) : null}
                </span>
              );
            })
            .flatMap((element, i) =>
              i > 0 && (operator === "AND" || operator === "OR")
                ? [
                    <span
                      key={"join-" + i}
                      className={`self-center rounded px-1.5 py-0.5 text-[11px] font-semibold max-sm:self-start ${presentation.labelClassName}`}
                    >
                      {operator}
                    </span>,
                    element,
                  ]
                : [element],
            )}
        </div>
      </div>
    </div>
  );
}

function filterExpressionAccessibleSummary(
  expression: ChipFilterExpression,
  criteriaDefinitions: CriterionDefinition[],
  entityNameMaps: Record<string, Map<number, string>>,
  metadataServers: MetadataServer[],
  ratingOptions: RatingSystemOptions,
): string {
  const summarizeFilter = (filter: Record<string, unknown>) =>
    getLogicalFilterEntries(criteriaDefinitions, filter)
      .map(({ key, value, endpointValue, def }) => {
        if (def?.type !== "related")
          return `${def?.label ?? relatedFallbackLabel(key)} ${expressionEntrySummary(def, value, endpointValue, entityNameMaps, metadataServers, ratingOptions)}`;
        const related = value && typeof value === "object" ? (value as Record<string, unknown>) : {};
        const nestedCriteria = [...(def.relatedContextCriteria ?? []), ...(def.relatedCriteria?.() ?? [])];
        const nestedObject =
          related.objectFilter && typeof related.objectFilter === "object"
            ? (related.objectFilter as Record<string, unknown>)
            : {};
        const contextObject = Object.fromEntries(
          (def.relatedContextCriteria ?? []).flatMap((criterion) =>
            Object.hasOwn(related, criterion.filterKey) ? [[criterion.filterKey, related[criterion.filterKey]]] : [],
          ),
        );
        const nested = getLogicalFilterEntries(nestedCriteria, { ...contextObject, ...nestedObject }).map(
          ({ key: nestedKey, value: nestedValue, endpointValue: nestedEndpoint, def: nestedDef }) =>
            `${nestedDef?.label ?? relatedFallbackLabel(nestedKey)} ${expressionEntrySummary(nestedDef, nestedValue, nestedEndpoint, entityNameMaps, metadataServers, ratingOptions)}`,
        );
        const q =
          typeof (related.findFilter as { q?: unknown } | undefined)?.q === "string"
            ? (related.findFilter as { q: string }).q.trim()
            : "";
        const separator = related.conditionOperator === "or" ? " OR " : ", ";
        return [
          related.mode === "every"
            ? `Every ${def.label}`
            : related.mode === "none" || related.exclude
              ? `No ${def.label}`
              : def.label,
          [q ? `search ${q}` : "", ...nested].filter(Boolean).join(separator),
        ]
          .filter(Boolean)
          .join(", ");
      })
      .join(", ");
  const operator = getFilterExpressionPresentationOperator(expression);
  const children = getFilterExpressionPresentationChildren(expression)
    .map((child) =>
      child.group
        ? filterExpressionAccessibleSummary(
            child.group,
            criteriaDefinitions,
            entityNameMaps,
            metadataServers,
            ratingOptions,
          )
        : child.filter && !isIncompleteExpressionDraft(child.filter)
          ? summarizeFilter(child.filter)
          : "",
    )
    .filter(Boolean);
  return `${FILTER_EXPRESSION_OPERATOR_PRESENTATION[operator].label} group: ${children.join("; ")}`;
}

function filterExpressionLeafAccessibleSummary(
  filter: Record<string, unknown>,
  criteriaDefinitions: CriterionDefinition[],
  entityNameMaps: Record<string, Map<number, string>>,
  metadataServers: MetadataServer[],
  ratingOptions: RatingSystemOptions,
): string {
  return filterExpressionAccessibleSummary(
    { operator: "AND", children: [{ filter }] },
    criteriaDefinitions,
    entityNameMaps,
    metadataServers,
    ratingOptions,
  ).replace(/^All group: /, "");
}

function RelatedFilterChipGroup({
  parentKey,
  def,
  value,
  entityNameMaps,
  metadataServers,
  ratingOptions,
  onEdit,
  onRemove,
  rovingKeyboardAccess,
  focused,
  onFocus,
  onKeyDown,
  buttonRef,
  removeGroup,
  onGroupRemoved,
  primaryEditAriaLabel,
  compactRelatedMode,
  removable,
}: {
  parentKey: string;
  def: CriterionDefinition;
  value: unknown;
  entityNameMaps: Record<string, Map<number, string>>;
  metadataServers: MetadataServer[];
  ratingOptions: RatingSystemOptions;
  onEdit: (target: FilterChipTarget) => void;
  onRemove: (target: FilterChipTarget) => void;
  rovingKeyboardAccess: boolean;
  focused: boolean;
  onFocus: () => void;
  onKeyDown?: (event: KeyboardEvent<HTMLButtonElement>) => void;
  buttonRef: (element: HTMLButtonElement | null) => void;
  removeGroup: () => void;
  onGroupRemoved: () => void;
  primaryEditAriaLabel?: string;
  compactRelatedMode?: boolean;
  removable: boolean;
}) {
  const related =
    value && typeof value === "object"
      ? (value as {
          findFilter?: { q?: string };
          objectFilter?: Record<string, unknown>;
          mode?: "atLeastOne" | "every" | "none";
          conditionOperator?: "and" | "or";
          exclude?: boolean;
          _savedFilterName?: string;
          _matchAll?: boolean;
        })
      : {};
  const contextCriteria = def.relatedContextCriteria ?? [];
  const nestedCriteria = [...contextCriteria, ...(def.relatedCriteria?.() ?? [])];
  const contextFilter = Object.fromEntries(
    contextCriteria.flatMap((criterion) =>
      Object.hasOwn(related, criterion.filterKey)
        ? [[criterion.filterKey, (related as Record<string, unknown>)[criterion.filterKey]]]
        : [],
    ),
  );
  const nestedEntries = getLogicalFilterEntries(nestedCriteria, { ...contextFilter, ...related.objectFilter });
  const singular =
    def.entityType === "performers"
      ? "performer"
      : def.entityType === "videos"
        ? "video"
        : def.entityType === "audios"
          ? "audio"
          : "item";
  const EntityIcon = def.entityType === "performers" ? Users : def.entityType === "audios" ? Headphones : Film;
  const relationshipMode = related.mode ?? (related.exclude ? "none" : "atLeastOne");
  const conditionWord = related.conditionOperator === "or" ? "any" : "all";
  const modeLabel =
    relationshipMode === "every"
      ? `Every ${singular} matches ${conditionWord}`
      : relationshipMode === "none"
        ? `No ${singular} matches ${conditionWord}`
        : `At least one ${singular} matching ${conditionWord}`;
  const q = related.findFilter?.q?.trim();
  const groupRef = useRef<HTMLDivElement>(null);

  const removeNestedFilter = (target: FilterChipTarget) => {
    onRemove(target);
    window.setTimeout(() => {
      const groupEditButton = groupRef.current?.querySelector<HTMLButtonElement>("button[data-active-filter-key]");
      if (groupEditButton) groupEditButton.focus();
      else onGroupRemoved();
    }, 0);
  };

  const renderNestedChip = (
    key: string,
    label: string,
    displayContent: ReactNode,
    displayValue: string,
    target: FilterChipTarget,
    editable = true,
    showTitle = true,
  ) => (
    <div
      key={key}
      className="flex min-h-[26px] max-w-full items-stretch overflow-hidden rounded-md border border-border/80 bg-surface text-xs text-foreground"
    >
      {editable ? (
        <button
          type="button"
          onClick={() => onEdit(target)}
          className="flex min-w-0 max-w-full flex-wrap items-center gap-1.5 px-2 text-left hover:bg-card"
          title={showTitle ? `${label}: ${displayValue}` : undefined}
          aria-label={`Edit ${singular} filter: ${label}`}
        >
          <EntityIcon className="h-3.5 w-3.5 shrink-0 text-muted" aria-hidden="true" />
          <span className="text-muted">{label}:</span>
          <span className="flex min-w-0 max-w-full flex-wrap items-center">{displayContent}</span>
        </button>
      ) : (
        <span
          className="flex min-w-0 max-w-full flex-wrap items-center gap-1.5 px-2 text-left"
          title={showTitle ? `${label}: ${displayValue}` : undefined}
          aria-label={`${singular} filter: ${label} (read only)`}
        >
          <EntityIcon className="h-3.5 w-3.5 shrink-0 text-muted" aria-hidden="true" />
          <span className="text-muted">{label}:</span>
          <span className="flex min-w-0 max-w-full flex-wrap items-center">{displayContent}</span>
        </span>
      )}
      {removable ? (
        <button
          type="button"
          onClick={() => removeNestedFilter(target)}
          className="flex w-7 shrink-0 items-center justify-center border-l border-border text-muted hover:bg-red-500/10 hover:text-red-300"
          title={`Remove ${singular} filter: ${label}`}
          aria-label={`Remove ${singular} filter: ${label}`}
        >
          <X className="h-3 w-3" />
        </button>
      ) : null}
    </div>
  );

  return (
    <div
      ref={groupRef}
      role="group"
      aria-label={`${def.label} filters`}
      className="flex max-w-full flex-wrap items-center gap-1 rounded-md border border-accent/40 bg-card/70 p-1 text-xs text-foreground"
    >
      <div className="flex min-h-[28px] max-w-full items-stretch overflow-hidden rounded-md bg-accent/10">
        <button
          ref={buttonRef}
          type="button"
          onClick={() => onEdit({ kind: "related", parentKey, facet: "mode" })}
          onFocus={rovingKeyboardAccess ? onFocus : undefined}
          onKeyDown={
            rovingKeyboardAccess
              ? (event) => {
                  if (removable || (event.key !== "Delete" && event.key !== "Backspace")) onKeyDown?.(event);
                }
              : undefined
          }
          tabIndex={rovingKeyboardAccess ? (focused ? 0 : -1) : undefined}
          aria-keyshortcuts={
            rovingKeyboardAccess ? `ArrowLeft ArrowRight Home End${removable ? " Delete Backspace" : ""}` : undefined
          }
          data-active-filter-key={parentKey}
          className="flex min-w-0 items-center gap-1.5 px-2 text-left font-medium hover:bg-accent/10"
          aria-label={primaryEditAriaLabel ?? `Edit filter: ${def.label}`}
        >
          <span>{compactRelatedMode && relationshipMode === "atLeastOne" ? `Match ${conditionWord}` : modeLabel}</span>
          {related._savedFilterName?.trim() ? (
            <span className="truncate font-normal text-muted">· Saved: {related._savedFilterName.trim()}</span>
          ) : null}
        </button>
        {removable ? (
          <button
            type="button"
            tabIndex={rovingKeyboardAccess ? -1 : undefined}
            onClick={removeGroup}
            className="flex w-7 shrink-0 items-center justify-center border-l border-accent/30 text-muted hover:bg-red-500/10 hover:text-red-300"
            title={`Remove filter: ${def.label}`}
            aria-label={`Remove filter: ${def.label}`}
          >
            <X className="h-3 w-3" />
          </button>
        ) : null}
      </div>
      {q
        ? renderNestedChip(`${parentKey}:search`, "Text search", <>“{q}”</>, `“${q}”`, {
            kind: "related",
            parentKey,
            facet: "search",
          })
        : null}
      {related._matchAll
        ? renderNestedChip(`${parentKey}:existence`, `Any ${singular}`, <>Yes</>, "Yes", {
            kind: "related",
            parentKey,
            facet: "existence",
          })
        : null}
      {nestedEntries.map(({ key, value: nestedValue, endpointValue, def: nestedDef }) => {
        const customFieldAggregate = key === "customFieldCriteria" && Array.isArray(nestedValue);
        const label =
          nestedDef?.auxiliaryToggleKey === key
            ? (nestedDef.auxiliaryToggleLabel ?? nestedDef.label)
            : (nestedDef?.label ?? (customFieldAggregate ? "Custom field conditions" : relatedFallbackLabel(key)));
        const nameMap = nestedDef?.entityType ? entityNameMaps[nestedDef.entityType] : undefined;
        const displayValue = customFieldAggregate
          ? `${nestedValue.length} ${nestedValue.length === 1 ? "condition" : "conditions"}`
          : nestedDef?.type === "remoteId"
            ? formatRemoteIdFilterChipValue(nestedValue, endpointValue, metadataServers)
            : nestedDef?.auxiliaryToggleKey === key && typeof nestedValue === "boolean"
              ? nestedValue
                ? "Yes"
                : "No"
              : formatFilterChipValue(nestedDef, nestedValue, nameMap, ratingOptions);
        const displayContent =
          nestedDef?.type === "rating" ? (
            <RatingFilterChipDisplay value={nestedValue} options={ratingOptions} fallback={displayValue} />
          ) : nestedDef?.type === "country" ? (
            <CountryFilterChipDisplay value={nestedValue} fallback={displayValue} />
          ) : nestedDef?.type === "multiId" ? (
            <MultiIdFilterChipDisplay def={nestedDef} value={nestedValue} nameMap={nameMap} fallback={displayValue} />
          ) : (
            displayValue
          );
        return renderNestedChip(
          `${parentKey}:${key}`,
          label,
          displayContent,
          displayValue,
          { kind: "related", parentKey, facet: "criterion", nestedKey: key, nestedCriterionId: nestedDef?.id },
          Boolean(nestedDef),
          nestedDef?.type !== "country",
        );
      })}
    </div>
  );
}

function RelatedExpressionLeafDisplay({
  cardNumber,
  path,
  def,
  value,
  entityNameMaps,
  metadataServers,
  ratingOptions,
  onEdit,
  expressionReturnFocusKeys,
  contained = false,
}: {
  cardNumber?: number;
  path: number[];
  def: CriterionDefinition;
  value: unknown;
  entityNameMaps: Record<string, Map<number, string>>;
  metadataServers: MetadataServer[];
  ratingOptions: RatingSystemOptions;
  onEdit: (target: FilterChipTarget) => void;
  expressionReturnFocusKeys?: boolean;
  contained?: boolean;
}) {
  const leafFilter = value && typeof value === "object" ? (value as Record<string, unknown>) : {};
  const criterionValue = leafFilter[def.filterKey];
  const related =
    criterionValue && typeof criterionValue === "object" ? (criterionValue as Record<string, unknown>) : {};
  const nestedCriteria = [...(def.relatedContextCriteria ?? []), ...(def.relatedCriteria?.() ?? [])];
  const nestedObject =
    related.objectFilter && typeof related.objectFilter === "object"
      ? (related.objectFilter as Record<string, unknown>)
      : {};
  const contextObject = Object.fromEntries(
    (def.relatedContextCriteria ?? []).flatMap((criterion) =>
      Object.hasOwn(related, criterion.filterKey) ? [[criterion.filterKey, related[criterion.filterKey]]] : [],
    ),
  );
  const nestedEntries = getLogicalFilterEntries(nestedCriteria, { ...contextObject, ...nestedObject });
  const singular =
    def.entityType === "performers"
      ? "performer"
      : def.entityType === "videos"
        ? "video"
        : def.entityType === "audios"
          ? "audio"
          : "item";
  const q =
    typeof (related.findFilter as { q?: unknown } | undefined)?.q === "string"
      ? (related.findFilter as { q: string }).q.trim()
      : "";
  const modeLabel =
    related.mode === "every"
      ? `Every ${singular}`
      : related.mode === "none" || related.exclude
        ? `No ${singular}`
        : cardNumber
          ? singular.charAt(0).toUpperCase() + singular.slice(1) + " " + cardNumber
          : def.label;
  return (
    <span className="flex min-w-0 max-w-full flex-wrap items-center gap-1 px-2">
      <button
        type="button"
        onClick={() =>
          onEdit({
            kind: "expression",
            parentKey: "_filterExpression",
            path,
            criterionId: def.id,
            relatedFacet: "mode",
          })
        }
        data-simple-return-focus={expressionReturnFocusKeys ? `expression-${path.join(".")}` : undefined}
        className="text-muted hover:text-foreground"
        aria-label={`Edit filter: ${modeLabel}${related.conditionOperator === "or" ? ", any condition" : ""}`}
      >
        {modeLabel}
        {related.conditionOperator === "or" ? " · any condition" : ""}:
      </button>
      {q ? (
        <button
          type="button"
          onClick={() =>
            onEdit({
              kind: "expression",
              parentKey: "_filterExpression",
              path,
              criterionId: def.id,
              relatedFacet: "search",
            })
          }
          data-simple-return-focus={expressionReturnFocusKeys ? `expression-${path.join(".")}-facet-search` : undefined}
          className={`rounded px-1.5 py-0.5 hover:bg-background/60 ${contained ? "" : "border border-border/80 bg-surface hover:border-accent"}`}
          aria-label={`Edit ${singular} filter: Text search ${q}`}
        >
          Search “{q}”
        </button>
      ) : null}
      {related._matchAll === true && !q && nestedEntries.length === 0 ? (
        <button
          type="button"
          onClick={() =>
            onEdit({
              kind: "expression",
              parentKey: "_filterExpression",
              path,
              criterionId: def.id,
              relatedFacet: "existence",
            })
          }
          data-simple-return-focus={
            expressionReturnFocusKeys ? `expression-${path.join(".")}-facet-existence` : undefined
          }
          className={`rounded px-1.5 py-0.5 hover:bg-background/60 ${contained ? "" : "border border-border/80 bg-surface hover:border-accent"}`}
          aria-label={`Edit ${singular} filter: Any ${singular}`}
        >
          Any related {singular}
        </button>
      ) : null}
      {nestedEntries.map(({ key, value: nestedValue, endpointValue, def: nestedDef }) => {
        const label = nestedDef?.label ?? relatedFallbackLabel(key);
        const nameMap = nestedDef?.entityType ? entityNameMaps[nestedDef.entityType] : undefined;
        const displayValue =
          nestedDef?.type === "remoteId"
            ? formatRemoteIdFilterChipValue(nestedValue, endpointValue, metadataServers)
            : formatFilterChipValue(nestedDef, nestedValue, nameMap, ratingOptions);
        const displayContent = (
          <ExpressionEntryValue
            def={nestedDef}
            value={nestedValue}
            endpointValue={endpointValue}
            entityNameMaps={entityNameMaps}
            metadataServers={metadataServers}
            ratingOptions={ratingOptions}
          />
        );
        return nestedDef ? (
          <button
            key={key}
            type="button"
            onClick={() =>
              onEdit({
                kind: "expression",
                parentKey: "_filterExpression",
                path,
                criterionId: def.id,
                nestedCriterionId: nestedDef?.id,
              })
            }
            data-simple-return-focus={
              expressionReturnFocusKeys ? `expression-${path.join(".")}-nested-${nestedDef.id}` : undefined
            }
            className={`rounded px-1.5 py-0.5 text-left hover:bg-background/60 ${contained ? "" : "border border-border/80 bg-surface hover:border-accent"}`}
            aria-label={`Edit ${singular} filter: ${label} ${displayValue}`}
          >
            <span className="text-muted">{label} </span>
            {displayContent}
          </button>
        ) : (
          <span key={key} className="rounded bg-card px-1.5 py-0.5">
            <span className="text-muted">{label} </span>
            {displayContent}
          </span>
        );
      })}
    </span>
  );
}

function ActiveObjectFilterChipsContent({
  criteriaDefinitions,
  extraChips,
  objectFilter,
  onRemove,
  onEdit,
  onClearAll,
  customFilterSections,
  className = "",
  ariaLabel = "Applied filters",
  entityNameMaps,
  rovingKeyboardAccess = false,
  embeddedInToolbar = false,
  onFocusFallback,
  onFocusKey,
  expressionReturnFocusKeys,
  hideRootAndOperator,
  expressionPathOffset = 0,
  metadataServers,
  primaryEditAriaLabel,
  compactRelatedMode,
  removable = true,
}: ActiveObjectFilterChipsProps & {
  entityNameMaps: Record<string, Map<number, string>>;
  metadataServers: MetadataServer[];
}) {
  const managesRovingKeyboard = rovingKeyboardAccess && !embeddedInToolbar;
  const ratingOptions = useRatingOptions();
  const logicalEntries = useMemo(() => {
    const entries = getLogicalFilterEntries(criteriaDefinitions, objectFilter, customFilterSections);
    const expressionIndex = entries.findIndex((entry) => entry.key === "_filterExpression");
    if (expressionIndex <= 0) return entries;
    return [entries[expressionIndex], ...entries.slice(0, expressionIndex), ...entries.slice(expressionIndex + 1)];
  }, [criteriaDefinitions, customFilterSections, objectFilter]);
  const hasFilterExpression = logicalEntries.some((entry) => entry.key === "_filterExpression");
  const keys = logicalEntries.map((entry) => entry.key);
  const keysSignature = keys.join("\u0000");
  const [focusedKey, setFocusedKey] = useState<string | null>(() => keys[0] ?? null);
  const [announcement, setAnnouncement] = useState("");
  const toolbarRef = useRef<HTMLDivElement>(null);
  const buttonRefs = useRef(new Map<string, HTMLButtonElement>());
  const lastFocusedButtonRef = useRef<HTMLButtonElement | null>(null);
  const pendingRemovalRef = useRef<{ key: string | null; label: string } | null>(null);
  const instructionsId = useId();

  // Keep the roving focus target on a filter that is still active.
  const validFocusedKey = focusedKey && keys.includes(focusedKey) ? focusedKey : (keys[0] ?? null);
  if (validFocusedKey !== focusedKey) {
    setFocusedKey(validFocusedKey);
  }

  useEffect(() => {
    const pending = pendingRemovalRef.current;
    if (!pending) return;
    pendingRemovalRef.current = null;
    setAnnouncement(`Removed ${pending.label} filter. ${keys.length} selected.`);
    if (pending.key) buttonRefs.current.get(pending.key)?.focus();
    else onFocusFallback?.();
  }, [keys.length, keysSignature, onFocusFallback]);

  useEffect(() => {
    if (!managesRovingKeyboard) return;
    const buttons = Array.from(toolbarRef.current?.querySelectorAll<HTMLButtonElement>("button:not(:disabled)") ?? []);
    if (buttons.length === 0) return;
    const activeElement =
      document.activeElement instanceof HTMLButtonElement && toolbarRef.current?.contains(document.activeElement)
        ? document.activeElement
        : undefined;
    const lastFocusedButton =
      lastFocusedButtonRef.current && toolbarRef.current?.contains(lastFocusedButtonRef.current)
        ? lastFocusedButtonRef.current
        : undefined;
    const tabStop =
      activeElement ?? lastFocusedButton ?? (focusedKey ? buttonRefs.current.get(focusedKey) : undefined) ?? buttons[0];
    buttons.forEach((button) => {
      button.tabIndex = button === tabStop ? 0 : -1;
    });
  }, [focusedKey, keysSignature, logicalEntries, managesRovingKeyboard, onClearAll]);
  const targetForKey = (key: string): FilterChipTarget => {
    const path = logicalEntries.find((entry) => entry.key === key)?.expressionPath;
    const effectivePath = path ? [path[0] + expressionPathOffset, ...path.slice(1)] : undefined;
    return effectivePath
      ? { kind: "expression", parentKey: "_filterExpression", path: effectivePath }
      : { kind: "root", key };
  };

  const handleEditKeyDown = (event: KeyboardEvent<HTMLButtonElement>, key: string, label: string) => {
    const index = keys.indexOf(key);
    if (event.key === "Delete" || event.key === "Backspace") {
      event.preventDefault();
      const nextKey = keys[index + 1] ?? keys[index - 1] ?? null;
      if (!nextKey) {
        onRemove(targetForKey(key));
        window.setTimeout(() => onFocusFallback?.(), 0);
        return;
      }
      pendingRemovalRef.current = { key: nextKey, label };
      setFocusedKey(nextKey);
      onRemove(targetForKey(key));
      window.setTimeout(() => onFocusKey?.(nextKey), 0);
    }
  };

  const removeFilter = (key: string, label: string) => {
    const index = keys.indexOf(key);
    const nextKey = keys[index + 1] ?? keys[index - 1] ?? null;
    if (!nextKey) {
      onRemove(targetForKey(key));
      window.setTimeout(() => onFocusFallback?.(), 0);
      return;
    }
    pendingRemovalRef.current = { key: nextKey, label };
    setFocusedKey(nextKey);
    onRemove(targetForKey(key));
    window.setTimeout(() => onFocusKey?.(nextKey), 0);
  };

  const removeExpressionFilter = (
    target: Extract<FilterChipTarget, { kind: "expression" }>,
    label: string,
    button: HTMLButtonElement,
  ) => {
    const buttons = Array.from(toolbarRef.current?.querySelectorAll<HTMLButtonElement>("button:not(:disabled)") ?? []);
    const removedIndex = buttons.indexOf(button);
    setAnnouncement(`Removed ${label} filter.`);
    onRemove(target);
    window.setTimeout(() => {
      const remainingButtons = Array.from(
        toolbarRef.current?.querySelectorAll<HTMLButtonElement>("button:not(:disabled)") ?? [],
      );
      const fallback = remainingButtons[Math.min(Math.max(0, removedIndex), remainingButtons.length - 1)];
      if (fallback) fallback.focus();
      else onFocusFallback?.();
    }, 0);
  };

  return (
    <div
      ref={toolbarRef}
      className={`relative mx-1 mt-2 flex flex-wrap items-center gap-1 rounded-lg border border-border bg-surface/50 p-1 [&_button:focus-visible]:relative [&_button:focus-visible]:z-10 [&_button:focus-visible]:bg-accent/25 [&_button:focus-visible]:outline-none [&_button:focus-visible]:ring-2 [&_button:focus-visible]:ring-inset [&_button:focus-visible]:ring-accent ${className}`}
      role={embeddedInToolbar ? undefined : rovingKeyboardAccess ? "toolbar" : "region"}
      aria-label={embeddedInToolbar ? undefined : ariaLabel}
      aria-orientation={!embeddedInToolbar && rovingKeyboardAccess ? "horizontal" : undefined}
      aria-describedby={!embeddedInToolbar && rovingKeyboardAccess ? instructionsId : undefined}
      onFocusCapture={
        managesRovingKeyboard
          ? (event) => {
              const target = event.target;
              if (!(target instanceof HTMLButtonElement)) return;
              lastFocusedButtonRef.current = target;
              const buttons = Array.from(
                toolbarRef.current?.querySelectorAll<HTMLButtonElement>("button:not(:disabled)") ?? [],
              );
              buttons.forEach((button) => {
                button.tabIndex = button === target ? 0 : -1;
              });
            }
          : undefined
      }
      onKeyDownCapture={
        managesRovingKeyboard
          ? (event) => {
              if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
              const buttons = Array.from(
                toolbarRef.current?.querySelectorAll<HTMLButtonElement>("button:not(:disabled)") ?? [],
              );
              const current = event.target instanceof HTMLButtonElement ? event.target : undefined;
              const index = current ? buttons.indexOf(current) : -1;
              if (index < 0 || buttons.length === 0) return;
              const nextIndex =
                event.key === "Home"
                  ? 0
                  : event.key === "End"
                    ? buttons.length - 1
                    : event.key === "ArrowRight"
                      ? (index + 1) % buttons.length
                      : (index - 1 + buttons.length) % buttons.length;
              event.preventDefault();
              event.stopPropagation();
              buttons[nextIndex].focus();
            }
          : undefined
      }
    >
      {rovingKeyboardAccess && !embeddedInToolbar ? (
        <span id={instructionsId} className="sr-only">
          Use Left and Right Arrow to move between filter parts, Enter to edit or remove, and Delete or Backspace on a
          filter label to remove that filter.
        </span>
      ) : null}
      {logicalEntries.map(({ key, value, endpointValue, customSection, def, expressionPath }) => {
        const isAuxiliaryToggle = def?.auxiliaryToggleKey === key;
        const isFilterExpression = key === "_filterExpression";
        const isExpressionLeaf = Boolean(expressionPath);
        const effectiveExpressionPath = expressionPath
          ? [expressionPath[0] + expressionPathOffset, ...expressionPath.slice(1)]
          : undefined;
        const label = isFilterExpression
          ? "Combine Filters"
          : (customSection?.label ?? (isAuxiliaryToggle ? def?.auxiliaryToggleLabel : undefined) ?? def?.label ?? key);
        if (!isExpressionLeaf && !customSection && def?.type === "related") {
          return (
            <RelatedFilterChipGroup
              key={key}
              parentKey={key}
              def={def}
              value={value}
              entityNameMaps={entityNameMaps}
              metadataServers={metadataServers}
              ratingOptions={ratingOptions}
              onEdit={onEdit}
              onRemove={onRemove}
              rovingKeyboardAccess={managesRovingKeyboard}
              focused={focusedKey === key || (!focusedKey && key === keys[0])}
              onFocus={() => setFocusedKey(key)}
              onKeyDown={
                rovingKeyboardAccess
                  ? (event) => {
                      if (removable || (event.key !== "Delete" && event.key !== "Backspace"))
                        handleEditKeyDown(event, key, label);
                    }
                  : undefined
              }
              buttonRef={(element) => {
                if (element) buttonRefs.current.set(key, element);
                else buttonRefs.current.delete(key);
              }}
              removeGroup={() => (rovingKeyboardAccess ? removeFilter(key, label) : onRemove({ kind: "root", key }))}
              onGroupRemoved={() => {
                const index = keys.indexOf(key);
                const nextKey = keys[index + 1] ?? keys[index - 1] ?? null;
                if (nextKey) {
                  setFocusedKey(nextKey);
                  buttonRefs.current.get(nextKey)?.focus();
                  onFocusKey?.(nextKey);
                } else {
                  onFocusFallback?.();
                }
              }}
              primaryEditAriaLabel={primaryEditAriaLabel}
              compactRelatedMode={compactRelatedMode}
              removable={removable}
            />
          );
        }
        const nameMap = def?.entityType ? entityNameMaps[def.entityType] : undefined;
        const expressionLeafCount = isFilterExpression ? countFilterExpressionLeaves(value) : 0;
        const expressionLeaf = isExpressionLeaf
          ? { operator: "AND" as const, children: [{ filter: value as Record<string, unknown> }] }
          : undefined;
        const displayValue = isExpressionLeaf
          ? filterExpressionAccessibleSummary(
              expressionLeaf!,
              criteriaDefinitions,
              entityNameMaps,
              metadataServers,
              ratingOptions,
            ).replace(/^All group: /, "")
          : isFilterExpression
            ? `${expressionLeafCount} ${expressionLeafCount === 1 ? "condition" : "conditions"}`
            : def?.type === "remoteId"
              ? formatRemoteIdFilterChipValue(value, endpointValue, metadataServers)
              : (customSection?.summarize?.(value) ??
                (isAuxiliaryToggle && typeof value === "boolean"
                  ? value
                    ? "Yes"
                    : "No"
                  : formatFilterChipValue(def, value, nameMap, ratingOptions)));
        const displayContent = isExpressionLeaf ? (
          <ExpressionLeafSummary
            compact
            filter={value as Record<string, unknown>}
            criteriaDefinitions={criteriaDefinitions}
            entityNameMaps={entityNameMaps}
            metadataServers={metadataServers}
            ratingOptions={ratingOptions}
          />
        ) : isFilterExpression ? null : !customSection && def?.type === "rating" ? (
          <RatingFilterChipDisplay value={value} options={ratingOptions} fallback={displayValue} />
        ) : !customSection && def?.type === "country" ? (
          <CountryFilterChipDisplay value={value} fallback={displayValue} />
        ) : !customSection && def?.type === "multiId" ? (
          <MultiIdFilterChipDisplay def={def} value={value} nameMap={nameMap} fallback={displayValue} />
        ) : (
          displayValue
        );
        if (isFilterExpression) {
          return (
            <div key={key} className="group flex w-full min-w-0 items-stretch text-xs text-foreground">
              <div
                ref={(element) => {
                  if (element) buttonRefs.current.set(key, element.querySelector("button")!);
                  else buttonRefs.current.delete(key);
                }}
                data-active-filter-key={key}
                className="w-full min-w-0"
              >
                <FilterExpressionChipDisplay
                  expression={value as ChipFilterExpression}
                  criteriaDefinitions={criteriaDefinitions}
                  entityNameMaps={entityNameMaps}
                  metadataServers={metadataServers}
                  ratingOptions={ratingOptions}
                  onEdit={onEdit}
                  onRemove={removable ? removeExpressionFilter : undefined}
                  expressionReturnFocusKeys={expressionReturnFocusKeys}
                  hideRootAndOperator={hideRootAndOperator}
                />
              </div>
            </div>
          );
        }
        if (isExpressionLeaf && def?.type === "related") {
          return (
            <div
              key={key}
              className="group flex min-h-[26px] max-w-full items-stretch overflow-hidden rounded-md border border-border bg-card text-xs text-foreground transition-colors hover:border-accent"
            >
              <RelatedExpressionLeafDisplay
                path={effectiveExpressionPath!}
                def={def}
                value={value}
                entityNameMaps={entityNameMaps}
                metadataServers={metadataServers}
                ratingOptions={ratingOptions}
                onEdit={onEdit}
                expressionReturnFocusKeys={expressionReturnFocusKeys}
              />
              {removable ? (
                <button
                  type="button"
                  onClick={() =>
                    onRemove({ kind: "expression", parentKey: "_filterExpression", path: effectiveExpressionPath! })
                  }
                  className="flex w-7 items-center justify-center border-l border-border text-muted hover:bg-red-500/10 hover:text-red-300"
                  title={`Remove filter: ${label}`}
                  aria-label={`Remove filter: ${label}`}
                >
                  <X className="h-3 w-3" />
                </button>
              ) : null}
            </div>
          );
        }
        return (
          <div
            key={key}
            className="group flex min-h-[26px] max-w-full items-stretch overflow-hidden rounded-md border border-border bg-card text-xs text-foreground transition-colors hover:border-accent"
          >
            <button
              ref={(element) => {
                if (element) buttonRefs.current.set(key, element);
                else buttonRefs.current.delete(key);
              }}
              type="button"
              onClick={() =>
                onEdit(
                  isExpressionLeaf
                    ? { kind: "expression", parentKey: "_filterExpression", path: effectiveExpressionPath! }
                    : { kind: "root", key },
                )
              }
              onFocus={managesRovingKeyboard ? () => setFocusedKey(key) : undefined}
              onKeyDown={
                rovingKeyboardAccess
                  ? (event) => {
                      if (removable || (event.key !== "Delete" && event.key !== "Backspace"))
                        handleEditKeyDown(event, key, label);
                    }
                  : undefined
              }
              tabIndex={
                managesRovingKeyboard ? (focusedKey === key || (!focusedKey && key === keys[0]) ? 0 : -1) : undefined
              }
              aria-keyshortcuts={
                rovingKeyboardAccess
                  ? `ArrowLeft ArrowRight Home End${removable ? " Delete Backspace" : ""}`
                  : undefined
              }
              data-active-filter-key={key}
              className="flex min-w-0 max-w-full flex-wrap items-center gap-1 px-2 text-left"
              title={
                !isFilterExpression && !isExpressionLeaf && def?.type === "country"
                  ? undefined
                  : `${label}: ${displayValue}`
              }
              aria-label={
                primaryEditAriaLabel ??
                (isFilterExpression
                  ? `Edit filter: ${label}. ${filterExpressionAccessibleSummary(value as ChipFilterExpression, criteriaDefinitions, entityNameMaps, metadataServers, ratingOptions)}`
                  : isExpressionLeaf
                    ? `Edit filter: ${label}. ${displayValue}`
                    : `Edit filter: ${label}`)
              }
            >
              <span className="text-muted">{label}:</span>
              <span className="flex min-w-0 max-w-full flex-wrap items-center">{displayContent}</span>
            </button>
            {removable ? (
              <button
                type="button"
                tabIndex={managesRovingKeyboard ? -1 : undefined}
                onClick={() =>
                  rovingKeyboardAccess
                    ? removeFilter(key, label)
                    : onRemove(
                        isExpressionLeaf
                          ? { kind: "expression", parentKey: "_filterExpression", path: effectiveExpressionPath! }
                          : { kind: "root", key },
                      )
                }
                className="flex w-7 items-center justify-center border-l border-border text-muted hover:bg-red-500/10 hover:text-red-300"
                title={`Remove filter: ${label}`}
                aria-label={`Remove filter: ${label}`}
              >
                <X className="h-3 w-3" />
              </button>
            ) : null}
          </div>
        );
      })}
      {extraChips?.map((chip) => (
        <div
          key={`extra-${chip.key}`}
          data-extra-filter-key={chip.key}
          className="group flex min-h-[26px] max-w-full items-stretch overflow-hidden rounded-md border border-border bg-card text-xs text-foreground"
        >
          <span
            className="flex min-w-0 max-w-full flex-wrap items-center gap-1 px-2 text-left"
            title={`${chip.label}: ${chip.value}`}
          >
            <span className="text-muted">{chip.label}:</span>
            <span className="flex min-w-0 max-w-full flex-wrap items-center">{chip.value}</span>
          </span>
          {removable ? (
            <button
              type="button"
              tabIndex={managesRovingKeyboard ? -1 : undefined}
              onClick={chip.onRemove}
              className="flex w-7 items-center justify-center border-l border-border text-muted hover:bg-red-500/10 hover:text-red-300"
              title={`Remove filter: ${chip.label}`}
              aria-label={`Remove filter: ${chip.label}`}
            >
              <X className="h-3 w-3" />
            </button>
          ) : null}
        </div>
      ))}
      {onClearAll ? (
        <button
          type="button"
          tabIndex={managesRovingKeyboard ? -1 : undefined}
          onClick={onClearAll}
          aria-keyshortcuts={rovingKeyboardAccess ? "ArrowLeft ArrowRight Home" : undefined}
          className={
            hasFilterExpression
              ? "absolute right-1 top-1 z-10 h-6 rounded-md border border-border/80 bg-surface/95 px-2 text-xs font-medium text-muted shadow-sm hover:bg-red-500/10 hover:text-red-300"
              : "h-[26px] rounded-md px-2 text-xs font-medium text-muted hover:bg-red-500/10 hover:text-red-300"
          }
        >
          Clear all
        </button>
      ) : null}
      <span className="sr-only" role="status" aria-live="polite">
        {announcement}
      </span>
    </div>
  );
}
