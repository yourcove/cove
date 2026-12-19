import { reportActionStatus } from "../state/actionStatus";
import { formatBatchDownloadSummary, type BatchDownloadResult } from "./batchDownloads";

export function reportBatchDownload(entityLabel: string, result: BatchDownloadResult) {
  reportActionStatus(
    formatBatchDownloadSummary(entityLabel, result),
    result.queuedCount === 0 || result.issues.length > 0,
  );
}
