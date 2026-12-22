import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { StrictMode, useState } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { AuthProvider, useAuth } from "../auth/AuthContext";
import { authStore } from "../auth/authStore";

const mocks = vi.hoisted(() => ({
  me: vi.fn(),
  API_REQUEST_TIMEOUT_MS: 15_000,
  serverAwareFetch: vi.fn(),
}));

vi.mock("../api/client", () => ({
  auth: { me: mocks.me },
  nextAccessTokenRefreshAt: () => null,
  refreshAccessTokenIfDue: async () => {},
}));

vi.mock("../state/serverAvailability", () => ({
  API_REQUEST_TIMEOUT_MS: 15_000,
  serverAwareFetch: mocks.serverAwareFetch,
}));

function ExternalLoginProbe() {
  const { externalLoginRedeem, user } = useAuth();
  const [result, setResult] = useState<string>("idle");

  return (
    <div>
      <button
        type="button"
        onClick={() => {
          void externalLoginRedeem("browser-bound-code").then((value) => {
            setResult(value.ok ? "ok" : (value.error ?? "failed"));
          });
        }}
      >
        Redeem
      </button>
      <div data-testid="result">{result}</div>
      <div data-testid="username">{user?.username ?? "anonymous"}</div>
    </div>
  );
}

const meResponse = {
  user: { id: "17", username: "existing-user", kind: "user" as const },
  permissions: ["videos.read"],
  readGrantedEntityKinds: [],
};

describe("AuthProvider external authentication", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    authStore.clear();
    mocks.me.mockRejectedValue(new Error("not authenticated"));
  });

  it("loads an ambient request-level principal without client-side tokens", async () => {
    mocks.me.mockResolvedValue(meResponse);

    render(
      <AuthProvider authEnabled>
        <ExternalLoginProbe />
      </AuthProvider>,
    );

    await waitFor(() => expect(screen.getByTestId("username")).toHaveTextContent("existing-user"));
    expect(mocks.me).toHaveBeenCalledTimes(1);
    expect(authStore.getAccessToken()).toBeNull();
    expect(authStore.getRefreshToken()).toBeNull();
    expect(mocks.serverAwareFetch).not.toHaveBeenCalled();
  });

  it("stores standard Cove tokens and refreshes the authenticated user", async () => {
    mocks.me.mockRejectedValueOnce(new Error("not authenticated")).mockResolvedValueOnce(meResponse);
    mocks.serverAwareFetch.mockResolvedValue(
      new Response(
        JSON.stringify({
          token: "access-token",
          refreshToken: "refresh-token",
          username: "existing-user",
        }),
        {
          status: 200,
          headers: { "Content-Type": "application/json" },
        },
      ),
    );

    render(
      <AuthProvider authEnabled>
        <ExternalLoginProbe />
      </AuthProvider>,
    );

    await waitFor(() => expect(mocks.me).toHaveBeenCalledTimes(1));
    fireEvent.click(screen.getByRole("button", { name: "Redeem" }));

    await waitFor(() => expect(screen.getByTestId("result")).toHaveTextContent("ok"));
    expect(screen.getByTestId("username")).toHaveTextContent("existing-user");
    expect(authStore.getAccessToken()).toBe("access-token");
    expect(authStore.getRefreshToken()).toBe("refresh-token");
    expect(mocks.me).toHaveBeenCalledTimes(2);

    const [, request] = mocks.serverAwareFetch.mock.calls[0];
    expect(request).toMatchObject({ method: "POST" });
    expect(JSON.parse(String(request.body))).toEqual({ code: "browser-bound-code" });
  });

  it("does not store tokens when the one-time code is rejected", async () => {
    mocks.serverAwareFetch.mockResolvedValue(new Response(null, { status: 401 }));

    render(
      <AuthProvider authEnabled>
        <ExternalLoginProbe />
      </AuthProvider>,
    );

    await waitFor(() => expect(mocks.me).toHaveBeenCalledTimes(1));
    fireEvent.click(screen.getByRole("button", { name: "Redeem" }));

    await waitFor(() => {
      expect(screen.getByTestId("result")).toHaveTextContent("External sign-in expired or was already used.");
    });
    expect(authStore.getAccessToken()).toBeNull();
    expect(authStore.getRefreshToken()).toBeNull();
    expect(mocks.me).toHaveBeenCalledTimes(1);
  });
});

describe("AuthProvider share passwords", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    authStore.clear();
    authStore.setShareToken("test-share");
  });

  it("shows one masked field and allows a rejected password to be retried", async () => {
    mocks.me.mockImplementation(async () => {
      if (authStore.getSharePassword() === "accepted") return meResponse;
      throw new Error("not authenticated");
    });

    render(
      <StrictMode>
        <AuthProvider authEnabled>
          <ExternalLoginProbe />
        </AuthProvider>
      </StrictMode>,
    );

    const password = await screen.findByLabelText("Share password");
    expect(password).toHaveAttribute("type", "password");
    expect(mocks.me).toHaveBeenCalledTimes(1);
    fireEvent.change(password, { target: { value: "rejected" } });
    fireEvent.click(screen.getByRole("button", { name: "Open share" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Could not open this share");
    expect(authStore.getSharePassword()).toBeNull();

    fireEvent.change(password, { target: { value: "accepted" } });
    fireEvent.click(screen.getByRole("button", { name: "Open share" }));
    expect(await screen.findByTestId("username")).toHaveTextContent("existing-user");
    expect(authStore.getSharePassword()).toBe("accepted");
  });

  it("restores an existing session when the password screen is cancelled", async () => {
    authStore.setTokens("existing-access", "existing-refresh");
    mocks.me.mockImplementation(async () => {
      if (!authStore.getShareToken()) return meResponse;
      throw new Error("not authenticated");
    });

    render(
      <AuthProvider authEnabled>
        <ExternalLoginProbe />
      </AuthProvider>,
    );

    fireEvent.click(await screen.findByRole("button", { name: "Cancel" }));
    expect(await screen.findByTestId("username")).toHaveTextContent("existing-user");
    expect(authStore.getShareToken()).toBeNull();
    expect(authStore.getAccessToken()).toBe("existing-access");
  });
});
