import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import { expect, it, vi } from "vitest";
import { ExtensionEntityActions } from "../components/ExtensionEntityActions";
import { ExtensionSelectionActions } from "../components/ExtensionSelectionActions";

vi.mock("../extensions/ExtensionLoader", () => {
  const actions = [{ id: "trim", label: "Trim", extensionId: "example", entityTypes: ["video"], icon: "scissors" }];
  return { useExtensions: () => ({ getActionsForContext: () => actions }) };
});

it.each([
  ["toolbar", () => <ExtensionEntityActions entityType="video" entityId={1} />],
  ["menu", () => <ExtensionEntityActions entityType="video" entityId={1} renderMode="menu" />],
  ["bulk", () => <ExtensionSelectionActions entityType="video" selectedIds={new Set([1])} />],
])("shows the icon a %s action declares", async (_place, renderActions) => {
  render(<QueryClientProvider client={new QueryClient()}>{renderActions()}</QueryClientProvider>);
  await waitFor(() =>
    expect(screen.getByRole("button", { name: "Trim" }).querySelector("svg")).toHaveClass("lucide-scissors"),
  );
});
