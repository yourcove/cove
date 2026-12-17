import { useEffect, useState } from "react";

const DISMISSED_KEY = "cove.installPrompt.dismissed";

/** Chromium's install event; it is not in the DOM typings. */
interface BeforeInstallPromptEvent extends Event {
  prompt: () => Promise<unknown>;
}

export type InstallOffer = "browser-prompt" | "ios-instructions" | null;

export interface InstallEnvironment {
  /** Already running from the home screen. */
  standalone: boolean;
  /** A phone or tablet: the offer is about touch use, so a desktop browser is left alone. */
  touch: boolean;
  /** iOS and iPadOS have no install API; the user has to go through the share sheet. */
  ios: boolean;
  /** The browser handed over an install prompt it is willing to show. */
  canPrompt: boolean;
}

/** Which way, if any, this device can install Cove to its home screen. */
export function installOffer(env: InstallEnvironment): InstallOffer {
  if (env.standalone || !env.touch) return null;
  if (env.canPrompt) return "browser-prompt";
  return env.ios ? "ios-instructions" : null;
}

function readEnvironment(canPrompt: boolean): InstallEnvironment {
  const nav = navigator as Navigator & { standalone?: boolean };
  const matches = (query: string) => typeof window.matchMedia === "function" && window.matchMedia(query).matches;
  return {
    standalone: nav.standalone === true || matches("(display-mode: standalone)"),
    touch: matches("(pointer: coarse)"),
    // iPadOS reports itself as a Mac, so a touch-capable "Mac" is an iPad.
    ios: /iPad|iPhone|iPod/.test(nav.userAgent) || (nav.platform === "MacIntel" && nav.maxTouchPoints > 1),
    canPrompt,
  };
}

function readDismissed(): boolean {
  try {
    return localStorage.getItem(DISMISSED_KEY) === "1";
  } catch {
    return false;
  }
}

// The browser fires its install event once, soon after load and possibly before React has mounted,
// so it is captured at module load and handed to whichever prompt renders later.
let pendingPrompt: BeforeInstallPromptEvent | null = null;
const promptListeners = new Set<() => void>();
if (typeof window !== "undefined") {
  window.addEventListener("beforeinstallprompt", (event) => {
    event.preventDefault();
    pendingPrompt = event as BeforeInstallPromptEvent;
    for (const listener of promptListeners) listener();
  });
  window.addEventListener("appinstalled", () => {
    pendingPrompt = null;
    for (const listener of promptListeners) listener();
  });
}

/**
 * Offers to put Cove on the home screen of a phone or tablet that is still using it in a browser tab.
 * Opened from the home screen Cove runs full screen, and on iOS that is the only mode in which the
 * interface cannot be zoomed by an accidental pinch. Dismissing it is remembered on the device.
 */
export function InstallAppPrompt() {
  const [, rerender] = useState(0);
  const [dismissed, setDismissed] = useState(readDismissed);

  useEffect(() => {
    const listener = () => rerender((n) => n + 1);
    promptListeners.add(listener);
    return () => {
      promptListeners.delete(listener);
    };
  }, []);

  const offer = dismissed ? null : installOffer(readEnvironment(pendingPrompt !== null));
  if (!offer) return null;

  const dismiss = () => {
    try {
      localStorage.setItem(DISMISSED_KEY, "1");
    } catch {
      // Storage may be unavailable (private mode); the prompt then stays hidden until the page reloads.
    }
    setDismissed(true);
  };

  const install = () => {
    const prompt = pendingPrompt;
    pendingPrompt = null;
    rerender((n) => n + 1);
    void prompt?.prompt();
  };

  return (
    <div
      role="status"
      className="styled-dropdown-panel fixed bottom-4 left-4 right-4 z-[18980] rounded-lg border border-accent/40! bg-card p-4 shadow-xl sm:right-auto sm:max-w-md"
    >
      <p className="font-semibold">Install Cove as an app</p>
      <p className="mt-1 text-sm text-secondary">
        {offer === "ios-instructions"
          ? "Open your browser's Share menu and choose Add to Home Screen to use Cove as an app, for a better mobile experience."
          : "Add Cove to your home screen to use it as an app, for a better mobile experience."}
      </p>
      <div className="mt-3 flex items-center justify-between gap-4">
        {offer === "browser-prompt" ? (
          <button type="button" className="text-sm text-accent underline" onClick={install}>
            Install
          </button>
        ) : (
          <span />
        )}
        <button type="button" className="text-sm text-secondary" onClick={dismiss} aria-label="Dismiss install prompt">
          {offer === "ios-instructions" ? "Got it" : "Not now"}
        </button>
      </div>
    </div>
  );
}
