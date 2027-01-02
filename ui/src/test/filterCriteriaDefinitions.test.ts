import { describe, expect, it } from "vitest";
import {
  AUDIO_CRITERIA,
  GALLERY_CRITERIA,
  GROUP_CRITERIA,
  IMAGE_CRITERIA,
  PERFORMER_CRITERIA,
  VIDEO_CRITERIA,
  STUDIO_CRITERIA,
  TAG_CRITERIA,
  TEXT_CRITERIA,
  getRelatedCriteria,
} from "../components/filterCriteriaCatalogs";
import { filterToExpression, sanitizeFilterCriteria } from "../components/filterCriterionState";
import type { CriterionDefinition } from "../components/filterCriteriaTypes";

const criteriaSets = [
  ["video", VIDEO_CRITERIA],
  ["performer", PERFORMER_CRITERIA],
  ["tag", TAG_CRITERIA],
  ["studio", STUDIO_CRITERIA],
  ["gallery", GALLERY_CRITERIA],
  ["image", IMAGE_CRITERIA],
  ["audio", AUDIO_CRITERIA],
  ["text", TEXT_CRITERIA],
  ["group", GROUP_CRITERIA],
  ["audio", AUDIO_CRITERIA],
  ["text", TEXT_CRITERIA],
] as const;

function getDuplicates(values: string[]) {
  const seen = new Set<string>();
  const duplicates = new Set<string>();

  for (const value of values) {
    if (seen.has(value)) {
      duplicates.add(value);
      continue;
    }

    seen.add(value);
  }

  return [...duplicates].sort();
}

function expectUnique(criteria: CriterionDefinition[], key: keyof CriterionDefinition, entityName: string) {
  const duplicates = getDuplicates(criteria.map((criterion) => String(criterion[key])));
  expect(duplicates, `${entityName} criteria has duplicate ${String(key)} values`).toEqual([]);
}

describe("filter criteria definitions", () => {
  it("preserves Liked at ranges in saved filters and expressions for direct and attributed likes", () => {
    const filter = { likedAtCriterion: { modifier: "BETWEEN", value: "2026-03-01T00:00", value2: "2026-03-02T00:00" } };
    for (const criteria of [
      VIDEO_CRITERIA,
      IMAGE_CRITERIA,
      AUDIO_CRITERIA,
      TEXT_CRITERIA,
      PERFORMER_CRITERIA,
      GALLERY_CRITERIA,
    ]) {
      expect(criteria).toContainEqual(
        expect.objectContaining({ id: "likedAt", label: "Liked at", type: "timestamp", filterKey: "likedAtCriterion" }),
      );
      expect(sanitizeFilterCriteria(filter, criteria)).toEqual(filter);
      expect(filterToExpression(filter, criteria)).toEqual({ operator: "AND", children: [{ filter }] });
    }
  });

  it("labels media performer tags as occurrence tags without changing their stable keys", () => {
    for (const criteria of [VIDEO_CRITERIA, GALLERY_CRITERIA, IMAGE_CRITERIA, AUDIO_CRITERIA, TEXT_CRITERIA]) {
      const criterion = criteria.find((item) => item.id === "performerTags");

      expect(criterion?.label).toBe("Performer Occurrence Tags");
      expect(criterion?.filterKey).toBe("performerTagsCriterion");
    }
  });

  it.each(criteriaSets)("%s criteria keep ids, labels, and filter keys unique", (entityName, criteria) => {
    expectUnique(criteria, "id", entityName);
    expectUnique(criteria, "label", entityName);
    expectUnique(criteria, "filterKey", entityName);
  });

  it.each([
    ["video", VIDEO_CRITERIA],
    ["image", IMAGE_CRITERIA],
    ["audio", AUDIO_CRITERIA],
    ["text", TEXT_CRITERIA],
    ["gallery", GALLERY_CRITERIA],
    ["group", GROUP_CRITERIA],
  ] as const)("%s exposes the shared Favorite boolean criterion", (_entityName, criteria) => {
    expect(criteria).toContainEqual(
      expect.objectContaining({
        id: "favorite",
        label: "Favorite",
        type: "bool",
        filterKey: "favoriteCriterion",
      }),
    );
  });

  it("keeps video filter labels and modifiers aligned with the supported UI", () => {
    const videoCriteriaById = new Map(VIDEO_CRITERIA.map((criterion) => [criterion.id, criterion]));

    expect(videoCriteriaById.get("code")?.label).toBe("Studio Code");
    expect(videoCriteriaById.get("hash")?.filterKey).toBe("fingerprintCriterion");
    expect(videoCriteriaById.get("hash")?.options?.map((option) => option.value)).toEqual(["oshash", "md5", "phash"]);
    expect(videoCriteriaById.get("likeCounter")?.label).toBe("Likes");
    expect(videoCriteriaById.get("hasSegments")?.filterKey).toBe("hasSegmentsCriterion");
    expect(videoCriteriaById.has("isMissing")).toBe(false);
    expect(videoCriteriaById.has("interactive")).toBe(false);
    expect(videoCriteriaById.has("interactiveSpeed")).toBe(false);
    expect(videoCriteriaById.has("checksum")).toBe(false);
    expect(videoCriteriaById.has("hasMarkers")).toBe(false);
    expect(videoCriteriaById.get("playCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(videoCriteriaById.get("fileCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(videoCriteriaById.get("frameRate")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(videoCriteriaById.get("orientation")?.modifiers).toEqual(["EQUALS", "NOT_EQUALS"]);
    expect(videoCriteriaById.get("studios")?.hierarchyToggleLabel).toBe("Include sub-studios");
  });

  it.each([
    ["video", VIDEO_CRITERIA],
    ["image", IMAGE_CRITERIA],
  ] as const)("%s reuses the audio/text file size criterion and keeps it when serialized", (_entityName, criteria) => {
    const audioFileSize = AUDIO_CRITERIA.find((criterion) => criterion.id === "fileSize");
    const fileSize = criteria.find((criterion) => criterion.id === "fileSize");

    expect(fileSize).toEqual(audioFileSize);
    expect(fileSize).toEqual(
      expect.objectContaining({ label: "File Size", type: "number", filterKey: "fileSizeCriterion" }),
    );

    const value = { modifier: "BETWEEN", value: 1_048_576, value2: 2_097_152 };
    const sanitized = sanitizeFilterCriteria({ fileSizeCriterion: value }, criteria);
    expect(JSON.parse(JSON.stringify(sanitized))).toEqual({ fileSizeCriterion: value });
    expect(filterToExpression({ fileSizeCriterion: value }, criteria)).toEqual({
      operator: "AND",
      children: [{ filter: { fileSizeCriterion: value } }],
    });
  });

  it("offers related-entity filters instead of specialized performer-favorite filters", () => {
    for (const criteria of [VIDEO_CRITERIA, IMAGE_CRITERIA, GALLERY_CRITERIA, AUDIO_CRITERIA, TEXT_CRITERIA]) {
      expect(criteria).toContainEqual(
        expect.objectContaining({
          id: "relatedPerformers",
          label: "Related Performers",
          type: "related",
          entityType: "performers",
          filterKey: "performerFilterCriterion",
          category: "related",
        }),
      );
      expect(criteria.some((criterion) => criterion.id === "performerFavorite")).toBe(false);
    }

    expect(PERFORMER_CRITERIA).toContainEqual(
      expect.objectContaining({
        id: "relatedVideos",
        label: "Related Videos",
        type: "related",
        entityType: "videos",
        filterKey: "videoFilterCriterion",
        category: "related",
      }),
    );
    expect(PERFORMER_CRITERIA).toContainEqual(
      expect.objectContaining({
        id: "relatedAudios",
        label: "Related Audios",
        type: "related",
        entityType: "audios",
        filterKey: "audioFilterCriterion",
        category: "related",
      }),
    );
  });

  it("lets galleries filter by their images and videos", () => {
    for (const [key, criteria] of [
      ["imageFilterCriterion", IMAGE_CRITERIA],
      ["videoFilterCriterion", VIDEO_CRITERIA],
    ] as const) {
      const related = GALLERY_CRITERIA.find((criterion) => criterion.filterKey === key);
      expect(related?.relatedCriteria?.()).toEqual(criteria.filter((criterion) => criterion.type !== "related"));
    }
  });

  it("lets images filter by the galleries that contain them", () => {
    const relatedGalleries = IMAGE_CRITERIA.find((criterion) => criterion.id === "relatedGalleries")!;
    expect(relatedGalleries).toMatchObject({
      label: "Related Galleries",
      type: "related",
      entityType: "galleries",
      filterKey: "galleryFilterCriterion",
      category: "related",
    });
    expect(relatedGalleries.relatedCriteria!().map((criterion) => criterion.id)).toEqual(
      GALLERY_CRITERIA.filter((criterion) => criterion.type !== "related").map((criterion) => criterion.id),
    );

    const filter = {
      performerCountCriterion: { value: 0, modifier: "EQUALS" },
      galleryFilterCriterion: { objectFilter: { performerCountCriterion: { value: 0, modifier: "GREATER_THAN" } } },
    };
    expect(sanitizeFilterCriteria(filter, IMAGE_CRITERIA)).toEqual(filter);
  });

  it("lets performers filter related media by their own appearance in it", () => {
    const relatedVideos = PERFORMER_CRITERIA.find((criterion) => criterion.id === "relatedVideos")!;
    const relatedAudios = PERFORMER_CRITERIA.find((criterion) => criterion.id === "relatedAudios")!;

    expect(relatedVideos.relatedContextCriteria?.map((criterion) => [criterion.label, criterion.filterKey])).toEqual([
      ["Performer Age (own)", "ageAtHostDateCriterion"],
      ["Performer Occurrence Tags (own)", "performerOccurrenceTagsCriterion"],
    ]);
    expect(relatedAudios.relatedContextCriteria?.map((criterion) => [criterion.label, criterion.filterKey])).toEqual([
      ["Performer Occurrence Tags (own)", "performerOccurrenceTagsCriterion"],
    ]);

    // Appearance conditions share one editor list with the related media's own filters, which include
    // "Performer Occurrence Tags" for any performer, so their ids and labels must stay distinct.
    for (const related of [relatedVideos, relatedAudios]) {
      const nested = [...related.relatedContextCriteria!, ...related.relatedCriteria!()];
      expectUnique(nested, "id", related.label);
      expectUnique(nested, "label", related.label);
    }

    const ownOccurrenceTags = { value: [7], modifier: "INCLUDES" };
    const anyOccurrenceTags = { value: [8], modifier: "INCLUDES" };
    expect(
      sanitizeFilterCriteria(
        {
          videoFilterCriterion: {
            performerOccurrenceTagsCriterion: ownOccurrenceTags,
            ageAtHostDateCriterion: { modifier: "BETWEEN", value: 18, value2: 25 },
            performerIdsCriterion: { value: [3], modifier: "INCLUDES" },
            objectFilter: { performerTagsCriterion: anyOccurrenceTags },
          },
          audioFilterCriterion: {
            performerOccurrenceTagsCriterion: ownOccurrenceTags,
            ageAtHostDateCriterion: { modifier: "BETWEEN", value: 18, value2: 25 },
          },
        },
        PERFORMER_CRITERIA,
      ),
    ).toEqual({
      videoFilterCriterion: {
        performerOccurrenceTagsCriterion: ownOccurrenceTags,
        ageAtHostDateCriterion: { modifier: "BETWEEN", value: 18, value2: 25 },
        objectFilter: { performerTagsCriterion: anyOccurrenceTags },
      },
      audioFilterCriterion: { performerOccurrenceTagsCriterion: ownOccurrenceTags },
    });
  });

  it("offers a Has Image condition for performers, including as a related performer condition", () => {
    const expected = { id: "hasImage", label: "Has Image", type: "bool", filterKey: "hasImageCriterion" };
    expect(PERFORMER_CRITERIA).toContainEqual(expected);
    expect(getRelatedCriteria("performers")).toContainEqual(expected);

    // Saved filters keep the condition, both values included.
    for (const value of [true, false]) {
      expect(sanitizeFilterCriteria({ hasImageCriterion: { value } }, PERFORMER_CRITERIA)).toEqual({
        hasImageCriterion: { value },
      });
      expect(filterToExpression({ hasImageCriterion: { value } }, PERFORMER_CRITERIA)).toEqual({
        operator: "AND",
        children: [{ filter: { hasImageCriterion: { value } } }],
      });
    }
  });

  it.each([
    ["studios", STUDIO_CRITERIA],
    ["tags", TAG_CRITERIA],
    ["groups", GROUP_CRITERIA],
  ] as const)("offers a Has Image condition for %s", (_name, criteria: CriterionDefinition[]) => {
    expect(criteria).toContainEqual({
      id: "hasImage",
      label: "Has Image",
      type: "bool",
      filterKey: "hasImageCriterion",
    });
    for (const value of [true, false]) {
      expect(sanitizeFilterCriteria({ hasImageCriterion: { value } }, criteria)).toEqual({
        hasImageCriterion: { value },
      });
    }
  });

  it("does not expose unsupported performer path filtering", () => {
    expect(PERFORMER_CRITERIA.some((criterion) => criterion.id === "path")).toBe(false);
  });

  it("keeps performer count and timestamp modifiers aligned with non-null backend semantics", () => {
    const performerCriteriaById = new Map(PERFORMER_CRITERIA.map((criterion) => [criterion.id, criterion]));

    expect(performerCriteriaById.get("name")?.label).toBe("Name");
    expect(performerCriteriaById.get("gender")?.multiSelectOptions).toBe(true);
    expect(performerCriteriaById.get("studios")?.hierarchyToggleLabel).toBe("Include sub-studios");
    expect(performerCriteriaById.get("videoCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(performerCriteriaById.get("audioCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(performerCriteriaById.get("textCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(performerCriteriaById.get("studioCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(performerCriteriaById.get("imageCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(performerCriteriaById.get("galleryCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(performerCriteriaById.has("markerCount")).toBe(false);
    expect(performerCriteriaById.get("playCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(performerCriteriaById.get("likeCounter")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(performerCriteriaById.get("careerLength")?.label).toBe("Career Length");
    expect(performerCriteriaById.get("careerLength")?.type).toBe("careerLength");
    expect(performerCriteriaById.get("careerLength")?.modifiers).toBeUndefined();
    expect(performerCriteriaById.get("tagCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(performerCriteriaById.get("createdAt")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(performerCriteriaById.get("updatedAt")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(performerCriteriaById.get("remoteId")?.label).toBe("Remote ID");
    expect(performerCriteriaById.get("remoteId")?.type).toBe("remoteId");
  });

  it.each([
    ["image", IMAGE_CRITERIA],
    ["performer", PERFORMER_CRITERIA],
  ])("offers the %s face count to users who can view faces", (_entity, criteria) => {
    expect(criteria.find((criterion) => criterion.id === "faceCount")).toMatchObject({
      label: "Face Count",
      type: "number",
      filterKey: "faceCountCriterion",
      modifiers: ["EQUALS", "NOT_EQUALS", "GREATER_THAN", "LESS_THAN", "BETWEEN", "NOT_BETWEEN"],
      requiredPermission: "faces.read",
    });
  });

  it("keeps count-based tag, studio, gallery, image, and group criteria aligned with non-null backend semantics", () => {
    const tagCriteriaById = new Map(TAG_CRITERIA.map((criterion) => [criterion.id, criterion]));
    const studioCriteriaById = new Map(STUDIO_CRITERIA.map((criterion) => [criterion.id, criterion]));
    const galleryCriteriaById = new Map(GALLERY_CRITERIA.map((criterion) => [criterion.id, criterion]));
    const imageCriteriaById = new Map(IMAGE_CRITERIA.map((criterion) => [criterion.id, criterion]));
    const groupCriteriaById = new Map(GROUP_CRITERIA.map((criterion) => [criterion.id, criterion]));

    expect(tagCriteriaById.get("videoCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(tagCriteriaById.get("videoCount")?.auxiliaryToggleKey).toBe("videoCountIncludesChildren");
    expect(tagCriteriaById.has("markerCount")).toBe(false);
    expect(tagCriteriaById.get("performerCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(tagCriteriaById.get("performerCount")?.auxiliaryToggleKey).toBe("performerCountIncludesChildren");
    expect(tagCriteriaById.get("children")?.label).toBe("Sub-Tags");
    expect(tagCriteriaById.get("tagGroup")?.modifiers).toEqual(["INCLUDES", "EXCLUDES", "IS_NULL", "NOT_NULL"]);
    expect(tagCriteriaById.get("imageCount")?.auxiliaryToggleKey).toBe("imageCountIncludesChildren");
    expect(tagCriteriaById.get("galleryCount")?.auxiliaryToggleKey).toBe("galleryCountIncludesChildren");
    expect(tagCriteriaById.get("studioCount")?.auxiliaryToggleKey).toBe("studioCountIncludesChildren");
    expect(tagCriteriaById.get("groupCount")?.auxiliaryToggleKey).toBe("groupCountIncludesChildren");
    expect(tagCriteriaById.get("childCount")?.label).toBe("Sub-Tag Count");
    expect(tagCriteriaById.get("childCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(tagCriteriaById.get("remoteId")?.label).toBe("Remote ID");
    expect(tagCriteriaById.get("remoteId")?.type).toBe("remoteId");

    expect(studioCriteriaById.get("childCount")?.label).toBe("Substudios Count");
    expect(studioCriteriaById.get("videoCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(studioCriteriaById.get("galleryCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(studioCriteriaById.get("groupCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);

    expect(galleryCriteriaById.get("hash")?.filterKey).toBe("fingerprintCriterion");
    expect(galleryCriteriaById.get("hash")?.options?.map((option) => option.value)).toEqual(["md5", "phash"]);
    expect(galleryCriteriaById.has("checksum")).toBe(false);
    expect(galleryCriteriaById.get("tagCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(galleryCriteriaById.get("studios")?.hierarchyToggleLabel).toBe("Include sub-studios");
    expect(imageCriteriaById.get("hash")?.filterKey).toBe("fingerprintCriterion");
    expect(imageCriteriaById.get("hash")?.options?.map((option) => option.value)).toEqual(["md5", "phash"]);
    expect(imageCriteriaById.has("checksum")).toBe(false);
    expect(imageCriteriaById.get("performerCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(imageCriteriaById.get("tagCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(imageCriteriaById.get("studios")?.hierarchyToggleLabel).toBe("Include sub-studios");
    expect(groupCriteriaById.get("videoCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(groupCriteriaById.get("tagCount")?.modifiers).toEqual([
      "EQUALS",
      "NOT_EQUALS",
      "GREATER_THAN",
      "LESS_THAN",
      "BETWEEN",
      "NOT_BETWEEN",
    ]);
    expect(groupCriteriaById.get("studios")?.hierarchyToggleLabel).toBe("Include sub-studios");
  });
});
