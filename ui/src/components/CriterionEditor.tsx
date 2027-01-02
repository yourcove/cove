import { useMemo } from "react";
import { useQuery } from "@tanstack/react-query";
import type {
  AiAnalysisCriterion,
  BoolCriterion,
  CriterionModifier,
  DateCriterion,
  FingerprintCriterion,
  IntCriterion,
  MultiIdCriterion,
  StringCriterion,
  TagDurationCriterion,
  TimestampCriterion,
} from "../api/types";
import { MultiIdEditor } from "./MultiIdFilterEditor";
import {
  BoolEditor,
  CountryEditor,
  DateEditor,
  EnumEditor,
  HashEditor,
  MultiEnumEditor,
  NumberEditor,
  PathEditor,
  RatingFilterEditor,
  RemoteIdFilterEditor,
  StringEditor,
  TimestampEditor,
} from "./PrimitiveCriterionEditors";
import { TagDurationEditor } from "./TagDurationFilterEditor";
import { AiAnalysisEditor } from "./AiAnalysisFilterEditor";
import type { CriterionDefinition, CriterionType } from "./filterCriteriaTypes";
import { supportsRelativeDateInput } from "./filterCriterionState";

const TYPE_MODIFIERS: Record<CriterionType, CriterionModifier[]> = {
  string: ["EQUALS", "NOT_EQUALS", "INCLUDES", "EXCLUDES", "MATCHES_REGEX", "NOT_MATCHES_REGEX", "IS_NULL", "NOT_NULL"],
  country: [
    "EQUALS",
    "NOT_EQUALS",
    "INCLUDES",
    "EXCLUDES",
    "MATCHES_REGEX",
    "NOT_MATCHES_REGEX",
    "IS_NULL",
    "NOT_NULL",
  ],
  path: [
    "UNDER_PATH",
    "NOT_UNDER_PATH",
    "EQUALS",
    "NOT_EQUALS",
    "INCLUDES",
    "EXCLUDES",
    "MATCHES_REGEX",
    "NOT_MATCHES_REGEX",
    "IS_NULL",
    "NOT_NULL",
  ],
  remoteId: [
    "EQUALS",
    "NOT_EQUALS",
    "INCLUDES",
    "EXCLUDES",
    "MATCHES_REGEX",
    "NOT_MATCHES_REGEX",
    "IS_NULL",
    "NOT_NULL",
  ],
  hash: ["EQUALS", "NOT_EQUALS", "INCLUDES", "EXCLUDES", "MATCHES_REGEX", "NOT_MATCHES_REGEX", "IS_NULL", "NOT_NULL"],
  number: ["EQUALS", "NOT_EQUALS", "GREATER_THAN", "LESS_THAN", "BETWEEN", "NOT_BETWEEN", "IS_NULL", "NOT_NULL"],
  bool: ["EQUALS"],
  date: ["EQUALS", "NOT_EQUALS", "GREATER_THAN", "LESS_THAN", "BETWEEN", "NOT_BETWEEN", "IS_NULL", "NOT_NULL"],
  timestamp: ["EQUALS", "NOT_EQUALS", "GREATER_THAN", "LESS_THAN", "BETWEEN", "NOT_BETWEEN", "IS_NULL", "NOT_NULL"],
  duration: ["EQUALS", "NOT_EQUALS", "GREATER_THAN", "LESS_THAN", "BETWEEN", "NOT_BETWEEN"],
  tagDuration: ["EQUALS", "NOT_EQUALS", "GREATER_THAN", "LESS_THAN", "BETWEEN", "NOT_BETWEEN"],
  aiAnalysis: [],
  careerLength: ["EQUALS", "NOT_EQUALS", "GREATER_THAN", "LESS_THAN", "BETWEEN", "NOT_BETWEEN"],
  rating: ["EQUALS", "NOT_EQUALS", "GREATER_THAN", "LESS_THAN", "BETWEEN", "NOT_BETWEEN", "IS_NULL", "NOT_NULL"],
  resolution: ["EQUALS", "NOT_EQUALS", "GREATER_THAN", "LESS_THAN"],
  multiId: ["INCLUDES", "INCLUDES_ALL", "EXCLUDES", "EXCLUDES_ALL", "IS_NULL", "NOT_NULL"],
  enum: ["EQUALS", "NOT_EQUALS", "IS_NULL", "NOT_NULL"],
  related: [],
};

export function CriterionEditor({
  criterion,
  value,
  auxiliaryToggleChecked,
  onAuxiliaryToggleChange,
  onChange,
}: {
  criterion: CriterionDefinition;
  value: unknown;
  auxiliaryToggleChecked?: boolean;
  onAuxiliaryToggleChange?: (checked: boolean) => void;
  onChange: (v: unknown) => void;
}) {
  const { type, entityType } = criterion;
  const modifiers = criterion.modifiers ?? TYPE_MODIFIERS[type];

  switch (type) {
    case "related":
      return null;
    case "bool":
      return <BoolEditor value={value as BoolCriterion | undefined} onChange={onChange} />;
    case "rating":
      return <RatingFilterEditor value={value as IntCriterion | undefined} onChange={onChange} modifiers={modifiers} />;
    case "number":
    case "duration":
    case "careerLength":
    case "resolution":
      return (
        <NumberEditor
          value={value as IntCriterion | undefined}
          onChange={onChange}
          type={type}
          modifiers={modifiers}
          defaultModifier={criterion.defaultModifier}
          min={criterion.min}
          max={criterion.max}
          step={criterion.step}
          hint={criterion.hint}
          auxiliaryToggleLabel={criterion.auxiliaryToggleLabel}
          auxiliaryToggleChecked={auxiliaryToggleChecked}
          onAuxiliaryToggleChange={onAuxiliaryToggleChange}
        />
      );
    case "tagDuration":
      return (
        <TagDurationEditor
          value={value as TagDurationCriterion | undefined}
          onChange={onChange}
          modifiers={modifiers}
        />
      );
    case "aiAnalysis":
      return (
        <AiAnalysisEditor
          value={value as AiAnalysisCriterion | undefined}
          onChange={onChange}
          targetType={criterion.aiTargetType ?? "video"}
        />
      );
    case "hash":
      return (
        <HashEditor
          value={value as FingerprintCriterion | undefined}
          onChange={onChange}
          modifiers={modifiers}
          options={criterion.options ?? []}
        />
      );
    case "string":
      return <StringEditor value={value as StringCriterion | undefined} onChange={onChange} modifiers={modifiers} />;
    case "country":
      return <CountryEditor value={value as StringCriterion | undefined} onChange={onChange} modifiers={modifiers} />;
    case "path":
      return <PathEditor value={value as StringCriterion | undefined} onChange={onChange} modifiers={modifiers} />;
    case "remoteId":
      return (
        <RemoteIdFilterEditor
          value={value as (StringCriterion & { endpoint?: string }) | undefined}
          onChange={onChange}
          modifiers={modifiers}
        />
      );
    case "enum":
      if (criterion.loadOptions && !criterion.multiSelectOptions) {
        return (
          <LoadedEnumEditor
            criterion={criterion}
            loadOptions={criterion.loadOptions}
            value={value as StringCriterion | undefined}
            onChange={onChange}
            modifiers={modifiers}
          />
        );
      }
      return criterion.multiSelectOptions ? (
        <MultiEnumEditor
          value={value as StringCriterion | undefined}
          onChange={onChange}
          options={criterion.options ?? []}
        />
      ) : (
        <EnumEditor
          value={value as StringCriterion | undefined}
          onChange={onChange}
          options={criterion.options ?? []}
          modifiers={modifiers}
        />
      );
    case "date":
      return (
        <DateEditor
          allowRelative={supportsRelativeDateInput(criterion)}
          value={value as DateCriterion | undefined}
          onChange={onChange}
          modifiers={modifiers}
        />
      );
    case "timestamp":
      return (
        <TimestampEditor
          allowRelative={supportsRelativeDateInput(criterion)}
          dateFirst={supportsRelativeDateInput(criterion)}
          value={value as TimestampCriterion | undefined}
          onChange={onChange}
          modifiers={modifiers}
        />
      );
    case "multiId":
      // Images and segments are only a related-criterion target and have no ID picker.
      if (entityType === "segments" || entityType === "images") return null;
      return (
        <MultiIdEditor
          value={value as MultiIdCriterion | undefined}
          onChange={onChange}
          entityType={entityType!}
          modifiers={modifiers}
          hierarchyToggleLabel={criterion.hierarchyToggleLabel}
          groupFilterHost={criterion.groupFilterHost}
        />
      );
    default:
      return null;
  }
}

// An enum criterion whose options come from the library, such as segment sources. A stored value
// that is not among the loaded options stays selectable under its formatted name.
function LoadedEnumEditor({
  criterion,
  loadOptions,
  value,
  onChange,
  modifiers,
}: {
  criterion: CriterionDefinition;
  loadOptions: NonNullable<CriterionDefinition["loadOptions"]>;
  value?: StringCriterion;
  onChange: (v: unknown) => void;
  modifiers: CriterionModifier[];
}) {
  const { data: loaded = [] } = useQuery({
    queryKey: loadOptions.queryKey,
    queryFn: loadOptions.load,
    staleTime: 60_000,
  });
  const options = useMemo(() => {
    const merged = [...(criterion.options ?? []), ...loaded];
    const current = value?.value;
    if (current && !merged.some((option) => option.value === current)) {
      merged.push({ value: current, label: criterion.formatOptionValue?.(current) ?? current });
    }
    return merged;
  }, [criterion, loaded, value?.value]);
  return <EnumEditor value={value} onChange={onChange} options={options} modifiers={modifiers} />;
}
