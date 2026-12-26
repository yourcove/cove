import { QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { auth, system } from "../api/client";
import type { CoveConfig } from "../api/types";
import { SettingsPage } from "../pages/SettingsPage";
import { createAppQueryClient } from "../queryClient";

const isOwner = vi.hoisted(() => ({ value: true }));

vi.mock("../state/AppConfigContext", () => {
  const config = {
    covePaths: [],
    scraping: { scraperDirectories: [], metadataServers: [] },
    ui: {},
    security: { enabled: false, allowAnonymousShareLinks: true },
    interface: { menuItems: [] },
    videoExtensions: [],
    imageExtensions: [],
    galleryExtensions: [],
    excludePatterns: [],
    excludeImagePatterns: [],
    excludeGalleryPatterns: [],
    galleryCoverRegex: "",
  };
  return { useAppConfig: () => ({ config, configLoading: false, statusLoading: false }) };
});

vi.mock("../auth/AuthContext", () => {
  const hasPermission = (key: string) => key !== "*" || isOwner.value;
  return { useAuth: () => ({ authEnabled: false, user: null, refreshMe: async () => {}, hasPermission }) };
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

const pause = (ms: number) => act(async () => new Promise<void>((resolve) => setTimeout(resolve, ms)));

/**
 * Opens Settings, fills in the owner form and submits it; the first configuration save stays pending.
 * With `behindAutoSave` that first save is an auto-save of another setting, started before the form
 * is submitted, so the form has to wait behind it.
 */
async function submitOwnerSignIn(firstSave: "succeeds" | "fails" = "succeeds", behindAutoSave = false) {
  window.history.replaceState({}, "", "/settings/security-access/authentication");
  const queryClient = createAppQueryClient();
  queryClient.setDefaultOptions({ queries: { retry: false } });
  vi.spyOn(auth, "bootstrapStatus").mockResolvedValue({ ownerExists: false, authEnabled: false, hasSetupToken: false });
  vi.spyOn(auth, "bootstrapOwner").mockResolvedValue({ token: "a", refreshToken: "b" } as never);
  let finishFirstSave = () => {};
  const saveConfig = vi
    .spyOn(system, "saveConfig")
    .mockImplementationOnce(
      (config) =>
        new Promise<CoveConfig>((resolve, reject) => {
          finishFirstSave = () =>
            firstSave === "succeeds" ? resolve(config) : reject(new Error("delayed save failed"));
        }),
    )
    .mockImplementation(async (config) => config);

  render(
    <QueryClientProvider client={queryClient}>
      <SettingsPage />
    </QueryClientProvider>,
  );
  fireEvent.click(await screen.findByLabelText("Authentication required"));
  for (const name of ["Password", "Confirm password"]) {
    fireEvent.change(await screen.findByLabelText(name), { target: { value: "sampletest" } });
  }
  if (behindAutoSave) {
    fireEvent.click(screen.getByLabelText("Allow anonymous share links"));
    await pause(1000);
  }
  fireEvent.click(screen.getByText("Save and turn authentication on"));
  await waitFor(() => expect(saveConfig).toHaveBeenCalled());
  await waitFor(() => expect(screen.getByLabelText("Authentication required")).toBeChecked());
  const saves = () =>
    saveConfig.mock.calls.map(([config]) => [config.security.enabled, config.security.allowAnonymousShareLinks]);
  return { saves, finishFirstSave: () => act(async () => finishFirstSave()) };
}

describe("Settings, turning authentication on through the owner sign-in form", () => {
  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  it("saves the configuration once when nothing else is changed", async () => {
    const { saves, finishFirstSave } = await submitOwnerSignIn();
    await pause(1050);
    await finishFirstSave();
    await pause(1050);

    expect(saves()).toEqual([[true, true]]);
    expect(screen.getByLabelText("Authentication required")).toBeChecked();
    expect(screen.queryByText("Save and turn authentication on")).toBeNull();
  });

  it("keeps a setting changed just before the save finishes, with authentication on", async () => {
    const { saves, finishFirstSave } = await submitOwnerSignIn();
    fireEvent.click(screen.getByLabelText("Allow anonymous share links"));
    await finishFirstSave();
    await pause(1050);

    expect(saves()).toEqual([
      [true, true],
      [true, false],
    ]);
  });

  it("keeps authentication on when a setting changed during a slow save is auto-saved first", async () => {
    const { saves, finishFirstSave } = await submitOwnerSignIn();
    fireEvent.click(screen.getByLabelText("Allow anonymous share links"));
    await pause(1050);
    await finishFirstSave();
    await pause(1050);

    expect(saves()).toEqual([
      [true, true],
      [true, false],
    ]);
    expect(screen.getByLabelText("Authentication required")).toBeChecked();
  });

  it("saves nothing more when its save fails, and stays open with authentication off", async () => {
    const { saves, finishFirstSave } = await submitOwnerSignIn("fails");
    await finishFirstSave();
    await pause(1050);

    expect(saves()).toEqual([[true, true]]);
    expect(screen.getByLabelText("Authentication required")).not.toBeChecked();
    expect(screen.getByText(/authentication could not be turned on/)).toBeInTheDocument();
  });

  it("saves a setting changed during its save only afterwards, so a failure cannot undo a later save", async () => {
    const { saves, finishFirstSave } = await submitOwnerSignIn("fails");
    fireEvent.click(screen.getByLabelText("Allow anonymous share links"));
    await pause(1050);
    expect(saves()).toEqual([[true, true]]);
    await finishFirstSave();
    await pause(1050);

    expect(saves()).toEqual([
      [true, true],
      [false, false],
    ]);
    expect(screen.getByLabelText("Authentication required")).not.toBeChecked();
    expect(screen.getByText(/authentication could not be turned on/)).toBeInTheDocument();
  });
});

describe("Settings, owner sign-in form submitted while another setting is being saved", () => {
  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  it("saves once, after the save under way, and locks the checkbox until then", async () => {
    const { saves, finishFirstSave } = await submitOwnerSignIn("succeeds", true);
    await pause(1000);
    expect(saves()).toEqual([[false, false]]);
    expect(screen.getByLabelText("Authentication required")).toBeDisabled();
    await finishFirstSave();
    await pause(1000);

    expect(saves()).toEqual([
      [false, false],
      [true, false],
    ]);
    expect(screen.getByLabelText("Authentication required")).toBeEnabled();
    expect(screen.getByLabelText("Authentication required")).toBeChecked();
  });

  it("reports a failed save and does not send it again by itself", async () => {
    const { saves, finishFirstSave } = await submitOwnerSignIn("succeeds", true);
    vi.mocked(system.saveConfig).mockRejectedValueOnce(new Error("save failed"));
    await pause(1000);
    await finishFirstSave();
    await pause(1000);

    expect(saves()).toEqual([
      [false, false],
      [true, false],
    ]);
    expect(screen.getByText(/authentication could not be turned on/)).toBeInTheDocument();
    expect(screen.getByLabelText("Authentication required")).not.toBeChecked();
  });
});

describe("Settings auto-save", () => {
  afterEach(() => {
    isOwner.value = true;
    cleanup();
    vi.restoreAllMocks();
  });

  it("saves a setting that is changed back while the first change is still being saved", async () => {
    window.history.replaceState({}, "", "/settings/security-access/authentication");
    const queryClient = createAppQueryClient();
    queryClient.setDefaultOptions({ queries: { retry: false } });
    vi.spyOn(auth, "bootstrapStatus").mockResolvedValue({
      ownerExists: true,
      authEnabled: false,
      hasSetupToken: false,
    });
    let finishFirstSave = () => {};
    const saveConfig = vi
      .spyOn(system, "saveConfig")
      .mockImplementationOnce(
        (config) =>
          new Promise<CoveConfig>((resolve) => {
            finishFirstSave = () => resolve(config);
          }),
      )
      .mockImplementation(async (config) => config);
    render(
      <QueryClientProvider client={queryClient}>
        <SettingsPage />
      </QueryClientProvider>,
    );
    const shareLinks = () => screen.getByLabelText("Allow anonymous share links");

    fireEvent.click(await screen.findByLabelText("Allow anonymous share links"));
    await pause(1050);
    fireEvent.click(shareLinks());
    await pause(1050);
    expect(saveConfig.mock.calls.map(([config]) => config.security.allowAnonymousShareLinks)).toEqual([false]);
    await act(async () => finishFirstSave());
    await pause(100);

    expect(saveConfig.mock.calls.map(([config]) => config.security.allowAnonymousShareLinks)).toEqual([false, true]);
    expect(shareLinks()).toBeChecked();
  });

  it("lets only an owner change whom Cove trusts", async () => {
    window.history.replaceState({}, "", "/settings/security-access/authentication");
    isOwner.value = false;
    render(
      <QueryClientProvider client={createAppQueryClient()}>
        <SettingsPage />
      </QueryClientProvider>,
    );

    expect(await screen.findByLabelText("Authentication required")).toHaveProperty("disabled", true);
    expect(screen.getByText("Add trusted host").closest("fieldset")).toHaveProperty("disabled", true);
    expect(screen.getByLabelText("Allow anonymous share links")).toHaveProperty("disabled", false);
  });
});
