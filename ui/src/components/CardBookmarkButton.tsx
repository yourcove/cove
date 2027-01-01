import type { AffinityHostType } from "../api/types";
import { useCanBookmarkHostType } from "../state/bookmarkStates";
import { BookmarkButton } from "./BookmarkButton";
import { CARD_CONTROL_VISIBILITY } from "./cardControls";

/** The Save for Later button in a card's top-left corner, beside the selection toggle. */
export function CardBookmarkButton({
  hostType,
  hostId,
  position = "left-9",
}: {
  hostType: AffinityHostType;
  hostId: number;
  /** Left offset; the default leaves room for the selection toggle. */
  position?: "left-1" | "left-9";
}) {
  const canBookmark = useCanBookmarkHostType();
  if (!canBookmark(hostType)) return null;
  return (
    <BookmarkButton
      hostType={hostType}
      hostId={hostId}
      compact
      className={`absolute ${position} top-1 z-10 border-white/20 bg-black/60 text-white shadow hover:bg-black/80 ${CARD_CONTROL_VISIBILITY}`}
    />
  );
}
