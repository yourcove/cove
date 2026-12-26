import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { rolesApi, usersApi, type RoleRow, type UserRow } from "../api/client";
import { UsersTab } from "../pages/settings/AdminSections";

const granted = vi.hoisted(() => ({ permissions: [] as string[] }));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ hasPermission: (permission: string) => granted.permissions.includes(permission) }),
}));

async function renderUsers(permissions: string[]) {
  granted.permissions = permissions;
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <UsersTab />
    </QueryClientProvider>,
  );
  await waitFor(() => expect(rolesApi.list).toHaveBeenCalled());
}

async function openCreateUserDialog(permissions: string[]) {
  await renderUsers(permissions);
  fireEvent.click(await screen.findByRole("button", { name: "+ New user" }));
  await screen.findByText("Password setup");
}

async function saveNewEmail(permissions: string[], roles = ["Member"], removeMember = false) {
  const user = { id: 7, username: "sam", roles, isActive: true, email: "old@example.test" } as UserRow;
  vi.spyOn(usersApi, "list").mockResolvedValue([user]);
  const update = vi.spyOn(usersApi, "update").mockResolvedValue(user);
  const setRoles = vi.spyOn(usersApi, "setRoles").mockResolvedValue(user);
  await renderUsers(permissions);
  fireEvent.click((await screen.findAllByRole("button", { name: "Edit" }))[0]);
  fireEvent.change(await screen.findByDisplayValue("old@example.test"), { target: { value: "new@example.test" } });
  const offersRoles = screen.queryByRole("checkbox", { name: /Member/ }) !== null;
  if (removeMember) fireEvent.click(screen.getByRole("checkbox", { name: /Member/ }));
  fireEvent.click(screen.getByRole("button", { name: "Save" }));
  await waitFor(() => expect(screen.queryByText("Edit sam")).toBeNull());
  expect(update).toHaveBeenCalledWith(7, expect.objectContaining({ email: "new@example.test" }));
  return { offersRoles, setRoles };
}

describe("User dialog roles", () => {
  beforeEach(() => {
    vi.spyOn(usersApi, "list").mockResolvedValue([]);
    vi.spyOn(rolesApi, "list").mockResolvedValue([
      { id: 1, name: "Member", permissions: ["videos.read"] } as RoleRow,
      { id: 2, name: "Owner", permissions: ["*"] } as RoleRow,
    ]);
  });

  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  it("offers the roles to someone who can assign them", async () => {
    await openCreateUserDialog(["users.write", "roles.read", "roles.write", "videos.read"]);

    expect(await screen.findByRole("checkbox", { name: /Member/ })).toHaveProperty("disabled", false);
    // The first checkbox also answers to the label of the whole group.
    expect(screen.getAllByRole("checkbox", { name: /Owner/ }).at(-1)).toHaveProperty("disabled", true);
  });

  it("shows only the reason when a password link is refused", async () => {
    const user = { id: 7, username: "sam", roles: ["Owner"], isActive: true, hasPassword: true } as UserRow;
    vi.spyOn(usersApi, "list").mockResolvedValue([user]);
    vi.spyOn(usersApi, "invite").mockRejectedValue(
      new Error('API Error 403: {"code":"FORBIDDEN","message":"You need more permissions.","missing":["*"]}'),
    );
    await renderUsers(["users.invite"]);
    fireEvent.click((await screen.findAllByRole("button", { name: "Reset password" }))[0]);

    expect(await screen.findByText("You need more permissions.")).toBeTruthy();
  });

  it("saves an edited user without touching roles that cannot be assigned", async () => {
    const { offersRoles, setRoles } = await saveNewEmail(["users.write", "roles.read"]);

    expect(offersRoles).toBe(false);
    expect(setRoles).not.toHaveBeenCalled();
  });

  it("saves changed roles of an edited user for someone who can assign them", async () => {
    const permissions = ["users.write", "roles.read", "roles.write", "videos.read"];
    const { offersRoles, setRoles } = await saveNewEmail(permissions, ["Member"], true);

    expect(offersRoles).toBe(true);
    expect(setRoles).toHaveBeenCalledWith(7, []);
  });

  it("saves an edited user with more permissions without sending the unchanged roles", async () => {
    const { setRoles } = await saveNewEmail(["users.write", "roles.read", "roles.write"], ["Owner"]);

    expect(setRoles).not.toHaveBeenCalled();
  });

  it("leaves the roles out for someone who can only create users", async () => {
    await openCreateUserDialog(["users.write", "roles.read"]);

    expect(screen.queryByRole("checkbox", { name: /Member/ })).toBeNull();
  });
});
