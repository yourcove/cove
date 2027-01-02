import { renderListStudio, renderListTags, renderListRating, renderListPerformers } from "./listCells";
import { imageListMetadata } from "./ImageListFields";
import { formatDate } from "../utils/dateFormat";
import { RelatedColumnsContext, useVisibleFields, type Field, type ListColumnSet } from "./relatedListColumns";
import { getVideoListResolution, getVideoDisplayDuration } from "./videoListColumns";
import { useContext, useState, type ReactNode, type CSSProperties } from "react";
import type {
  Audio,
  Image,
  Group,
  Performer,
  Studio,
  Tag,
  TextDocument,
  Video,
  Face,
  SegmentRecord,
  EntityEngagement,
} from "../api/types";
import type { Route } from "../router/location";
import type { RelatedEntityType } from "./relatedEntityDisplayModes";
import type { RelatedEntityItem } from "./RelatedEntityListView";

import { formatDuration } from "./shared";
import { resolveEntityTags, type TaggedEntity, type TagLookup } from "../hooks/useEntityTags";
import { listHeaderClass, listInsetClass } from "./listRowStyles";

const widths: Partial<Record<Field, string>> = {
  Range: "144px",
  Video: "2fr",
  Updated: "94px",
  "Top suggestion": "2fr",
  "Videos / Images": "120px",
  Studio: "1.2fr",
  Parent: "1.2fr",
  Date: "88px",
  Performers: "1.5fr",
  Tags: "2fr",
  Rating: "96px",
  Dimensions: "108px",
  Host: "2fr",
  Group: "1.4fr",
};
function alignment(type: ListColumnSet, name: Field) {
  if (name === "Rating") return "@min-[1100px]:text-center";
  if (
    (name === "Performers" && (type === "studios" || type === "tags")) ||
    (name === "Galleries" && type !== "images") ||
    [
      "Images",
      "Videos",
      "Segments",
      "Studios",
      "Groups",
      "Children",
      "Items",
      "Files",
      "Words",
      "Pages",
      "Duration",
      "Resolution",
      "Dimensions",
      "Appearances",
      "Detections",
      "Confidence",
    ].includes(name)
  )
    return "@min-[1100px]:text-right tabular-nums";
  return "";
}
const fieldsClass =
  "grid min-w-0 flex-1 items-center gap-x-3 gap-y-1 @min-[1100px]:gap-x-6 @min-[1100px]:grid-cols-[var(--fields)]";

export function useListColumns(type: ListColumnSet) {
  const [sizes, setSizes] = useState<Partial<Record<ListColumnSet, number[]>>>({});
  const context = useContext(RelatedColumnsContext);
  const active = context?.type === type ? context : null;
  const template = useVisibleFields(type)
    .map((name, i) => {
      const size = (active ? active.sizes : sizes[type])?.[i];
      const basis =
        i === 0
          ? type === "spans" || type === "rawsegments" || type === "faceResults"
            ? "2.5fr"
            : "2fr"
          : type === "images" && name === "Galleries"
            ? "1.4fr"
            : (widths[name] ?? "1fr");
      return size ? "minmax(0," + size + "fr)" : "minmax(0," + basis + ")";
    })
    .join(" ");
  return {
    style: { "--fields": template } as CSSProperties,
    resize: active?.resize ?? ((values?: number[]) => setSizes((old) => ({ ...old, [type]: values }))),
  };
}

function beginResize(handle: HTMLElement, index: number, resize: (values: number[]) => void) {
  const row = handle.parentElement!.parentElement!;
  const initial = Array.from(row.children, (c) => c.getBoundingClientRect().width);
  const neighbor = index + 1;
  // Keep the combined width constant and store proportions so window resizing still works.
  return (offset: number) => {
    const values = [...initial];
    const delta = Math.min(initial[neighbor] - 56, Math.max(56 - initial[index], offset));
    values[index] += delta;
    values[neighbor] -= delta;
    resize(values);
  };
}
export function ListFieldsHeader({
  type,
  thumbnailWidth,
  selection,
  resize,
}: {
  type: ListColumnSet;
  thumbnailWidth?: number;
  selection: ReactNode;
  resize?: (values?: number[]) => void;
}) {
  return (
    <div
      role="row"
      className={`flex items-center gap-3 border-b border-border py-1 ${listInsetClass} ${listHeaderClass}`}
    >
      {selection && <div role="columnheader">{selection}</div>}
      <span className="@min-[1100px]:hidden">{selection ? "Select all visible" : type}</span>
      {thumbnailWidth != null && (
        <span
          role="columnheader"
          style={{ width: thumbnailWidth }}
          className="hidden @min-[1100px]:block shrink-0 truncate"
        >
          <span className="sr-only">Thumbnail</span>
        </span>
      )}
      <div role="presentation" className={fieldsClass + " @max-[1100px]:hidden"}>
        {useVisibleFields(type).map((name, index, visible) => (
          <div role="columnheader" aria-label={name} key={name} className={"relative min-w-0 " + alignment(type, name)}>
            <span className="block wrap-anywhere" title={name}>
              {name}
            </span>
            {resize && index < visible.length - 1 && (
              <div
                role="separator"
                aria-label={`Resize ${name} column`}
                aria-orientation="vertical"
                className="absolute -right-4 -inset-y-2 w-2 touch-none cursor-col-resize focus-visible:bg-accent after:absolute after:inset-y-1.5 after:left-1/2 after:w-px after:bg-border hover:after:bg-accent"
                tabIndex={0}
                title="Drag or use Left and Right to resize. Double-click or press Enter to reset widths."
                onKeyDown={(event) => {
                  if (event.ctrlKey || event.metaKey || event.altKey) return;
                  if (event.key === "Enter") {
                    event.preventDefault();
                    resize();
                    return;
                  }
                  if (event.key !== "ArrowLeft" && event.key !== "ArrowRight") return;
                  event.preventDefault();
                  beginResize(event.currentTarget, index, resize)(event.key === "ArrowLeft" ? -10 : 10);
                }}
                onDoubleClick={() => resize()}
                onPointerDown={(event) => {
                  if (event.button !== 0) return;
                  const handle = event.currentTarget;
                  const start = event.clientX;
                  const move = beginResize(handle, index, resize);
                  handle.setPointerCapture(event.pointerId);
                  handle.onpointermove = (e) => move(e.clientX - start);
                  handle.onlostpointercapture = () => {
                    handle.onpointermove = null;
                  };
                  event.preventDefault();
                }}
              />
            )}
          </div>
        ))}
      </div>
    </div>
  );
}

export function RelatedListFields({
  type,
  item,
  title,
  engagement,
  onNavigate,
  lookup,
}: {
  type: RelatedEntityType;
  item: RelatedEntityItem;
  title: ReactNode;
  engagement?: EntityEngagement;
  onNavigate: (r: Route) => void;
  lookup?: TagLookup;
}) {
  const fields: Partial<Record<Field, ReactNode>> = {
    Rating: renderListRating(engagement),
  };
  if ("tags" in item || "tagIds" in item)
    fields.Tags = renderListTags(resolveEntityTags(item as TaggedEntity, lookup), onNavigate);
  if ("studioName" in item) fields.Studio = renderListStudio(item.studioId, item.studioName, onNavigate);
  if ("date" in item && item.date) fields.Date = formatDate(item.date);
  if ("performers" in item) fields.Performers = renderListPerformers(item.performers, onNavigate);
  if ("videoCount" in item) fields.Videos = item.videoCount;
  if ("imageCount" in item) fields.Images = item.imageCount;
  if ("galleryCount" in item) fields.Galleries = item.galleryCount;
  switch (type) {
    case "images":
      Object.assign(fields, imageListMetadata(item as Image, onNavigate));
      break;
    case "performers": {
      const p = item as Performer;
      fields.Gender = p.gender;
      fields.Country = p.country;
      fields.Groups = p.groupCount;
      break;
    }
    case "studios": {
      const s = item as Studio;
      fields.Parent = renderListStudio(s.parentId, s.parentName, onNavigate);
      fields.Children = s.childStudioCount;
      fields.Performers = s.performerCount;
      break;
    }
    case "groups": {
      const g = item as Group;
      fields.Kind = g.kind;
      fields.Items = g.itemCount ?? g.cachedItemCount;
      break;
    }
    case "tags": {
      const t = item as Tag;
      fields.Group = t.tagGroupName;
      fields.Performers = t.performerCount;
      fields.Studios = t.studioCount;
      fields.Segments = t.segmentCount;
      break;
    }
    case "videos": {
      const v = item as Video;

      fields.Duration = formatDuration(getVideoDisplayDuration(v));
      fields.Resolution = getVideoListResolution(v);
      break;
    }
    case "audios": {
      const a = item as Audio;
      fields.Duration = a.maxDuration != null ? formatDuration(a.maxDuration) : null;
      fields.Files = a.fileCount;
      break;
    }
    case "texts": {
      const t = item as TextDocument;
      fields.Words = t.maxWordCount;
      fields.Pages = t.maxPageCount;
      fields.Files = t.fileCount;
      break;
    }
    case "faces": {
      const f = item as Face;
      fields.Appearances = f.appearanceCount;
      fields.Detections = f.detectionCount;
      break;
    }
    case "segments": {
      const s = item as SegmentRecord;
      fields.Host = s.hostTitle;
      fields.Type = s.hostType;
      fields.Duration = formatDuration(Math.max(0, (s.endSec ?? s.startSec) - s.startSec));
      fields.Confidence = s.confidence != null ? Math.round(s.confidence * 100) + "%" : null;
      break;
    }
  }
  return <ListFieldCells type={type} title={title} fields={fields} />;
}
export function ListFieldCells({
  type,
  title,
  fields,
}: {
  type: ListColumnSet;
  title: ReactNode;
  fields: Partial<Record<Field, ReactNode>>;
}) {
  return (
    <div role="presentation" className={fieldsClass + " text-xs @min-[1100px]:text-sm text-secondary"}>
      <div role="cell" className="min-w-0">
        {title}
      </div>
      <div role="presentation" className="flex min-w-0 flex-wrap items-center gap-x-3 gap-y-1 @min-[1100px]:contents">
        {useVisibleFields(type)
          .slice(1)
          .map((name) => {
            const value = fields[name];
            const empty = value == null || value === "";
            return (
              <div
                key={name}
                role="cell"
                className={`min-w-0 max-w-full items-center gap-1 wrap-anywhere @min-[1100px]:block ${alignment(type, name)} ${empty ? "hidden" : name === "Top suggestion" ? "block w-full" : "flex"}`}
              >
                {!empty && (
                  <>
                    <span className="shrink-0 text-muted @min-[1100px]:hidden">{name}</span>
                    <div className="min-w-0">{typeof value === "number" ? value.toLocaleString() : value}</div>
                  </>
                )}
              </div>
            );
          })}
      </div>
    </div>
  );
}
