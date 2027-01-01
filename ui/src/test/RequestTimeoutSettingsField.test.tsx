import { QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import { system } from "../api/client";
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
    scraping: { scraperDirectories: [], metadataServers: [] },
    security: {},
    galleryCoverRegex: "",
    interface: { menuItems: [] },
    ui: {},
    requestTimeoutSeconds: 45,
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
  vi.restoreAllMocks();
  window.history.replaceState({}, "", "/");
});

it("shows a value from the settings file and saves No limit as zero", async () => {
  window.history.replaceState({}, "", "/settings/server/host-network");
  const saveConfig = vi.spyOn(system, "saveConfig").mockImplementation(async (config) => config);
  const queryClient = createAppQueryClient();
  queryClient.setDefaultOptions({ queries: { staleTime: Infinity, retry: false } });

  render(
    <QueryClientProvider client={queryClient}>
      <SettingsPage />
    </QueryClientProvider>,
  );

  const field = await screen.findByRole("combobox", { name: "Request timeout" });
  expect(field).toHaveDisplayValue("45 seconds");
  expect(screen.getByRole("heading", { name: "Request Timeout" })).toBeInTheDocument();
  expect(screen.getByRole("link", { name: "report the slow operation" })).toHaveAttribute(
    "href",
    expect.stringContaining("github.com/yourcove/cove/issues"),
  );
  fireEvent.change(field, { target: { value: "0" } });

  expect(field).toHaveDisplayValue("No limit");
  await waitFor(() => expect(saveConfig).toHaveBeenCalled(), { timeout: 3_000 });
  expect(saveConfig.mock.calls[0][0].requestTimeoutSeconds).toBe(0);
  queryClient.clear();
});
