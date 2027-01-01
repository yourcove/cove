const largeFiles = new URLSearchParams({
  filters: JSON.stringify({ fileSizeCriterion: { modifier: "GREATER_THAN", value: 2147483648 } }),
});

function exampleList(page: string, filters: Record<string, unknown>, view?: string) {
  const params = new URLSearchParams({ filters: JSON.stringify(filters), q: "", page: "1" });
  if (view) params.set("view", view);
  return "/" + page + "?" + params;
}

function performer(gender: "Female" | "Male", favorite = false) {
  const objectFilter = {
    genderCriterion: { modifier: "MATCHES_REGEX", value: "^(?:" + gender + ")$", _selectedValues: [gender] },
    ...(favorite ? { favoriteCriterion: { value: true } } : {}),
  };
  return { filter: { performerFilterCriterion: { objectFilter } } };
}

const favoriteTrio = exampleList("videos", {
  _filterExpression: {
    operator: "AND",
    children: [
      { filter: { performerCountCriterion: { modifier: "EQUALS", value: 3 } } },
      {
        group: {
          operator: "AND",
          relatedScope: { filterKey: "performerFilterCriterion", matchMode: "distinct" },
          children: [performer("Female", true), performer("Female"), performer("Male")],
        },
      },
    ],
  },
});

const actions = new Map<string, [string, ...string[]]>([
  ["favorite-trio", [favoriteTrio, "videos.read", "performers.read"]],
  ["large", ["/videos?" + largeFiles, "videos.read"]],
  ["wall", ["/videos?view=wall", "videos.read"]],
  ["videos", ["/videos", "videos.read"]],
  ["segments", ["/segments", "segments.read"]],
  ["segment-guide", ["/manual/mark-and-discover-moments-with-segments", "segments.read", "videos.read"]],
  ["duplicates", ["/duplicates", "videos.read", "jobs.run"]],
  ["faces", ["/faces", "faces.read"]],
  ["linked-faces", [exampleList("faces", { linkedCriterion: { value: true } }), "faces.read", "performers.read"]],
  [
    "below-confidence",
    [
      exampleList("videos", { researchOutcomeCriterion: { value: "BelowThreshold", modifier: "EQUALS" } }),
      "videos.read",
    ],
  ],
  ["theme", ["/settings/my/theme"]],
  ["about", ["/settings/system-info/about"]],
  ["production", ["/videos?sort=production_date&direction=desc&view=list", "videos.read"]],
  ["updates", ["/settings/system-info/updates", "system.update"]],
  ["maintenance", ["/settings/operations/maintenance", "system.settings.write", "system.read"]],
  ["matching-guide", ["/manual/match-your-library", "videos.read"]],
  ["interface", ["/settings/my/interface"]],
  ["images", ["/images", "images.read"]],
  [
    "unlinked-performers",
    [
      exampleList("performers", { faceCountCriterion: { modifier: "EQUALS", value: 0 } }),
      "performers.read",
      "faces.read",
    ],
  ],
  [
    "group-photos",
    [
      exampleList("images", { faceCountCriterion: { modifier: "GREATER_THAN", value: 1 } }),
      "images.read",
      "faces.read",
    ],
  ],
  [
    "gallery-gaps",
    [
      exampleList("images", {
        performerCountCriterion: { modifier: "EQUALS", value: 0 },
        galleryFilterCriterion: { objectFilter: { performerCountCriterion: { modifier: "GREATER_THAN", value: 0 } } },
      }),
      "images.read",
      "galleries.read",
      "performers.read",
    ],
  ],
  ["scanning", ["/settings/library/scanning", "system.settings.write"]],
  [
    "waiting-research",
    [exampleList("videos", { researchWaitingCriterion: { value: true } }, "research"), "videos.read"],
  ],
  ["research", ["/videos?view=research", "videos.read"]],
  ["audios", ["/audios", "audios.read"]],
  ["texts", ["/texts", "texts.read"]],
  ["home", ["/"]],
]);

export function documentAction(id: string, allowed: (permission: string) => boolean) {
  const action = actions.get(id);
  return action && action.slice(1).every(allowed) ? action[0] : undefined;
}
