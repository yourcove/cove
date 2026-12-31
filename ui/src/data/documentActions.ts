const largeFiles = new URLSearchParams({
  filters: JSON.stringify({ fileSizeCriterion: { modifier: "GREATER_THAN", value: 2147483648 } }),
});

function exampleList(page: string, filters: Record<string, unknown>, view?: string) {
  const params = new URLSearchParams({ filters: JSON.stringify(filters), q: "", page: "1" });
  if (view) params.set("view", view);
  return "/" + page + "?" + params;
}

const actions = new Map<string, [string, ...string[]]>([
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
  ["home", ["/"]],
]);

export function documentAction(id: string, allowed: (permission: string) => boolean) {
  const action = actions.get(id);
  return action && action.slice(1).every(allowed) ? action[0] : undefined;
}
