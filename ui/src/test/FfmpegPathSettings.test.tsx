import { QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import { SettingsPage } from "../pages/SettingsPage";
import { createAppQueryClient } from "../queryClient";

vi.mock("../state/AppConfigContext", () => {
  const config = {
    covePaths: [],
    videoExtensions: [],
    imageExtensions: [],
    galleryExtensions: [],
    audioExtensions: [],
    textExtensions: [],
    excludePatterns: [],
    excludeImagePatterns: [],
    excludeGalleryPatterns: [],
    scraping: { scraperDirectories: [] },
    ui: {},
    ffmpegPath: "/opt/ffmpeg/ffmpeg",
  };
  return { useAppConfig: () => ({ config, configLoading: false, statusLoading: false }) };
});

vi.mock("../auth/AuthContext", () => {
  const hasPermission = () => true;
  return { useAuth: () => ({ authEnabled: false, user: null, hasPermission }) };
});

vi.mock("../extensions/ExtensionLoader", () => {
  const extensions = {
    settingsTabs: [],
    loaded: true,
    getSettingsPanelsForTab: () => [],
    resolveComponent: () => null,
  };
  return { useExtensions: () => extensions };
});

afterEach(() => {
  cleanup();
  window.history.replaceState({}, "", "/");
});

it("shows the FFmpeg paths without letting the user change them", async () => {
  window.history.replaceState({}, "", "/settings/library/scanning");
  const queryClient = createAppQueryClient();
  queryClient.setDefaultOptions({ queries: { staleTime: Infinity, retry: false } });
  queryClient.setQueryData(["plugins", "tasks"], []);
  queryClient.setQueryData(["ffmpeg-capabilities"], { accelerators: [] });

  render(
    <QueryClientProvider client={queryClient}>
      <SettingsPage />
    </QueryClientProvider>,
  );

  const ffmpeg = await screen.findByRole("textbox", { name: "FFmpeg path" });
  expect(ffmpeg).toHaveValue("/opt/ffmpeg/ffmpeg");
  expect(ffmpeg).toHaveAttribute("readonly");
  const ffprobe = screen.getByRole("textbox", { name: "FFprobe path" });
  expect(ffprobe).toHaveAttribute("readonly");
  expect(ffprobe).toHaveAttribute("placeholder", "Not found");
  queryClient.clear();
});
