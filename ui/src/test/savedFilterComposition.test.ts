import { buildSpanSearchRequest } from "../pages/segments/useDerivedSpansQuery";
import { segmentRequestForCriteria } from "../pages/segments/useRawSegmentsQuery";
import { readRawSegmentListFilter } from "../pages/segments/rawSegmentFilter";
import { describe, expect, it } from "vitest";
import {
  editableComposition,
  mergeSavedParameters,
  standaloneSearch,
  composeFilters,
  savedGroup,
  splitComposition,
  withinExpressionLimits,
} from "../utils/savedFilterComposition";

describe("saved filter composition", () => {
  it("opens legacy named groups as editable fields and preserves repeated conditions", () => {
    const title = (value: string) => ({ titleCriterion: { modifier: "INCLUDES", value } });
    const a = title("first"),
      b = title("second");
    const groups = [a, b].map((obj, id) =>
      savedGroup({ id, name: "Rule", mode: "videos", objectFilter: JSON.stringify(obj) })!,
    );
    const original = composeFilters({ organizedCriterion: { value: true } }, groups);
    const result = editableComposition(
      original,
      [{ id: "title", label: "Title", type: "string", filterKey: "titleCriterion" }],
      true,
    );
    expect(result.groups).toEqual([]);
    expect(result.base).toEqual({
      organizedCriterion: { value: true },
      ...a,
      _filterExpression: { operator: "AND", children: [{ filter: b }] },
    });
    expect(mergeSavedParameters(a, [groups[0]], new Set())).toEqual({ base: a, groups: [] });
    expect(splitComposition(original).groups).toEqual(groups);
    const excluded = { ...groups[1], _savedFilter: { ...groups[1]._savedFilter, excluded: true } };
    expect(mergeSavedParameters({}, [excluded, groups[0]], new Set())).toEqual({ base: a, groups: [excluded] });
  });
  it("moves only a standalone search to an empty search box and retains unsupported collisions", () => {
    const group = savedGroup({
      id: 1,
      name: "Search",
      mode: "videos",
      findFilter: '{"q":"festival"}',
      objectFilter: '{"rating":2}',
    })!;
    const merged = mergeSavedParameters({}, [group], new Set());
    expect(merged.base).toEqual({ rating: 2 });
    expect(standaloneSearch(merged.groups)).toBe("festival");
    expect(standaloneSearch(merged.groups, "visual")).toBeUndefined();
    const conflict = mergeSavedParameters({ rating: 4 }, [group], new Set());
    expect(conflict).toEqual({ base: { rating: 4 }, groups: [group] });
    expect(standaloneSearch(conflict.groups)).toBeUndefined();
    expect(standaloneSearch([...merged.groups, ...merged.groups])).toBeUndefined();
  });
  it("keeps saved segment searches and descendant video tags independent of page search", () => {
    const groups = ["first", "second"].map((q, id) =>
      savedGroup({
        id: id + 1,
        name: q,
        mode: "segments",
        findFilter: JSON.stringify({ q }),
        objectFilter: JSON.stringify({ videoTagsCriterion: { value: [id + 5], modifier: "INCLUDES", depth: -1 } }),
      })!,
    );
    groups[1]._savedFilter.excluded = true;
    const combined = composeFilters({}, groups);
    const first = { videoTagIds: [5], videoTagDepth: -1 };
    const second = { videoTagIds: [6], videoTagDepth: -1 };
    expect(segmentRequestForCriteria(combined).filterExpression?.children).toMatchObject([
      { group: { children: [{ filter: { ...first, searchText: "first" } }] } },
      {
        group: {
          operator: "NOT",
          children: [{ group: { children: [{ filter: { ...second, searchText: "second" } }] } }],
        },
      },
    ]);
    expect(
      buildSpanSearchRequest({
        activeProfileId: 1,
        pageNumber: 1,
        perPage: 10,
        q: "page",
        videoTitle: "",
        videoTagIds: [],
        sort: "updated_at",
        direction: "asc",
        includeVideoIds: [],
        excludeVideoIds: [],
        appliedQuery: null,
        rawFilter: readRawSegmentListFilter(combined),
      }),
    ).toMatchObject({
      q: "page",
      combination: { included: [{ ...first, q: "first" }], excluded: [{ ...second, q: "second" }] },
    });
  });
  it("preserves overlapping criteria, nested expressions and search across URL round trips", () => {
    const base = { rating: 2, _filterExpression: { operator: "NOT", children: [{ filter: { rating: 3 } }] } };
    const any = { operator: "OR", children: [{ filter: { rating: 4 } }, { filter: { rating: 5 } }] };
    const group = savedGroup({
      id: 1,
      name: "Favorites",
      mode: "videos",
      findFilter: '{"q":"festival","sort":"date"}',
      objectFilter: JSON.stringify({ rating: 4, _filterExpression: any }),
    })!;
    const combined = composeFilters(base, [group]);
    expect(combined._filterExpression).toMatchObject({
      operator: "AND",
      children: [
        { group: base._filterExpression },
        { group: { operator: "AND", children: [{ filter: { rating: 4, searchText: "festival" } }, { group: any }] } },
      ],
    });
    const restored = splitComposition(JSON.parse(JSON.stringify(combined)));
    expect(restored.base).toEqual(base);
    expect(restored.groups).toEqual([group]);
    expect(composeFilters(restored.base, [])).toEqual(base);
  });
  it("checks limits after adding the editor's draft to saved groups", () => {
    const group = savedGroup({ id: 1, name: "Search", mode: "videos", findFilter: '{"q":"festival"}' })!;
    const base = (n: number) => ({
      _filterExpression: { operator: "AND", children: Array.from({ length: n }, () => ({ filter: { rating: 3 } })) },
    });
    expect(withinExpressionLimits(composeFilters(base(99), [group]))).toBe(true);
    expect(withinExpressionLimits(composeFilters(base(100), [group]))).toBe(false);
  });
  it("rejects ambiguous nodes and invalid nested groups", () => {
    const leaf = { filter: { rating: 3 } };
    for (const expression of [
      { operator: "AND", children: [{ ...leaf, group: {} }] },
      { operator: "AND", children: [{ group: { operator: "AND", children: [] } }] },
      { operator: "NOT", children: [leaf, leaf] },
    ]) {
      expect(
        savedGroup({
          id: 2,
          mode: "videos",
          name: "Bad",
          objectFilter: JSON.stringify({ _filterExpression: expression }),
        }),
      ).toBeNull();
    }
  });
  it("combines any included filters, then excludes matching extensions without changing the base", () => {
    const groups = ["Alpha", "Beta", "Gamma"].map((name, id) => {
      const group = savedGroup({
        id,
        name,
        mode: "videos",
        objectFilter: JSON.stringify(id === 2 ? { extensionCriteria: [{ filterId: "test" }] } : { rating: id }),
      })!;
      group._savedFilter.any = true;
      group._savedFilter.excluded = id === 2;
      return group;
    });
    const combined = composeFilters({ organized: true }, groups);
    expect(combined).toEqual({
      organized: true,
      _filterExpression: {
        operator: "AND",
        children: [
          { group: { operator: "OR", children: [{ group: groups[0] }, { group: groups[1] }] } },
          { group: { operator: "NOT", children: [{ group: groups[2] }] } },
        ],
      },
    });
    expect(splitComposition(combined)).toEqual({ base: { organized: true }, groups });
    expect(splitComposition(composeFilters({}, [groups[2]])).groups).toEqual([groups[2]]);
  });
  it("rejects malformed and display-only filters instead of silently ignoring them", () => {
    for (const objectFilter of ["{", "null", "{}", '{"includeCompilationGroups":true}']) {
      expect(savedGroup({ id: 2, mode: "videos", name: "Example", findFilter: "{}", objectFilter })).toBeNull();
    }
  });
});
