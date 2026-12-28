import { fireEvent, render, screen, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactElement } from "react";
import { describe, expect, it, vi } from "vitest";
import type { AuthContextValue } from "../auth/AuthContext";
import { AuthContext } from "../auth/optionalAuth";
import { FilterDialog } from "../components/FilterDialog";
import {
  AUDIO_CRITERIA,
  GALLERY_CRITERIA,
  GROUP_CRITERIA,
  IMAGE_CRITERIA,
  PERFORMER_CRITERIA,
  STUDIO_CRITERIA,
  TAG_CRITERIA,
  TEXT_CRITERIA,
  VIDEO_CRITERIA,
} from "../components/filterCriteriaCatalogs";

function renderAs(user: { id: string; kind: string } | null, ui: ReactElement, permissions = ["*"]) {
  const auth = {
    user,
    hasPermission: (permission: string) => permissions.includes("*") || permissions.includes(permission),
  } as unknown as AuthContextValue;
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <AuthContext.Provider value={auth}>{ui}</AuthContext.Provider>
    </QueryClientProvider>,
  );
}

function dialog(activeFilter: Record<string, unknown> = {}, onApply = vi.fn()) {
  return (
    <FilterDialog open onClose={vi.fn()} criteria={VIDEO_CRITERIA} activeFilter={activeFilter} onApply={onApply} />
  );
}

const signedIn = { id: "7", kind: "user" };
const shareLink = { id: "share", kind: "shareLink" };
const saveForLaterTab = () => screen.queryByRole("tab", { name: /Save for Later/ });

describe("Save for Later filter", () => {
  it.each([
    ["video", VIDEO_CRITERIA],
    ["image", IMAGE_CRITERIA],
    ["gallery", GALLERY_CRITERIA],
    ["audio", AUDIO_CRITERIA],
    ["text", TEXT_CRITERIA],
    ["performer", PERFORMER_CRITERIA],
    ["studio", STUDIO_CRITERIA],
    ["tag", TAG_CRITERIA],
    ["group", GROUP_CRITERIA],
  ] as const)("is in the %s criteria, gated on saving that type", (hostType, criteria) => {
    expect(criteria).toContainEqual(
      expect.objectContaining({
        label: "Save for Later",
        type: "bool",
        filterKey: "saveForLaterCriterion",
        bookmarkHostType: hostType,
      }),
    );
  });

  it("applies saved and not saved", () => {
    const onApply = vi.fn();
    renderAs(signedIn, dialog({ saveForLaterCriterion: { value: true } }, onApply));

    fireEvent.click(saveForLaterTab()!);
    fireEvent.click(within(screen.getByRole("tabpanel")).getByRole("button", { name: "False" }));
    fireEvent.click(screen.getByRole("button", { name: /Apply/ }));

    expect(onApply).toHaveBeenCalledWith(expect.objectContaining({ saveForLaterCriterion: { value: false } }));
  });

  it("is found by the word bookmark", () => {
    renderAs(signedIn, dialog());
    fireEvent.change(screen.getByRole("searchbox", { name: "Search filter criteria" }), {
      target: { value: "bookmark" },
    });
    expect(saveForLaterTab()).toBeInTheDocument();
  });

  it("is hidden from users who cannot save the type, unless it is already active", () => {
    const guest = renderAs(shareLink, dialog());
    expect(saveForLaterTab()).not.toBeInTheDocument();
    guest.unmount();

    const withoutVideos = renderAs(signedIn, dialog(), ["images.read"]);
    expect(saveForLaterTab()).not.toBeInTheDocument();
    withoutVideos.unmount();

    renderAs(shareLink, dialog({ saveForLaterCriterion: { value: true } }));
    expect(saveForLaterTab()).toBeInTheDocument();
  });

  it("follows the same rule inside a related filter", () => {
    const openPerformers = () => fireEvent.click(screen.getByRole("tab", { name: /Related Performers/ }));
    const performerFilters = () => within(screen.getByRole("tablist", { name: "Available performer filters" }));
    const member = renderAs(signedIn, dialog());
    openPerformers();
    expect(performerFilters().getByRole("tab", { name: /Save for Later/ })).toBeInTheDocument();
    member.unmount();

    renderAs(shareLink, dialog());
    openPerformers();
    expect(performerFilters().queryByRole("tab", { name: /Save for Later/ })).not.toBeInTheDocument();
    expect(performerFilters().getByRole("tab", { name: /^Favorite/ })).toBeInTheDocument();
  });
});
