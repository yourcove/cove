import { ListColumnPicker } from "./ListColumnPicker";
import {
  DEFAULT_VIDEO_LIST_COLUMN_IDS,
  VIDEO_LIST_COLUMNS,
  hasVideoListColumnWidths,
  isDefaultVideoListColumns,
  type VideoListColumnId,
  type VideoListColumnWidths,
} from "./videoListColumns";

interface Props {
  columnIds: readonly VideoListColumnId[];
  onChange: (next: VideoListColumnId[]) => void;
  /** User-resized widths; "Reset to defaults" clears them together with the column list. */
  columnWidths?: VideoListColumnWidths;
  onColumnWidthsChange?: (next: VideoListColumnWidths) => void;
}

export function VideoListColumnPicker({ columnIds, onChange, columnWidths, onColumnWidthsChange }: Props) {
  return (
    <ListColumnPicker
      columns={VIDEO_LIST_COLUMNS}
      columnIds={columnIds}
      onChange={onChange}
      resetDisabled={isDefaultVideoListColumns(columnIds) && !hasVideoListColumnWidths(columnWidths ?? {})}
      onReset={() => {
        onChange([...DEFAULT_VIDEO_LIST_COLUMN_IDS]);
        onColumnWidthsChange?.({});
      }}
      required="title"
    />
  );
}
