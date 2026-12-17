import type { ReactNode } from "react";
import type { ImageFile } from "../api/types";

function FileDetailField({ label, value }: { label: string; value: ReactNode }) {
  return (
    <div className="rounded-xl border border-border bg-surface/40 px-4 py-3">
      <div className="text-xs font-semibold uppercase tracking-wide text-muted">{label}</div>
      <div className="mt-1 text-sm text-foreground">{value}</div>
    </div>
  );
}

/** An image file's path, name, dimensions, format and size, as the image page's File Info and Edit tabs show them. */
export function ImageFileDetailFields({ file }: { file: ImageFile }) {
  return (
    <dl className="grid gap-2 md:grid-cols-2">
      <div className="md:col-span-2">
        <FileDetailField label="Path" value={<span className="break-all font-mono text-[11px]">{file.path}</span>} />
      </div>
      <FileDetailField label="Filename" value={<span className="break-all">{file.basename}</span>} />
      <FileDetailField label="Dimensions" value={`${file.width} x ${file.height}`} />
      <FileDetailField label="Format" value={file.format} />
      <FileDetailField label="Size" value={`${(file.size / 1024 / 1024).toFixed(2)} MB`} />
    </dl>
  );
}
