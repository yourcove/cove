import type { CriterionDefinition } from "../components/filterCriteriaTypes";
import type { FilterExpression, SavedFilter } from "../api/types";
import { FILTER_EXPRESSION_STATE_KEY, splitFilterExpression } from "./filterExpressionTree";

type Criteria = Record<string, unknown>;

// Preserve a snapshot for operations that need a separate group after applying.
export type SavedGroup = FilterExpression & {
  _savedFilter: { id: number; name: string; excluded?: boolean; any?: boolean };
};

function isRecord(value: unknown): value is Criteria {
  return !!value && typeof value === "object" && !Array.isArray(value);
}

function validGroup(group: unknown): group is FilterExpression {
  return (
    isRecord(group) &&
    ["AND", "OR", "NOT", "JUST_ONE"].includes(String(group.operator)) &&
    Array.isArray(group.children) &&
    group.children.length > 0 &&
    (group.operator !== "NOT" || group.children.length === 1) &&
    group.children.every(
      (child) =>
        isRecord(child) &&
        (isRecord(child.filter) ? child.group == null : child.filter == null && validGroup(child.group)),
    )
  );
}

export function savedGroup(filter: SavedFilter): SavedGroup | null {
  try {
    const find = JSON.parse(filter.findFilter || "{}");
    const criteria = JSON.parse(filter.objectFilter || "{}");
    if (!isRecord(find) || !isRecord(criteria)) return null;
    const { objectFilter, filterExpression } = splitFilterExpression(criteria);
    // Compilation groups are a video display option.
    delete objectFilter.includeCompilationGroups;
    if (filter.mode === "segments" && (objectFilter.derivedSpanQuery || filterExpression)) return null;
    if (filterExpression && !validGroup(filterExpression)) return null;
    if (typeof find.q === "string" && find.q.trim()) objectFilter.searchText = find.q;
    const children: FilterExpression["children"] = [];
    if (Object.keys(objectFilter).length) children.push({ filter: objectFilter });
    if (filterExpression?.children.length) children.push({ group: filterExpression });
    if (!children.length) return null;
    return { operator: "AND", children, _savedFilter: { id: filter.id, name: filter.name } };
  } catch {
    return null;
  }
}

export function editableComposition(
  current: Criteria,
  criteria: CriterionDefinition[] = [],
  supportsExpressions = false,
) {
  const { base, groups } = splitComposition(current);
  const repeatableKeys = new Set(
    criteria
      .filter(
        (c) =>
          supportsExpressions &&
          c.expressionSupported !== false &&
          !c.secondaryFilterKey &&
          !c.auxiliaryToggleKey &&
          !c.customFieldKey &&
          c.type !== "remoteId",
      )
      .map((c) => c.filterKey),
  );
  // Older URLs stored even simple parameters as groups. Read their snapshots
  // into the same editor without changing the URL until the user applies.
  return { ...mergeSavedParameters(base, groups, repeatableKeys), repeatableKeys };
}

// Match all copies parameters into the same state as the Filters dialog. Keep
// alternatives and exclusions grouped so their boolean scope stays intact.
export function mergeSavedParameters(base: Criteria, groups: SavedGroup[], repeatableKeys: Set<string>) {
  if (!groups.length || groups.some((g) => g._savedFilter.any)) return { base, groups };
  const { objectFilter, filterExpression } = splitFilterExpression(base);
  const children: FilterExpression["children"] = filterExpression ? [{ group: filterExpression }] : [];
  const remaining: SavedGroup[] = [];
  for (const group of groups) {
    if (group._savedFilter.excluded) {
      remaining.push(group);
      continue;
    }
    const { searchText, ...params } = group.children.find((child) => child.filter)?.filter ?? {};
    const repeated = Object.keys(params).filter(
      (key) => Object.hasOwn(objectFilter, key) && JSON.stringify(objectFilter[key]) !== JSON.stringify(params[key]),
    );
    // A list without repeatable conditions must still enforce both values.
    if (repeated.some((key) => !repeatableKeys.has(key))) {
      remaining.push(group);
      continue;
    }
    for (const key of repeated) {
      children.push({ filter: { [key]: params[key] } });
      delete params[key];
    }
    for (const [key, value] of Object.entries(params)) if (key !== "__proto__") objectFilter[key] = value;
    for (const child of group.children) if (child.group) children.push(child);
    if (searchText) remaining.push({ ...group, children: [{ filter: { searchText } }] });
  }
  if (children.length)
    objectFilter[FILTER_EXPRESSION_STATE_KEY] =
      children.length === 1 && children[0].group ? children[0].group : { operator: "AND", children };
  return { base: objectFilter, groups: remaining };
}

// Only move a standalone saved search to the list search box. A scoped
// search that still has other conditions must keep them together.
export function standaloneSearch(groups: SavedGroup[], searchMode = "text") {
  if (searchMode !== "text" || groups.length !== 1) return;
  const [{ _savedFilter, children }] = groups;
  if (_savedFilter.any || _savedFilter.excluded || children.length !== 1) return;
  const leaf = children[0].filter;
  if (leaf && Object.keys(leaf).length === 1 && typeof leaf.searchText === "string") return leaf.searchText;
}

export function composeFilters(base: Criteria, groups: SavedGroup[]): Criteria {
  if (!groups.length) return base;
  const { objectFilter, filterExpression } = splitFilterExpression(base);
  const children: FilterExpression["children"] = [];
  if (filterExpression?.children.length) children.push({ group: filterExpression });
  const included = groups.filter((group) => !group._savedFilter.excluded).map((group) => ({ group }));
  if (included.length && groups[0]._savedFilter.any) {
    children.push({ group: { operator: "OR", children: included } });
  } else children.push(...included);
  for (const group of groups) {
    if (group._savedFilter.excluded) children.push({ group: { operator: "NOT", children: [{ group }] } });
  }
  return { ...objectFilter, [FILTER_EXPRESSION_STATE_KEY]: { operator: "AND", children } };
}

function named(group: FilterExpression | undefined): group is SavedGroup {
  const identity = (group as SavedGroup | undefined)?._savedFilter;
  return !!identity && Number.isInteger(identity.id) && typeof identity.name === "string";
}

export function splitComposition(current: Criteria): { base: Criteria; groups: SavedGroup[] } {
  const ordinary = { base: current, groups: [] };
  const { objectFilter, filterExpression } = splitFilterExpression(current);
  if (filterExpression?.operator !== "AND" || !Array.isArray(filterExpression.children)) return ordinary;
  const groups: SavedGroup[] = [];
  for (const [index, child] of filterExpression.children.entries()) {
    if (!child?.group || child.filter) return ordinary;
    const group = child.group;
    if (named(group)) groups.push(group);
    else if (
      group.operator === "OR" &&
      group.children?.length &&
      group.children.every((item) => named(item?.group) && item.group._savedFilter.any)
    ) {
      for (const item of group.children) groups.push(item.group as SavedGroup);
    } else if (
      group.operator === "NOT" &&
      group.children?.length === 1 &&
      named(group.children[0]?.group) &&
      group.children[0].group._savedFilter.excluded
    ) {
      groups.push(group.children[0].group);
    } else if (index === 0) objectFilter[FILTER_EXPRESSION_STATE_KEY] = group;
    else return ordinary;
  }
  return groups.length ? { base: objectFilter, groups } : ordinary;
}

export function savedChips(groups: SavedGroup[], remove: (group: SavedGroup) => void) {
  return groups.map((group) => ({
    key: "saved-" + group._savedFilter.id,
    label: group._savedFilter.excluded ? "Exclude" : group._savedFilter.any ? "Match any" : "Saved filter",
    removeLabel: group._savedFilter.name,
    value: group._savedFilter.name,
    onRemove: () => remove(group),
  }));
}

// Mirror the API limits so an oversized selection can be corrected before applying.
export function withinExpressionLimits(filter: Criteria) {
  let leaves = 0;
  const fits = (group: FilterExpression, depth: number): boolean =>
    depth <= 8 && group.children.every((child) => (child.group ? fits(child.group, depth + 1) : ++leaves <= 100));
  const { filterExpression } = splitFilterExpression(filter);
  return !filterExpression || (validGroup(filterExpression) && fits(filterExpression, 1));
}
