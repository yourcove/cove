import type { FaceBatchOperationResult } from "../api/types";

/** The start of the reason the server gives for a face whose top match is no longer the one the list showed. */
const TOP_MATCH_CHANGED_REASON = "The top match changed";

const count = (value: number, noun: string) => `${value} ${noun}${value === 1 ? "" : "s"}`;
const wasOrWere = (value: number) => (value === 1 ? "was" : "were");

/**
 * What "Link suggested" did, for the note the faces list shows when some selected faces were not linked. A face
 * whose top match is no longer the one the list showed is left unlinked on purpose, so the user can look again.
 */
export function describeBatchLinkOutcome(result: FaceBatchOperationResult): string {
  const changed = result.skipped.filter((item) => item.reason.startsWith(TOP_MATCH_CHANGED_REASON)).length;
  const otherSkipped = result.skipped.length - changed;
  const parts = [`Linked ${count(result.succeeded.length, "face")}.`];
  if (changed > 0) {
    parts.push(
      `${count(changed, "face")} ${wasOrWere(changed)} left unlinked because the top match changed after the list loaded; the list now shows the new match.`,
    );
  }
  if (otherSkipped > 0) parts.push(`${count(otherSkipped, "other face")} ${wasOrWere(otherSkipped)} skipped.`);
  if (result.failed.length > 0) parts.push(`${count(result.failed.length, "face")} could not be linked.`);
  return parts.join(" ");
}
