import { QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import { expect, it, vi } from "vitest";
import { SettingsPage } from "../pages/SettingsPage";
import { createAppQueryClient } from "../queryClient";

vi.mock("../state/AppConfigContext", () => {
  const config = { covePaths: [], scraping: { scraperDirectories: [] }, ui: {} };
  return { useAppConfig: () => ({ config, configLoading: false, statusLoading: false }) };
});

vi.mock("../auth/AuthContext", () => {
  const hasPermission = () => true;
  return { useAuth: () => ({ authEnabled: false, user: null, hasPermission }) };
});

vi.mock("../extensions/ExtensionLoader", () => {
  const tab = { extensionId: "example", order: 1 };
  const extensions = {
    settingsTabs: [
      { ...tab, key: "cuts", label: "Cuts", icon: "scissors" },
      { ...tab, key: "typo", label: "Typo", icon: "not-an-icon" },
    ],
    loaded: true,
    getSettingsPanelsForTab: () => [],
    resolveComponent: () => null,
  };
  return { useExtensions: () => extensions };
});

it("shows the icon an extension settings tab declares, and Plug for an unknown name", async () => {
  window.history.replaceState({}, "", "/settings/cuts");
  const queryClient = createAppQueryClient();
  queryClient.setDefaultOptions({ queries: { enabled: false } });

  render(
    <QueryClientProvider client={queryClient}>
      <SettingsPage />
    </QueryClientProvider>,
  );

  const icon = (name: string) => screen.getByRole("button", { name }).querySelector("svg");
  await waitFor(() => expect(icon("Cuts")).toHaveClass("lucide-scissors"));
  expect(icon("Typo")).toHaveClass("lucide-plug");
});
