import { createContext, useCallback, useContext, useState } from "react";
import { ListColumnPicker } from "./ListColumnPicker";
import type { RelatedEntityType } from "./relatedEntityDisplayModes";
export type ListColumnSet = RelatedEntityType | "spans" | "rawsegments" | "faceResults";
const columns = {
  spans: ["Span", "Range", "Video", "Source", "Updated"],
  rawsegments: ["Segment", "Performer", "Range", "Video", "Tags", "Source", "Updated"],
  faceResults: ["Face", "Detections", "Videos / Images", "Top suggestion", "Updated"],
  galleries: ["Title", "Studio", "Date", "Images", "Videos", "Performers", "Tags", "Rating"],
  videos: ["Title", "Studio", "Date", "Duration", "Resolution", "Performers", "Tags", "Rating"],
  audios: ["Title", "Studio", "Date", "Duration", "Files", "Performers", "Tags", "Rating"],
  texts: ["Title", "Studio", "Date", "Words", "Pages", "Files", "Performers", "Tags", "Rating"],
  performers: ["Name", "Gender", "Country", "Videos", "Images", "Galleries", "Groups", "Tags", "Rating"],
  studios: ["Name", "Parent", "Children", "Videos", "Images", "Galleries", "Performers", "Tags", "Rating"],
  groups: ["Name", "Kind", "Studio", "Date", "Items", "Videos", "Images", "Tags", "Rating"],
  tags: ["Name", "Group", "Videos", "Images", "Galleries", "Performers", "Studios", "Segments", "Rating"],
  faces: ["Face", "Appearances", "Detections", "Videos", "Images"],
  segments: ["Segment", "Host", "Type", "Duration", "Confidence"],
  images: ["Image", "Studio", "Date", "Performers", "Dimensions", "File", "Galleries", "Tags", "Rating"],
} as const satisfies Record<ListColumnSet, readonly string[]>;
export type Field = (typeof columns)[ListColumnSet][number];

interface Layout {
  type: ListColumnSet;
  fields: Field[];
  sizes?: number[];
}
export const RelatedColumnsContext = createContext<(Layout & { resize: (sizes?: number[]) => void }) | null>(null);
export function useVisibleFields(type: ListColumnSet): readonly Field[] {
  const context = useContext(RelatedColumnsContext);
  return context?.type === type ? context.fields : columns[type];
}
function supportsColumns(key?: string): key is ListColumnSet {
  return !!key && Object.hasOwn(columns, key) && !["videos", "faces", "segments"].includes(key);
}
export function useRelatedColumnPicker(pageKey?: string) {
  const [layouts, setLayouts] = useState<Partial<Record<ListColumnSet, Layout>>>({});
  const apply = useCallback(
    (options: Record<string, unknown>, initializing = false) => {
      if (!supportsColumns(pageKey)) return;
      const defaults: readonly Field[] = columns[pageKey];
      const requested = options.relatedColumns;
      const metadata = Array.isArray(requested)
        ? [...new Set(requested.filter((id): id is Field => defaults.includes(id) && id !== defaults[0]))]
        : [];
      const fields =
        metadata.length || (Array.isArray(requested) && requested.length === 1 && requested[0] === defaults[0])
          ? [defaults[0], ...metadata]
          : [...defaults];
      const sizes = options.relatedWidths;
      const valid =
        Array.isArray(sizes) &&
        sizes.length === fields.length &&
        sizes.every((n) => Number.isFinite(n) && n > 0 && n <= 10000);
      setLayouts((old) =>
        initializing && Object.hasOwn(old, pageKey)
          ? old
          : { ...old, [pageKey]: { type: pageKey, fields, sizes: valid ? sizes : undefined } },
      );
    },
    [pageKey],
  );
  if (!supportsColumns(pageKey)) return { apply, context: null };
  const defaults = columns[pageKey];
  const setLayout = (layout?: Layout) => setLayouts((old) => ({ ...old, [pageKey]: layout }));
  const active = layouts[pageKey] ?? { type: pageKey, fields: [...defaults] };
  const { fields, sizes } = active;
  const custom = fields.join() !== defaults.join();
  return {
    apply,
    context: { ...active, resize: (sizes?: number[]) => setLayout({ ...active, sizes }) },
    options: { ...(custom ? { relatedColumns: fields } : {}), ...(sizes ? { relatedWidths: sizes } : {}) },
    picker: (
      <ListColumnPicker
        columns={defaults.slice(1).map((id) => ({ id, label: id }))}
        columnIds={fields.slice(1)}
        onChange={(ids) => {
          const next = [defaults[0], ...ids];
          setLayout({
            type: pageKey,
            fields: next,
            sizes: sizes ? next.map((id) => sizes[fields.indexOf(id)] ?? 100) : undefined,
          });
        }}
        resetDisabled={!custom && !sizes}
        onReset={() => setLayout(undefined)}
      />
    ),
  };
}
