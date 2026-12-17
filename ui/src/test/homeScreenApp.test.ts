import { describe, expect, it } from "vitest";
import indexHtml from "../../index.html?raw";
import manifestText from "../../public/manifest.json?raw";

const publicImages = Object.keys(import.meta.glob("../../public/*.png", { query: "?url" })).map((path) =>
  path.replace("../../public", ""),
);

function parseIndex(): Document {
  return new DOMParser().parseFromString(indexHtml, "text/html");
}

describe("home-screen app install", () => {
  const manifest = JSON.parse(manifestText) as {
    display: string;
    start_url: string;
    scope: string;
    background_color: string;
    theme_color: string;
    icons: { src: string; sizes: string; purpose: string }[];
  };

  it("links the manifest and an Apple touch icon that both ship with the build", () => {
    const doc = parseIndex();

    expect(doc.querySelector('link[rel="manifest"]')?.getAttribute("href")).toBe("/manifest.json");
    const touchIcon = doc.querySelector('link[rel="apple-touch-icon"]')?.getAttribute("href");
    expect(touchIcon).toBeTruthy();
    expect(publicImages).toContain(touchIcon);
  });

  it("opens as a standalone app, which is what makes iOS honour the zoom lock", () => {
    const doc = parseIndex();

    expect(manifest.display).toBe("standalone");
    expect(manifest.start_url).toBe("/");
    expect(manifest.scope).toBe("/");
    expect(doc.querySelector('meta[name="apple-mobile-web-app-capable"]')?.getAttribute("content")).toBe("yes");
    expect(doc.querySelector('meta[name="viewport"]')?.getAttribute("content")).toContain("user-scalable=no");
  });

  it("ships every icon the manifest names, including the sizes installers require", () => {
    for (const icon of manifest.icons) expect(publicImages).toContain(icon.src);

    const anyPurpose = manifest.icons.filter((icon) => icon.purpose === "any").map((icon) => icon.sizes);
    expect(anyPurpose).toEqual(expect.arrayContaining(["192x192", "512x512"]));
    expect(manifest.icons.some((icon) => icon.purpose === "maskable")).toBe(true);
  });

  it("launches on the same background colour the page first paints", () => {
    const firstPaint = /html\s*\{[^}]*background-color:\s*(#[0-9a-f]{6})/i.exec(indexHtml)?.[1];

    expect(firstPaint).toBeTruthy();
    expect(manifest.background_color).toBe(firstPaint);
    expect(manifest.theme_color).toBe(firstPaint);
    expect(parseIndex().querySelector('meta[name="theme-color"]')?.getAttribute("content")).toBe(firstPaint);
  });
});
