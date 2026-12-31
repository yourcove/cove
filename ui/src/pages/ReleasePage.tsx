import { createPortal } from "react-dom";
import { useRef } from "react";
import Markdown from "react-markdown";
import { useAuth } from "../auth/AuthContext";
import { LoadedImage } from "../components/LoadedImage";
import { useAppConfig } from "../state/AppConfigContext";
import { visibleReleases, releaseTitle, releaseUrl } from "../data/changelog";
import { documentAction } from "../data/documentActions";

const images = import.meta.glob<string>("../../../docs/feature-guides/assets/*", {
  eager: true,
  query: "?url",
  import: "default",
});

function Screenshot({ src, alt }: { src: string; alt: string }) {
  const ref = useRef<HTMLDialogElement>(null);
  return (
    <>
      <button
        className="my-4 block w-full cursor-zoom-in overflow-hidden rounded-xl border border-border bg-surface hover:border-accent"
        onClick={() => ref.current?.showModal()}
      >
        <LoadedImage src={src} alt={alt} loading="lazy" className="mx-auto max-h-96 object-contain" />
        <span className="block p-2 text-xs text-secondary">{alt} · Enlarge</span>
      </button>
      {createPortal(
        <dialog
          ref={ref}
          aria-label={alt}
          className="m-auto max-h-[95dvh] max-w-[96vw] rounded-xl bg-card text-foreground backdrop:bg-black/80"
        >
          <form method="dialog" className="sticky top-0 flex justify-end bg-card p-2">
            <button className="rounded bg-surface px-4 py-2">Close</button>
          </form>
          <LoadedImage src={src} alt={alt} className="max-h-[83dvh] object-contain" />
        </dialog>,
        document.body,
      )}
    </>
  );
}

export function ReleaseMarkdown({ text }: { text: string }) {
  const { hasPermission } = useAuth();
  return (
    <div className="space-y-4 leading-7 text-secondary [overflow-wrap:anywhere] [&_strong]:text-foreground [&_code]:rounded [&_code]:bg-surface [&_code]:px-1 [&_pre]:overflow-auto [&_ol]:list-decimal [&_ol]:pl-5 [&_ul]:list-disc [&_ul]:pl-5 [&_li]:mb-3 [&_h2]:mt-10 [&_h2]:text-2xl [&_h2]:font-semibold [&_h2]:tracking-tight [&_h2]:text-foreground [&_h3]:mt-6 [&_h3]:text-lg [&_h3]:font-semibold [&_h3]:text-foreground">
      <Markdown
        skipHtml
        components={{
          a: ({ href, children }) => {
            const url = href?.startsWith("#try-") ? documentAction(href.slice(5), hasPermission) : undefined;
            return url ? (
              <a
                className="inline-flex rounded-lg bg-accent px-4 py-2 text-sm font-semibold text-background hover:opacity-90"
                href={url}
                onClick={(event) => {
                  if (!event.ctrlKey && !event.metaKey && !event.shiftKey)
                    history.replaceState(history.state, "", href);
                }}
                ref={(element) => {
                  if (element && location.hash === href) {
                    element.focus({ preventScroll: true });
                    element.scrollIntoView({ block: "center" });
                  }
                }}
              >
                {children} →
              </a>
            ) : (
              <span>
                {children}
                {href?.startsWith("#try-") ? " (unavailable for this account)" : ""}
              </span>
            );
          },
          img: ({ src, alt }) => {
            const asset =
              typeof src === "string" && src.startsWith("../feature-guides/assets/")
                ? images["../../../docs/" + src.slice(3)]
                : undefined;
            return asset ? <Screenshot src={asset} alt={alt || "Screenshot"} /> : null;
          },
        }}
      >
        {text}
      </Markdown>
    </div>
  );
}
export default function ReleasePage() {
  const { status, statusLoading } = useAppConfig();
  const releases = visibleReleases(status?.version);
  const version = new URLSearchParams(location.search).get("version");
  const release = version ? releases.find((r) => r.version === version) : releases[0];
  if (!status && statusLoading && (!version || version === "next"))
    return <p role="status">Loading release history…</p>;
  if (!release)
    return (
      <a href="/releases" className="text-accent">
        Release unavailable. Browse release history →
      </a>
    );
  return (
    <article className="mx-auto max-w-4xl bg-background/90 px-4 py-6 sm:px-8 sm:py-12">
      <nav className="mb-7 flex flex-wrap items-center justify-between gap-3 text-sm">
        <a className="text-secondary hover:text-accent" href="/settings/system-info/about">
          ← About Cove
        </a>
        <select
          aria-label="Release history"
          className="rounded-lg border border-border bg-card px-3 py-2 text-foreground"
          value={release.version}
          onChange={(event) => window.location.assign(releaseUrl(event.target.value))}
        >
          {releases.map((r) => (
            <option key={r.version} value={r.version}>
              {releaseTitle(r.version)} · {r.date || "In development"}
            </option>
          ))}
        </select>
      </nav>
      <header className="border-b border-border pb-7">
        <p className="text-xs font-semibold uppercase tracking-widest text-accent">
          What’s new · {release.date || "In development"}
        </p>
        <h1 className="my-3 text-4xl font-bold tracking-tight text-foreground sm:text-5xl">
          {releaseTitle(release.version)}
        </h1>
        {release.version === "next" && (
          <p className="mb-4 text-sm text-secondary">
            This preview covers work in progress. Features may change before release.
          </p>
        )}
        {release.summary && (
          <p className="text-lg leading-7 sm:text-xl sm:leading-8 text-secondary">{release.summary}</p>
        )}
      </header>
      <ReleaseMarkdown text={release.body} />
      {release.details && (
        <details className="mt-10 rounded-xl border border-border bg-card p-5">
          <summary className="cursor-pointer font-semibold text-foreground">Detailed changelog</summary>
          <ReleaseMarkdown text={release.details} />
        </details>
      )}
      <a className="mt-10 inline-block text-sm text-accent" href="/settings/system-info/about">
        ← Back to About
      </a>
    </article>
  );
}
