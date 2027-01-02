import { listRowPadding } from "../../components/listRowStyles";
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

  if (level <= 0.25) {
    return {
      rowPaddingClassName: listRowPadding(level),
      previewHeight: 0,
      previewWidth: 0,
      showPreview: false,
      showSecondaryDetails: false,
    };
  }

  if (level <= 0.75) {
    return {
      rowPaddingClassName: listRowPadding(level),
      previewHeight: 0,
      previewWidth: 0,
      showPreview: false,
      showSecondaryDetails: true,
    };
  }

  const previewHeight = Math.round(Math.min(128, 48 + level * 10));

  return {
    rowPaddingClassName: listRowPadding(level),
    previewHeight,
    previewWidth: Math.round(previewHeight * 1.5),
    showPreview: true,
    showSecondaryDetails: true,
  };
}
