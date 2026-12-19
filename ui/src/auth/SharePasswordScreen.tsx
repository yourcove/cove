import { useId, useRef, useState, type FormEvent } from "react";
import { auth } from "../api/client";
import type { MeResponse } from "../api/types";
import { authStore } from "./authStore";

export function SharePasswordScreen({ onComplete }: { onComplete: (me: MeResponse | null) => void }) {
  const titleId = useId();
  const errorId = useId();
  const inputRef = useRef<HTMLInputElement>(null);
  const [password, setPassword] = useState("");
  const [pending, setPending] = useState(false);
  const [failed, setFailed] = useState(false);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (pending || !password) return;

    setPending(true);
    setFailed(false);
    authStore.setSharePassword(password);
    try {
      onComplete(await auth.me());
    } catch {
      authStore.setSharePassword(null);
      setFailed(true);
      setPending(false);
      inputRef.current?.focus();
      inputRef.current?.select();
    }
  }

  return (
    <main
      aria-labelledby={titleId}
      className="flex min-h-screen items-center justify-center bg-background p-4"
      onKeyDown={(event) => {
        if (event.key === "Escape" && !pending) onComplete(null);
      }}
    >
      <div className="w-full max-w-sm rounded-lg border border-border bg-surface p-6 shadow-lg">
        <h1 id={titleId} className="mb-4 text-xl font-semibold text-foreground">
          Open shared link
        </h1>
        <form onSubmit={submit} className="space-y-4">
          <label className="block text-sm text-secondary">
            Share password
            <input
              ref={inputRef}
              autoFocus
              type="password"
              autoComplete="current-password"
              value={password}
              readOnly={pending}
              onChange={(event) => {
                setPassword(event.target.value);
                setFailed(false);
              }}
              aria-invalid={failed}
              aria-describedby={failed ? errorId : undefined}
              className="mt-1 w-full rounded border border-border bg-background px-3 py-2 text-foreground focus:outline-none focus:ring-2 focus:ring-accent"
            />
          </label>
          {failed && (
            <p id={errorId} role="alert" className="text-sm text-red-400">
              Could not open this share. Check the password and try again.
            </p>
          )}
          <div className="flex justify-end gap-3">
            <button
              type="button"
              disabled={pending}
              onClick={() => onComplete(null)}
              className="rounded px-3 py-2 text-sm text-secondary hover:text-foreground disabled:opacity-60"
            >
              Cancel
            </button>
            <button
              type="submit"
              disabled={!password || pending}
              className="rounded bg-accent px-3 py-2 text-sm font-medium text-white hover:bg-accent-hover disabled:opacity-60"
            >
              {pending ? "Opening…" : "Open share"}
            </button>
          </div>
        </form>
      </div>
    </main>
  );
}
