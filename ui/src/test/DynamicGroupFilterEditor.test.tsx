import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { DynamicGroupFilterEditor, serializeDynamicGroupFilterQuery } from "../components/DynamicGroupFilterEditor";

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ hasPermission: () => true, user: { kind: "user" } }),
}));

describe("DynamicGroupFilterEditor", () => {
  it("offers another path condition for the images of a group", async () => {
    const user = userEvent.setup();
    const queryJson = serializeDynamicGroupFilterQuery(
      ["image"],
      {},
      { image: { pathCriterion: { value: "/a", modifier: "UNDER_PATH" } } },
    );
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <DynamicGroupFilterEditor queryJson={queryJson} onChange={vi.fn()} />
      </QueryClientProvider>,
    );

    await user.click(screen.getByRole("button", { name: /^Filters/ }));
    await user.click(await screen.findByRole("tab", { name: /^Path/ }));

    expect(await screen.findByRole("button", { name: "Add another Path" })).toBeInTheDocument();
  });
});
