import type { Image } from "../api/types";

type ImageWithDisplayFallback = Pick<Image, "id" | "title" | "files">;

function getLeafName(path: string): string {
  const segments = path.replace(/\\/g, "/").split("/").filter(Boolean);
  return segments.at(-1) ?? path;
}

export function getImageDisplayTitle(image: ImageWithDisplayFallback): string {
  const title = image.title?.trim();
  if (title) {
    return title;
  }

  const primaryFile = image.files.find((file) => file.basename.trim() || file.path.trim());
  const fallbackPath = primaryFile?.basename.trim() || primaryFile?.path.trim();
  if (fallbackPath) {
    return getLeafName(fallbackPath);
  }

  return `Image ${image.id}`;
}

/** The path of the image's primary file, or undefined when the image has no file. */
export function getImageFilePath(image: Pick<Image, "files">): string | undefined {
  return image.files?.[0]?.path.trim() || undefined;
}

/** The name of the folder holding the image's primary file. */
export function getImageParentFolder(image: Pick<Image, "files">): string | undefined {
  const path = getImageFilePath(image);
  if (!path) return undefined;
  const segments = path.replace(/\\/g, "/").split("/").filter(Boolean);
  return segments.length > 1 ? segments.at(-2) : undefined;
}
