import { useQueryClient } from "@tanstack/react-query";
import { useState, type FormEvent } from "react";
import { auth } from "../../api/client";
import { authStore } from "../../auth/authStore";
import { useAuth } from "../../auth/AuthContext";
import { getOwnerSetupFailureDetail } from "../../utils/ownerSetupFailure";

/**
 * Asks for the owner's username and password before authentication is turned on for the first
 * time. The owner account already exists and holds everything recorded so far; this only gives
 * it a way to sign in, and signs this browser in as it.
 */
export function OwnerSignInSetup({
  onDone,
  onCancel,
}: {
  /** Turns authentication on. The form stays open, and reports a failure, until this has finished. */
  onDone: () => void | Promise<void>;
  onCancel: () => void;
}) {
  const { refreshMe } = useAuth();
  const queryClient = useQueryClient();
  const [username, setUsername] = useState("owner");
  const [password, setPassword] = useState("");
  const [confirmPassword, setConfirmPassword] = useState("");
  const [submitting, setSubmitting] = useState(false);
  // The sign-in is set once; if turning authentication on then fails, only that step is retried.
  const [signInSaved, setSignInSaved] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function onSubmit(event: FormEvent) {
    event.preventDefault();
    setError(null);
    if (password !== confirmPassword) {
      setError("Passwords do not match.");
      return;
    }

    setSubmitting(true);
    try {
      if (!signInSaved) {
        const response = await auth.bootstrapOwner(username.trim(), password);
        authStore.clearShareCredentials();
        authStore.setTokens(response.token, response.refreshToken);
        setSignInSaved(true);
        await queryClient.invalidateQueries({ queryKey: ["auth", "bootstrap-status"] });
        await refreshMe();
      }
    } catch (err) {
      setError(getOwnerSetupFailureDetail(err));
      setSubmitting(false);
      return;
    }

    try {
      await onDone();
    } catch (err) {
      setError(
        `The owner's sign-in is saved, but authentication could not be turned on: ${err instanceof Error ? err.message : String(err)} Select the button again to retry.`,
      );
    } finally {
      setSubmitting(false);
    }
  }

  const inputClass =
    "w-full rounded-lg border border-border bg-card px-3 py-2 text-foreground outline-none focus:border-accent";

  return (
    <form onSubmit={onSubmit} className="space-y-3 rounded-lg border border-accent/50 bg-background px-3 py-3">
      <div>
        <div className="font-medium text-foreground">Set the owner&apos;s sign-in first</div>
        <div className="mt-1 text-sm text-secondary">
          With authentication on, you sign in as the owner. Choose its username and password now. Your ratings, history
          and preferences so far stay with this account.
        </div>
      </div>
      <div className="grid gap-3 md:grid-cols-3">
        <label className="block text-sm text-secondary">
          Username
          <input
            type="text"
            autoComplete="username"
            value={username}
            onChange={(event) => setUsername(event.target.value)}
            disabled={submitting || signInSaved}
            className={`mt-1 ${inputClass}`}
          />
        </label>
        <label className="block text-sm text-secondary">
          Password
          <input
            type="password"
            autoComplete="new-password"
            value={password}
            onChange={(event) => setPassword(event.target.value)}
            disabled={submitting || signInSaved}
            className={`mt-1 ${inputClass}`}
          />
        </label>
        <label className="block text-sm text-secondary">
          Confirm password
          <input
            type="password"
            autoComplete="new-password"
            value={confirmPassword}
            onChange={(event) => setConfirmPassword(event.target.value)}
            disabled={submitting || signInSaved}
            className={`mt-1 ${inputClass}`}
          />
        </label>
      </div>
      {error ? (
        <div role="alert" className="rounded-lg border border-red-700/50 bg-red-900/20 px-3 py-2 text-sm text-red-300">
          {error}
        </div>
      ) : null}
      <div className="flex justify-end gap-2">
        <button
          type="button"
          onClick={onCancel}
          disabled={submitting}
          className="rounded-lg border border-border px-3 py-2 text-sm font-medium text-foreground hover:border-accent disabled:opacity-50"
        >
          Cancel
        </button>
        <button
          type="submit"
          disabled={submitting || !username.trim() || !password || !confirmPassword}
          className="rounded-lg bg-accent px-3 py-2 text-sm font-medium text-accent-foreground hover:opacity-90 disabled:opacity-50"
        >
          {submitting ? "Saving..." : "Save and turn authentication on"}
        </button>
      </div>
    </form>
  );
}
