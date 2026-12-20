import { copyFile } from "node:fs/promises";
import { fileURLToPath } from "node:url";
import sharp from "sharp";

// Only pair captures with matching framing and annotations. Several similarly
// named guide images (for example dynamic-groups) are dedicated dialog crops.
const manual = [
  "audios-view",
  "card-options",
  "feed-view",
  "galleries-view",
  "images-view",
  "library-paths",
  "list-page-anatomy",
  "performer-page",
  "settings-scan-generate",
  "studio-page",
  "style-layout-options",
  "tags-graph",
  "texts-view",
  "theme-picker",
  "vertical-view",
  "video-detail-actions",
  "video-detail",
  "video-edit",
  "video-scrubber",
];
const gallery = {
  "dashboard-home": "tutorial-library-home",
  "global-search": "tutorial-global-search",
  "group-detail": "tutorial-group-detail",
  "video-detail-timeline": "tutorial-video-detail",
  "ai-faces": "face-cards",
};
const source = (directory, name) =>
  fileURLToPath(new URL(directory + name + ".png", import.meta.url));
const asset = (file) =>
  fileURLToPath(
    new URL("../../docs/feature-guides/assets/" + file, import.meta.url),
  );
const manualDir = "../../ui/public/manual/screenshots/";
const galleryDir = "../public/images/screenshots/";
async function encode(input, name) {
  await sharp(input)
    .webp({ lossless: true })
    .toFile(asset(name + ".webp"));
}
for (const name of manual) await encode(source(manualDir, name), name);
for (const [name, guide] of Object.entries(gallery)) {
  await encode(source(galleryDir, name), guide);
}
await copyFile(
  source(manualDir, "settings-logs-navigation"),
  asset("settings-logs-navigation.png"),
);
