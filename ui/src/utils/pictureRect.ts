export interface PictureRect {
  left: number;
  top: number;
  width: number;
  height: number;
}

type Size = { width: number; height: number };

/**
 * Where `object-contain` draws a picture inside an element: as large as fits and centered, so an element with another
 * shape has empty space beside or above the picture. Null until both sizes are known.
 */
export function containedPictureRect(element: PictureRect, picture: Size): PictureRect | null {
  if (!(element.width > 0 && element.height > 0 && picture.width > 0 && picture.height > 0)) return null;
  const scale = Math.min(element.width / picture.width, element.height / picture.height);
  const width = picture.width * scale;
  const height = picture.height * scale;
  return {
    left: element.left + (element.width - width) / 2,
    top: element.top + (element.height - height) / 2,
    width,
    height,
  };
}
