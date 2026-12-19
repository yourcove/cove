import type { FilterExpression, FilterExpressionNode } from "../api/types";

interface SearchRecipe {
  name: string;
  expression: FilterExpression;
}

type Relation = "performerFilterCriterion" | "audioFilterCriterion" | "videoFilterCriterion";

function favorite(key: Relation): FilterExpressionNode {
  return { filter: { [key]: { objectFilter: { favoriteCriterion: { value: true } } } } };
}

function twoFavorites(name: string, key: Relation): SearchRecipe {
  return {
    name,
    expression: {
      operator: "AND",
      relatedScope: { filterKey: key, matchMode: "distinct" },
      children: [favorite(key), favorite(key)],
    },
  };
}

export function searchRecipes(mode: string): SearchRecipe[] {
  if (mode === "performers")
    return [
      twoFavorites("Two favorite videos", "videoFilterCriterion"),
      twoFavorites("Two favorite audios", "audioFilterCriterion"),
      {
        name: "In a favorite video or audio",
        expression: { operator: "OR", children: [favorite("videoFilterCriterion"), favorite("audioFilterCriterion")] },
      },
    ];
  if (mode !== "videos" && mode !== "audios") return [];
  const favorites: FilterExpression = {
    operator: "OR",
    children: [{ filter: { favoriteCriterion: { value: true } } }, favorite("performerFilterCriterion")],
  };
  return [
    twoFavorites("Two favorite performers", "performerFilterCriterion"),
    { name: "Favorites or a favorite performer", expression: favorites },
    {
      name: "Unplayed favorites or appearances by favorites",
      expression: {
        operator: "AND",
        children: [{ filter: { playCountCriterion: { modifier: "EQUALS", value: 0 } } }, { group: favorites }],
      },
    },
  ];
}
