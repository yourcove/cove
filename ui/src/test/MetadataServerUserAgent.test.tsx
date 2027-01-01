import { QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import { system } from "../api/client";
import { SettingsPage } from "../pages/SettingsPage";
import { createAppQueryClient } from "../queryClient";

vi.mock("../state/AppConfigContext", () => {
  const server = (name: string) => ({
    name,
    endpoint: `https://${name}.example/graphql`,
    apiKey: "",
    maxRequestsPerMinute: 240,
  });
  const config = {
    covePaths: [],
    scraping: { scraperDirectories: [], metadataServers: [server("one"), server("two")] },
    ui: {},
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

it("copies this browser's user agent into one server and validates with it", async () => {
  window.history.replaceState({}, "", "/settings/data-sources/metadata-servers");
  const queryClient = createAppQueryClient();
  queryClient.setDefaultOptions({ queries: { staleTime: Infinity, retry: false } });
  queryClient.setQueryData(["plugins", "tasks"], []);
  queryClient.setQueryData(["ffmpeg-capabilities"], { accelerators: [] });
  const validate = vi
    .spyOn(system, "validateMetadataServer")
    .mockResolvedValue({ valid: true, status: "Successfully authenticated as tester" });

  render(
    <QueryClientProvider client={queryClient}>
      <SettingsPage />
    </QueryClientProvider>,
  );

  const fields = await screen.findAllByRole("textbox", { name: "User agent" });
  expect(fields).toHaveLength(2);
  expect(fields[1]).toHaveValue("");

  fireEvent.click(screen.getAllByRole("button", { name: "Use this browser's" })[1]);
  expect(fields[0]).toHaveValue("");
  expect(fields[1]).toHaveValue(navigator.userAgent);

  fireEvent.click(screen.getAllByRole("button", { name: "Validate" })[1]);
  await waitFor(() =>
    expect(validate).toHaveBeenCalledWith(
      expect.objectContaining({ endpoint: "https://two.example/graphql", userAgent: navigator.userAgent }),
    ),
  );
  queryClient.clear();
});
