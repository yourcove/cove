import { useState, type ReactNode } from "react";
import type { MetadataServerVideoMatch } from "../api/types";

const LONG_TEXT = 320;

function Field({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="grid grid-cols-[5.5rem_minmax(0,1fr)] gap-x-3 px-3 py-1.5 sm:grid-cols-[7.25rem_minmax(0,1fr)]">
      <dt className="text-xs text-muted">{label}</dt>
      <dd className="min-w-0 break-words text-xs text-secondary">{children}</dd>
    </div>
  );
}

function Names({ names }: { names: string[] }) {
  return (
    <span className="flex flex-wrap gap-1">
      {names.map((name) => (
        <span key={name} className="max-w-full truncate rounded-full border border-border px-2 py-0.5 text-[11px]">
          {name}
        </span>
      ))}
    </span>
  );
}

/**
 * The record of a match the row does not use now, to compare with the one it does. It only says what the
 * record holds: what an import would change is worked out once the match is chosen.
 */
export function SavedMatchRecord({ match }: { match: MetadataServerVideoMatch }) {
  const [expanded, setExpanded] = useState(false);
  const details = match.details?.trim();
  const long = (details?.length ?? 0) > LONG_TEXT;
  const performers = [...new Set(match.performerNames)];
  const tags = [...new Set(match.tagNames)];
  const urls = [...new Set(match.urls)];
  if (!details && !match.director && !performers.length && !tags.length && !urls.length)
    return <p className="px-3 py-2 text-xs text-muted">The record has no more details.</p>;
  return (
    <dl className="py-1">
      {details ? (
        <Field label="Details">
          <span className={`whitespace-pre-line ${long && !expanded ? "line-clamp-3" : ""}`}>{details}</span>
          {long ? (
            <button
              type="button"
              aria-expanded={expanded}
              onClick={(event) => {
                event.stopPropagation();
                setExpanded((value) => !value);
              }}
              className="mt-0.5 block text-[11px] text-accent hover:underline"
            >
              {expanded ? "Show less" : "Show all"}
            </button>
          ) : null}
        </Field>
      ) : null}
      {match.director ? <Field label="Director">{match.director}</Field> : null}
      {performers.length ? (
        <Field label="Performers">
          <Names names={performers} />
        </Field>
      ) : null}
      {tags.length ? (
        <Field label="Tags">
          <Names names={tags} />
        </Field>
      ) : null}
      {urls.length ? (
        <Field label="URLs">
          <Names names={urls} />
        </Field>
      ) : null}
    </dl>
  );
}
