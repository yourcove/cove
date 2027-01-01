import { useExtensionRuntimeSettled } from "../extensions/ExtensionLoader";

/**
 * Stands in for an extension's tab that was opened before the extension loaded. All extensions load
 * together, so one that hangs can hold back this tab. The message then replaces the spinner.
 */
export function ExtensionTabLoading() {
  if (useExtensionRuntimeSettled()) {
    return (
      <p role="status" className="p-4 text-muted">
        This tab is not available yet, because extensions are still loading.
      </p>
    );
  }
  return (
    <div role="status" aria-label="Loading tab" className="flex h-64 items-center justify-center">
      <div className="h-8 w-8 animate-spin rounded-full border-b-2 border-accent" />
    </div>
  );
}
