import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { rolesApi, usersApi, type RoleRow } from "../api/client";
import { UsersTab } from "../pages/settings/AdminSections";

const granted = vi.hoisted(() => ({ permissions: [] as string[] }));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ hasPermission: (permission: string) => granted.permissions.includes(permission) }),
}));

async function openCreateUserDialog(permissions: string[]) {
  granted.permissions = permissions;
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <UsersTab />
    </QueryClientProvider>,
  );
  await vi.waitFor(() => expect(rolesApi.list).toHaveBeenCalled());
  fireEvent.click(await screen.findByRole("button", { name: "+ New user" }));
  await screen.findByText("Password setup");
}

describe("Create user dialog roles", () => {
  beforeEach(() => {
    vi.spyOn(usersApi, "list").mockResolvedValue([]);
    vi.spyOn(rolesApi, "list").mockResolvedValue([{ id: 1, name: "Member" } as RoleRow]);
  });

  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  it("offers the roles to someone who can assign them", async () => {
    await openCreateUserDialog(["users.write", "roles.read", "roles.write"]);

    expect(await screen.findByRole("checkbox", { name: /Member/ })).toBeTruthy();
  });

  it("leaves the roles out for someone who can only create users", async () => {
    await openCreateUserDialog(["users.write", "roles.read"]);

    expect(screen.queryByRole("checkbox", { name: /Member/ })).toBeNull();
  });
});
