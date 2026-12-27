import { useLayoutEffect, useState } from "react";
import { containedPictureRect, type PictureRect } from "../utils/pictureRect";

/**
 * Where the visible picture of a loaded `object-contain` image is inside its positioned parent, before any transform.
 * It follows changes to the size of the image and of the parent. Null without an image.
 */
export function usePictureRect(image: HTMLImageElement | null): PictureRect | null {
  const [measured, setMeasured] = useState<{ image: HTMLImageElement; rect: PictureRect | null } | null>(null);

  useLayoutEffect(() => {
    if (!image) return;
    const measure = () => {
      const rect = containedPictureRect(
        { left: image.offsetLeft, top: image.offsetTop, width: image.offsetWidth, height: image.offsetHeight },
        { width: image.naturalWidth, height: image.naturalHeight },
      );
      setMeasured((current) =>
        current?.image === image &&
        current.rect?.left === rect?.left &&
        current.rect?.top === rect?.top &&
        current.rect?.width === rect?.width &&
        current.rect?.height === rect?.height
          ? current
          : { image, rect },
      );
    };
    // The image keeps its element when its source changes, and the new picture can have another shape.
    image.addEventListener("load", measure);
    window.addEventListener("resize", measure);
    // An observer also reports the size once when it starts, which is the first measurement.
    const observer = new ResizeObserver(measure);
    observer.observe(image);
    if (image.offsetParent) observer.observe(image.offsetParent);
    return () => {
      image.removeEventListener("load", measure);
      window.removeEventListener("resize", measure);
      observer.disconnect();
    };
  }, [image]);

  return measured && measured.image === image ? measured.rect : null;
}
