import type { Page } from "@playwright/test";
import { arrangeDemoVideo } from "./demo-video";

export const verticalVideoTitle = "Night Courier";

export async function arrangeVerticalVideo(page: Page) {
  await arrangeDemoVideo(page, "vertical-courier.mp4", {
    title: verticalVideoTitle,
    date: "2026-08-30",
    details:
      "A courier races through a rain-lit city with one last delivery before midnight.",
  });
}
