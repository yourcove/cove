import { getApiErrorCode, getApiValidationFailureDetail } from "./requestFailure";

/** What to tell someone whose attempt to set the owner's username and password was refused. */
export function getOwnerSetupFailureDetail(error: unknown): string {
  const code = getApiErrorCode(error);
  if (code === "SETUP_TOKEN_REQUIRED") return "This Cove is set up with a setup token. Enter it on the invite page.";
  return getApiValidationFailureDetail(error);
}

export type AuthenticationToggleStep = "turn-off" | "turn-on" | "ask-owner-sign-in" | "status-unknown";

/**
 * What ticking or clearing "Authentication required" should do. Turning it on while the owner has
 * no password would leave nobody able to sign in, so it is only turned on directly when the server
 * has confirmed that an owner can sign in. Without an answer from the server it is not turned on.
 */
export function resolveAuthenticationToggle(
  checked: boolean,
  status: { ownerExists: boolean } | undefined,
): AuthenticationToggleStep {
  if (!checked) return "turn-off";
  if (!status) return "status-unknown";
  return status.ownerExists ? "turn-on" : "ask-owner-sign-in";
}
