import { getListThumbnailHeightPx, listRowPadding } from "../../components/listRowStyles";
import { useListPageCardSizeContext } from "../../components/ListPageCardSizeContext";

export interface SegmentListDensity {
  rowPaddingClassName: string;
  previewHeight: number;
  previewWidth: number;
  showPreview: boolean;
  showSecondaryDetails: boolean;
}

export function useSegmentListDensity(): SegmentListDensity {
  const cardSize = useListPageCardSizeContext();
  const level = Math.max(0, Math.min(8, cardSize?.zoomLevel ?? 1));

  const previewHeight = getListThumbnailHeightPx(level);

  return {
    rowPaddingClassName: listRowPadding(level),
    previewHeight,
    previewWidth: Math.round((previewHeight * 16) / 9),
    showPreview: true,
    showSecondaryDetails: true,
  };
}
