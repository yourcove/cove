import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { InstallAppPrompt, installOffer, type InstallEnvironment } from "../components/InstallAppPrompt";

const phone: InstallEnvironment = { standalone: false, touch: true, ios: false, canPrompt: false };

describe("installOffer", () => {
  it.each<[string, Partial<InstallEnvironment>, ReturnType<typeof installOffer>]>([
    ["an iPhone browser tab", { ios: true }, "ios-instructions"],
    ["a phone whose browser offered an install prompt", { canPrompt: true }, "browser-prompt"],
    ["an iPhone whose browser offered an install prompt", { ios: true, canPrompt: true }, "browser-prompt"],
    ["a phone with no way to install", {}, null],
    ["Cove already opened from the home screen", { ios: true, standalone: true }, null],
    ["a desktop browser, even with an install prompt", { touch: false, canPrompt: true }, null],
  ])("for %s", (_label, overrides, expected) => {
    expect(installOffer({ ...phone, ...overrides })).toBe(expected);
  });
});

describe("InstallAppPrompt", () => {
  const store = new Map<string, string>();

  function stubDevice({ userAgent, coarse }: { userAgent: string; coarse: boolean }) {
    vi.stubGlobal("localStorage", {
      getItem: (key: string) => store.get(key) ?? null,
      setItem: (key: string, value: string) => void store.set(key, value),
    });
    vi.stubGlobal("matchMedia", (query: string) => ({ matches: coarse && query === "(pointer: coarse)" }));
    vi.spyOn(navigator, "userAgent", "get").mockReturnValue(userAgent);
  }

  afterEach(() => {
    store.clear();
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it("tells an iPhone user how to add Cove to the home screen and stays dismissed", async () => {
    stubDevice({ userAgent: "Mozilla/5.0 (iPhone; CPU iPhone OS 27_3 like Mac OS X)", coarse: true });
    const first = render(<InstallAppPrompt />);

    expect(screen.getByText(/Add to Home Screen/)).toBeTruthy();

    await userEvent.click(screen.getByRole("button", { name: "Dismiss install prompt" }));
    expect(screen.queryByText(/Add to Home Screen/)).toBeNull();

    first.unmount();
    render(<InstallAppPrompt />);
    expect(screen.queryByText(/Add to Home Screen/)).toBeNull();
  });

  it("shows nothing in a desktop browser", () => {
    stubDevice({ userAgent: "Mozilla/5.0 (Windows NT 10.0; Win64; x64)", coarse: false });

    const { container } = render(<InstallAppPrompt />);

    expect(container.innerHTML).toBe("");
  });
});
