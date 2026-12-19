import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { AuthBootstrapPage } from "../pages/AuthBootstrapPage";
import { OwnerSignInSetup } from "../pages/settings/OwnerSignInSetup";
import { resolveAuthenticationToggle } from "../utils/ownerSetupFailure";

const mocks = vi.hoisted(() => ({
  bootstrapStatus: vi.fn(),
  bootstrapOwner: vi.fn(),
  refreshMe: vi.fn(),
  setTokens: vi.fn(),
  navigateToUrl: vi.fn(),
}));

vi.mock("../api/client", () => ({
  auth: { bootstrapStatus: mocks.bootstrapStatus, bootstrapOwner: mocks.bootstrapOwner },
}));
vi.mock("../auth/AuthContext", () => ({ useAuth: () => ({ refreshMe: mocks.refreshMe }) }));
vi.mock("../auth/authStore", () => ({
  authStore: { clearShareCredentials: vi.fn(), setTokens: mocks.setTokens },
}));
vi.mock("../router/location", () => ({ navigateToUrl: mocks.navigateToUrl }));

function renderWithQueries(ui: React.ReactElement) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={queryClient}>{ui}</QueryClientProvider>);
}

function apiError(status: number, body: object) {
  return new Error(`API Error ${status}: ${JSON.stringify(body)}`);
}

beforeEach(() => {
  vi.clearAllMocks();
  mocks.bootstrapStatus.mockResolvedValue({
    ownerExists: false,
    authEnabled: true,
    hasSetupToken: false,
  });
  mocks.bootstrapOwner.mockResolvedValue({ token: "access", refreshToken: "refresh" });
});

describe("resolveAuthenticationToggle", () => {
  it("turns authentication on directly only when the server confirmed an owner can sign in", () => {
    expect(resolveAuthenticationToggle(true, { ownerExists: true })).toBe("turn-on");
    expect(resolveAuthenticationToggle(true, { ownerExists: false })).toBe("ask-owner-sign-in");
    // Still loading, or the request failed: never straight to on.
    expect(resolveAuthenticationToggle(true, undefined)).toBe("status-unknown");
    expect(resolveAuthenticationToggle(false, undefined)).toBe("turn-off");
  });
});

describe("OwnerSignInSetup", () => {
  it("sets the owner's sign-in, signs this browser in, and only then reports done", async () => {
    const user = userEvent.setup();
    const onDone = vi.fn();
    renderWithQueries(<OwnerSignInSetup onDone={onDone} onCancel={vi.fn()} />);

    await user.clear(screen.getByLabelText("Username"));
    await user.type(screen.getByLabelText("Username"), " captain ");
    await user.type(screen.getByLabelText("Password"), "longenough123");
    await user.type(screen.getByLabelText("Confirm password"), "longenough123");
    await user.click(screen.getByRole("button", { name: "Save and turn authentication on" }));

    expect(mocks.bootstrapOwner).toHaveBeenCalledWith("captain", "longenough123");
    expect(mocks.setTokens).toHaveBeenCalledWith("access", "refresh");
    expect(mocks.refreshMe).toHaveBeenCalled();
    expect(onDone).toHaveBeenCalledTimes(1);
  });

  it("stays open until authentication is on, and retries only that step when it fails", async () => {
    const user = userEvent.setup();
    const onDone = vi.fn().mockRejectedValueOnce(new Error("Config could not be saved.")).mockResolvedValue(undefined);
    renderWithQueries(<OwnerSignInSetup onDone={onDone} onCancel={vi.fn()} />);

    await user.type(screen.getByLabelText("Password"), "longenough123");
    await user.type(screen.getByLabelText("Confirm password"), "longenough123");
    await user.click(screen.getByRole("button", { name: "Save and turn authentication on" }));

    expect(await screen.findByRole("alert")).toHaveTextContent(
      "The owner's sign-in is saved, but authentication could not be turned on: Config could not be saved.",
    );
    expect(screen.getByLabelText("Password")).toBeDisabled();

    await user.click(screen.getByRole("button", { name: "Save and turn authentication on" }));

    expect(mocks.bootstrapOwner).toHaveBeenCalledTimes(1);
    expect(onDone).toHaveBeenCalledTimes(2);
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  it("does not ask the server when the passwords differ", async () => {
    const user = userEvent.setup();
    const onDone = vi.fn();
    renderWithQueries(<OwnerSignInSetup onDone={onDone} onCancel={vi.fn()} />);

    await user.type(screen.getByLabelText("Password"), "longenough123");
    await user.type(screen.getByLabelText("Confirm password"), "different12345");
    await user.click(screen.getByRole("button", { name: "Save and turn authentication on" }));

    expect(await screen.findByRole("alert")).toHaveTextContent("Passwords do not match.");
    expect(mocks.bootstrapOwner).not.toHaveBeenCalled();
    expect(onDone).not.toHaveBeenCalled();
  });

  it("shows the server's reason and leaves authentication off when the username is taken", async () => {
    const user = userEvent.setup();
    const onDone = vi.fn();
    mocks.bootstrapOwner.mockRejectedValue(
      apiError(409, { code: "USERNAME_TAKEN", message: "Username already in use." }),
    );
    renderWithQueries(<OwnerSignInSetup onDone={onDone} onCancel={vi.fn()} />);

    await user.type(screen.getByLabelText("Password"), "longenough123");
    await user.type(screen.getByLabelText("Confirm password"), "longenough123");
    await user.click(screen.getByRole("button", { name: "Save and turn authentication on" }));

    expect(await screen.findByRole("alert")).toHaveTextContent("Username already in use.");
    expect(onDone).not.toHaveBeenCalled();
    expect(mocks.setTokens).not.toHaveBeenCalled();
  });

  it("can be cancelled", async () => {
    const user = userEvent.setup();
    const onCancel = vi.fn();
    renderWithQueries(<OwnerSignInSetup onDone={vi.fn()} onCancel={onCancel} />);

    await user.click(screen.getByRole("button", { name: "Cancel" }));

    expect(onCancel).toHaveBeenCalledTimes(1);
    expect(mocks.bootstrapOwner).not.toHaveBeenCalled();
  });
});

describe("AuthBootstrapPage", () => {
  it("sets the owner's sign-in and opens Cove", async () => {
    const user = userEvent.setup();
    renderWithQueries(<AuthBootstrapPage />);

    await user.type(screen.getByLabelText("Password"), "longenough123");
    await user.type(screen.getByLabelText("Confirm password"), "longenough123");
    await user.click(screen.getByRole("button", { name: "Set owner sign-in" }));

    expect(mocks.bootstrapOwner).toHaveBeenCalledWith("owner", "longenough123");
    expect(mocks.setTokens).toHaveBeenCalledWith("access", "refresh");
    expect(mocks.navigateToUrl).toHaveBeenCalledWith("/", { replace: true });
  });

  it("shows a readable message when the server refuses a late attempt", async () => {
    const user = userEvent.setup();
    mocks.bootstrapOwner.mockRejectedValue(apiError(403, { code: "SETUP_TOKEN_REQUIRED", message: "ignored" }));
    renderWithQueries(<AuthBootstrapPage />);

    await user.type(screen.getByLabelText("Password"), "longenough123");
    await user.type(screen.getByLabelText("Confirm password"), "longenough123");
    await user.click(screen.getByRole("button", { name: "Set owner sign-in" }));

    expect(await screen.findByRole("alert")).toHaveTextContent("Enter it on the invite page");
    expect(mocks.navigateToUrl).not.toHaveBeenCalled();
  });
});
