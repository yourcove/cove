import { useState, useMemo, useCallback } from "react";
import { useQuery, useMutation, useQueryClient } from "@tanstack/react-query";
import { videos } from "../api/client";
import type { FindFilter } from "../api/types";
import { Search, ChevronDown, Loader2, Check } from "lucide-react";

interface Props {
  onNavigate: (r: any) => void;
}

// ===== Token / Regex helpers =====

const RECIPES = [
  "{title}.{ext}",
  "{title}{d}{i}.{ext}",
  "{performer} - {title}.{ext}",
  "{studio} - {title}.{ext}",
  "{date}.{title}.{ext}",
  "{performer} - {date} - {title}.{ext}",
  "{studio}.{date}.{performer}.{title}.{ext}",
];

type TokenKind = "title" | "date" | "performer" | "tag" | "studio" | "ext" | "ignore" | "delimiter";

interface PatternToken {
  kind: TokenKind;
  groupIndex: number; // -1 for non-capturing
}

const TOKEN_REGEX_MAP: Record<TokenKind, { regex: string; capturing: boolean }> = {
  title: { regex: "(.+?)", capturing: true },
  date: { regex: String.raw`(\d{4}[\.\-]\d{2}[\.\-]\d{2}|\d{2}[\.\-]\d{2}[\.\-]\d{4}|\d{6,8})`, capturing: true },
  performer: { regex: "(.+?)", capturing: true },
  tag: { regex: "(.+?)", capturing: true },
  studio: { regex: "(.+?)", capturing: true },
  ext: { regex: String.raw`\w+`, capturing: false },
  ignore: { regex: ".+?", capturing: false },
  delimiter: { regex: "", capturing: false },
};

interface ParseResult {
  title?: string;
  date?: string;
  performer?: string;
  tag?: string;
  studio?: string;
}

function escapeRegex(value: string) {
  return value.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}

function escapeCharClass(value: string) {
  return value.replace(/[\\\]\-^]/g, "\\$&");
}

function buildSeparatorPattern(whitespaceReplacement: string) {
  const chars = new Set([".", "-", "_", " "]);
  if (whitespaceReplacement.trim()) chars.add(whitespaceReplacement.trim()[0]);
  return `[${[...chars].map(escapeCharClass).join("")}]+`;
}

function isSeparatorChar(value: string, whitespaceReplacement: string) {
  return (
    value === "." ||
    value === "-" ||
    value === "_" ||
    value === " " ||
    (!!whitespaceReplacement.trim() && value === whitespaceReplacement.trim()[0])
  );
}

function literalToRegex(value: string, whitespaceReplacement: string) {
  const separatorPattern = buildSeparatorPattern(whitespaceReplacement);
  let output = "";
  let inSeparatorRun = false;

  for (const char of value) {
    if (isSeparatorChar(char, whitespaceReplacement)) {
      if (!inSeparatorRun) output += separatorPattern;
      inSeparatorRun = true;
    } else {
      output += escapeRegex(char);
      inSeparatorRun = false;
    }
  }

  return output;
}

function cleanParsedValue(value: string, whitespaceReplacement: string) {
  return value.replace(new RegExp(buildSeparatorPattern(whitespaceReplacement), "g"), " ").trim();
}

function compilePattern(
  pattern: string,
  whitespaceReplacement: string,
): { regex: RegExp; tokens: PatternToken[] } | null {
  if (!pattern.trim()) return null;

  const tokens: PatternToken[] = [];
  let regexStr = "^";
  let groupIdx = 0;

  // Split pattern into segments of tokens and literal separators
  const parts = pattern.split(/(\{[^}]*\})/);

  for (const part of parts) {
    if (!part) continue;

    const tokenMatch = part.match(/^\{(\w*)\}$/);
    if (tokenMatch) {
      const raw = tokenMatch[1].toLowerCase();
      let kind: TokenKind;
      if (raw === "" || raw === "ignore" || raw === "i") {
        kind = "ignore";
      } else if (raw === "d") {
        kind = "delimiter";
      } else if (raw in TOKEN_REGEX_MAP) {
        kind = raw as TokenKind;
      } else {
        kind = "ignore";
      }
      const spec =
        kind === "delimiter"
          ? { regex: buildSeparatorPattern(whitespaceReplacement), capturing: false }
          : TOKEN_REGEX_MAP[kind];
      regexStr += spec.regex;
      if (spec.capturing) {
        groupIdx++;
        tokens.push({ kind, groupIndex: groupIdx });
      } else {
        tokens.push({ kind, groupIndex: -1 });
      }
    } else {
      // Literal text – treat separator chars as flexible separators
      regexStr += literalToRegex(part, whitespaceReplacement);
    }
  }

  regexStr += "$";

  try {
    return { regex: new RegExp(regexStr, "i"), tokens };
  } catch {
    return null;
  }
}

function applyPattern(
  basename: string,
  compiled: { regex: RegExp; tokens: PatternToken[] },
  ignoredWords: string[],
  capitalizeTitle: boolean,
  whitespaceReplacement: string,
): ParseResult | null {
  const match = basename.match(compiled.regex);
  if (!match) return null;

  const result: ParseResult = {};

  for (const token of compiled.tokens) {
    if (token.groupIndex < 0) continue;
    let value = match[token.groupIndex];
    if (value === undefined) continue;

    // Clean up separators for readability
    value = cleanParsedValue(value, whitespaceReplacement);

    if (token.kind === "title") {
      // Strip ignored words
      if (ignoredWords.length > 0) {
        const lowerIgnored = ignoredWords.map((w) => w.toLowerCase());
        value = value
          .split(/\s+/)
          .filter((w) => !lowerIgnored.includes(w.toLowerCase()))
          .join(" ");
      }
      if (capitalizeTitle) {
        value = value
          .split(/\s+/)
          .map((w) => (w.length > 0 ? w[0].toUpperCase() + w.slice(1).toLowerCase() : w))
          .join(" ");
      }
      result.title = value;
    } else if (token.kind === "date") {
      // Normalise date separators to dashes
      result.date = value.replace(new RegExp(buildSeparatorPattern(whitespaceReplacement), "g"), "-");
    } else if (token.kind === "performer") {
      result.performer = value;
    } else if (token.kind === "tag") {
      result.tag = value;
    } else if (token.kind === "studio") {
      result.studio = value;
    }
  }

  return result;
}

// ===== Per-row edit state =====

interface RowState {
  videoId: number;
  basename: string;
  parsed: ParseResult | null;
  editedTitle?: string;
  editedDate?: string;
  selected: boolean;
}

// ===== Component =====

export function VideoFilenameParserPage(_props: Props) {
  // Pattern config
  const [pattern, setPattern] = useState("{title}.{ext}");
  const [ignoredWordsStr, setIgnoredWordsStr] = useState("");
  const [whitespaceReplacement, setWhitespaceReplacement] = useState("_");
  const [capitalizeTitle, setCapitalizeTitle] = useState(false);
  const [ignoreOrganized, setIgnoreOrganized] = useState(false);
  const [perPage, setPerPage] = useState(40);
  const [showRecipes, setShowRecipes] = useState(false);

  // Query trigger
  const [queryEnabled, setQueryEnabled] = useState(false);
  const [appliedConfig, setAppliedConfig] = useState<{
    pattern: string;
    ignoredWords: string[];
    whitespaceReplacement: string;
    capitalizeTitle: boolean;
    ignoreOrganized: boolean;
    perPage: number;
  } | null>(null);

  // Rows
  const [rows, setRows] = useState<RowState[]>([]);

  const queryClient = useQueryClient();

  const filter: FindFilter = useMemo(
    () => ({ page: 1, perPage: appliedConfig?.perPage ?? perPage }),
    [appliedConfig?.perPage, perPage],
  );

  const { data, isLoading, isFetching } = useQuery({
    queryKey: ["videos-parser", filter, appliedConfig],
    queryFn: () => videos.find(filter),
    enabled: queryEnabled && appliedConfig !== null,
  });

  // Reparse whenever data or config changes
  const [parsedSource, setParsedSource] = useState({ data, appliedConfig });
  if (parsedSource.data !== data || parsedSource.appliedConfig !== appliedConfig) {
    setParsedSource({ data, appliedConfig });
    if (data?.items && appliedConfig) {
      const compiled = compilePattern(appliedConfig.pattern, appliedConfig.whitespaceReplacement);
      if (!compiled) {
        setRows([]);
      } else {
        const items = appliedConfig.ignoreOrganized ? data.items.filter((s) => !s.organized) : data.items;

        const newRows: RowState[] = items.map((video) => {
          const file = video.files[0];
          const basename = file?.basename ?? "";
          const parsed = compiled
            ? applyPattern(
                basename,
                compiled,
                appliedConfig.ignoredWords,
                appliedConfig.capitalizeTitle,
                appliedConfig.whitespaceReplacement,
              )
            : null;
          return {
            videoId: video.id,
            basename,
            parsed,
            selected: false,
          };
        });

        setRows(newRows);
      }
    }
  }

  // ===== Actions =====

  const handleFind = useCallback(() => {
    const words = ignoredWordsStr
      .split(/\s+/)
      .map((w) => w.trim())
      .filter(Boolean);
    setAppliedConfig({
      pattern,
      ignoredWords: words,
      whitespaceReplacement,
      capitalizeTitle,
      ignoreOrganized,
      perPage,
    });
    setQueryEnabled(true);
  }, [pattern, ignoredWordsStr, whitespaceReplacement, capitalizeTitle, ignoreOrganized, perPage]);

  const handleSelectAll = useCallback((checked: boolean) => {
    setRows((prev) => prev.map((r) => ({ ...r, selected: checked })));
  }, []);

  const handleToggle = useCallback((idx: number) => {
    setRows((prev) => prev.map((r, i) => (i === idx ? { ...r, selected: !r.selected } : r)));
  }, []);

  const handleEditTitle = useCallback((idx: number, value: string) => {
    setRows((prev) => prev.map((r, i) => (i === idx ? { ...r, editedTitle: value } : r)));
  }, []);

  const handleEditDate = useCallback((idx: number, value: string) => {
    setRows((prev) => prev.map((r, i) => (i === idx ? { ...r, editedDate: value } : r)));
  }, []);

  const selectedRows = useMemo(() => rows.filter((r) => r.selected && r.parsed), [rows]);
  const allSelected = rows.length > 0 && rows.every((r) => r.selected);

  // Apply mutation
  const applyMut = useMutation({
    meta: { suppressGlobalError: true },
    mutationFn: async () => {
      const updates = selectedRows.map((r) => {
        const title = r.editedTitle ?? r.parsed?.title;
        const date = r.editedDate ?? r.parsed?.date;
        return videos.update(r.videoId, {
          ...(title !== undefined ? { title } : {}),
          ...(date !== undefined ? { date } : {}),
          // Only what the person corrected here is theirs.
          generatedFields: [...(isTitleEdited(r) ? [] : ["title"]), ...(isDateEdited(r) ? [] : ["date"])],
        });
      });
      await Promise.all(updates);
    },
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["videos"] });
      queryClient.invalidateQueries({ queryKey: ["videos-parser"] });
    },
  });

  // ===== Render helpers =====

  const displayTitle = (r: RowState) => r.editedTitle ?? r.parsed?.title ?? "";
  const displayDate = (r: RowState) => r.editedDate ?? r.parsed?.date ?? "";
  const isTitleEdited = (r: RowState) => r.editedTitle !== undefined && r.editedTitle !== (r.parsed?.title ?? "");
  const isDateEdited = (r: RowState) => r.editedDate !== undefined && r.editedDate !== (r.parsed?.date ?? "");

  return (
    <div className="min-h-screen bg-surface text-foreground p-6">
      <h1 className="text-2xl font-bold mb-6">Video Filename Parser</h1>

      {/* ===== Pattern Input Section ===== */}
      <div className="bg-card rounded-lg p-5 mb-6 space-y-4">
        {/* Pattern row */}
        <div className="flex flex-wrap items-end gap-4">
          <div className="flex-1 min-w-[300px]">
            <label className="block text-sm font-medium text-secondary mb-1">Filename Pattern</label>
            <div className="flex gap-2">
              <input
                type="text"
                value={pattern}
                onChange={(e) => setPattern(e.target.value)}
                placeholder="{title}.{ext}"
                className="flex-1 bg-card border border-border rounded px-3 py-2 text-sm text-foreground focus:outline-none focus:border-accent"
              />
              {/* Recipe dropdown */}
              <div className="relative">
                <button
                  type="button"
                  onClick={() => setShowRecipes(!showRecipes)}
                  className="flex items-center gap-1 bg-card border border-border rounded px-3 py-2 text-sm text-secondary hover:bg-card-hover"
                >
                  Recipes
                  <ChevronDown className="w-4 h-4" />
                </button>
                {showRecipes && (
                  <div className="absolute right-0 mt-1 w-80 bg-card border border-border rounded shadow-lg z-10">
                    {RECIPES.map((r) => (
                      <button
                        key={r}
                        type="button"
                        onClick={() => {
                          setPattern(r);
                          setShowRecipes(false);
                        }}
                        className="block w-full text-left px-3 py-2 text-sm text-foreground hover:bg-card-hover font-mono"
                      >
                        {r}
                      </button>
                    ))}
                  </div>
                )}
              </div>
            </div>
            <p className="text-xs text-secondary mt-1">
              Tokens: <code className="text-secondary">{"{title}"}</code>{" "}
              <code className="text-secondary">{"{date}"}</code> <code className="text-secondary">{"{performer}"}</code>{" "}
              <code className="text-secondary">{"{tag}"}</code> <code className="text-secondary">{"{studio}"}</code>{" "}
              <code className="text-secondary">{"{ext}"}</code> <code className="text-secondary">{"{d}"}</code>{" "}
              (delimiter) <code className="text-secondary">{"{i}"}</code> (ignored){" "}
              <code className="text-secondary">{"{}"}</code> (ignored)
            </p>
          </div>
        </div>

        {/* Options row */}
        <div className="flex flex-wrap items-end gap-4">
          <div className="min-w-[200px]">
            <label className="block text-sm font-medium text-secondary mb-1">Ignored Words</label>
            <input
              type="text"
              value={ignoredWordsStr}
              onChange={(e) => setIgnoredWordsStr(e.target.value)}
              placeholder="e.g. 720p 1080p bluray"
              className="w-full bg-card border border-border rounded px-3 py-2 text-sm text-foreground focus:outline-none focus:border-accent"
            />
          </div>

          <div className="w-32">
            <label className="block text-sm font-medium text-secondary mb-1">Space Char</label>
            <input
              type="text"
              value={whitespaceReplacement}
              onChange={(e) => setWhitespaceReplacement(e.target.value.slice(0, 1))}
              placeholder="_"
              className="w-full bg-card border border-border rounded px-3 py-2 text-sm text-foreground focus:outline-none focus:border-accent"
            />
          </div>

          <label className="flex items-center gap-2 cursor-pointer select-none">
            <input
              type="checkbox"
              checked={capitalizeTitle}
              onChange={(e) => setCapitalizeTitle(e.target.checked)}
              className="rounded bg-card border-border text-accent focus:ring-accent"
            />
            <span className="text-sm text-secondary">Capitalize Title</span>
          </label>

          <label className="flex items-center gap-2 cursor-pointer select-none">
            <input
              type="checkbox"
              checked={ignoreOrganized}
              onChange={(e) => setIgnoreOrganized(e.target.checked)}
              className="rounded bg-card border-border text-accent focus:ring-accent"
            />
            <span className="text-sm text-secondary">Ignore Organized</span>
          </label>

          <div>
            <label className="block text-sm font-medium text-secondary mb-1">Page Size</label>
            <select
              value={perPage}
              onChange={(e) => setPerPage(Number(e.target.value))}
              className="bg-card border border-border rounded px-3 py-2 text-sm text-foreground focus:outline-none focus:border-accent"
            >
              <option value={20}>20</option>
              <option value={40}>40</option>
              <option value={100}>100</option>
            </select>
          </div>

          <button
            type="button"
            onClick={handleFind}
            disabled={!pattern.trim()}
            className="flex items-center gap-2 bg-accent hover:bg-accent-hover disabled:opacity-50 disabled:cursor-not-allowed text-white rounded px-4 py-2 text-sm font-medium"
          >
            <Search className="w-4 h-4" />
            Find
          </button>
        </div>
      </div>

      {/* ===== Loading ===== */}
      {(isLoading || isFetching) && queryEnabled && (
        <div className="flex items-center gap-2 text-secondary mb-4">
          <Loader2 className="w-5 h-5 animate-spin" />
          Loading videos…
        </div>
      )}

      {/* ===== Results Table ===== */}
      {rows.length > 0 && (
        <>
          <div className="bg-card rounded-lg overflow-hidden">
            <div className="overflow-x-auto">
              <table className="w-full text-sm">
                <thead>
                  <tr className="border-b border-border text-left text-secondary">
                    <th className="px-3 py-3 w-10">
                      <input
                        type="checkbox"
                        checked={allSelected}
                        onChange={(e) => handleSelectAll(e.target.checked)}
                        className="rounded bg-card border-border text-accent focus:ring-accent"
                      />
                    </th>
                    <th className="px-3 py-3">Filename</th>
                    <th className="px-3 py-3">Title</th>
                    <th className="px-3 py-3 w-40">Date</th>
                    <th className="px-3 py-3">Performers</th>
                    <th className="px-3 py-3">Tags</th>
                    <th className="px-3 py-3">Studio</th>
                  </tr>
                </thead>
                <tbody>
                  {rows.map((row, idx) => (
                    <tr
                      key={row.videoId}
                      className={`border-b border-border/50 hover:bg-card-hover ${!row.parsed ? "opacity-50" : ""}`}
                    >
                      <td className="px-3 py-2">
                        <input
                          type="checkbox"
                          checked={row.selected}
                          onChange={() => handleToggle(idx)}
                          disabled={!row.parsed}
                          className="rounded bg-card border-border text-accent focus:ring-accent disabled:opacity-30"
                        />
                      </td>
                      <td
                        className="px-3 py-2 font-mono text-xs text-secondary max-w-[300px] truncate"
                        title={row.basename}
                      >
                        {row.basename}
                      </td>
                      <td className="px-3 py-2">
                        {row.parsed ? (
                          <input
                            type="text"
                            value={displayTitle(row)}
                            onChange={(e) => handleEditTitle(idx, e.target.value)}
                            className={`w-full bg-card border rounded px-2 py-1 text-sm text-foreground focus:outline-none focus:border-accent ${
                              isTitleEdited(row) ? "border-yellow-500" : "border-border"
                            }`}
                          />
                        ) : (
                          <span className="text-secondary italic">no match</span>
                        )}
                      </td>
                      <td className="px-3 py-2">
                        {row.parsed?.date !== undefined ? (
                          <input
                            type="text"
                            value={displayDate(row)}
                            onChange={(e) => handleEditDate(idx, e.target.value)}
                            placeholder="YYYY-MM-DD"
                            className={`w-full bg-card border rounded px-2 py-1 text-sm text-foreground focus:outline-none focus:border-accent ${
                              isDateEdited(row) ? "border-yellow-500" : "border-border"
                            }`}
                          />
                        ) : (
                          <span className="text-secondary">—</span>
                        )}
                      </td>
                      <td className="px-3 py-2 text-secondary">
                        {row.parsed?.performer ?? <span className="text-secondary">—</span>}
                      </td>
                      <td className="px-3 py-2 text-secondary">
                        {row.parsed?.tag ?? <span className="text-secondary">—</span>}
                      </td>
                      <td className="px-3 py-2 text-secondary">
                        {row.parsed?.studio ?? <span className="text-secondary">—</span>}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>

          {/* Footer */}
          <div className="flex items-center justify-between mt-4">
            <span className="text-sm text-secondary">
              {selectedRows.length} of {rows.length} selected
              {rows.filter((r) => !r.parsed).length > 0 && <> · {rows.filter((r) => !r.parsed).length} unmatched</>}
            </span>
            <button
              type="button"
              onClick={() => applyMut.mutate()}
              disabled={selectedRows.length === 0 || applyMut.isPending}
              className="flex items-center gap-2 bg-green-600 hover:bg-green-700 disabled:opacity-50 disabled:cursor-not-allowed text-white rounded px-5 py-2 text-sm font-medium"
            >
              {applyMut.isPending ? <Loader2 className="w-4 h-4 animate-spin" /> : <Check className="w-4 h-4" />}
              Apply
            </button>
          </div>

          {applyMut.isSuccess && (
            <div className="mt-3 text-sm text-green-400">Successfully updated {selectedRows.length} video(s).</div>
          )}
          {applyMut.isError && (
            <div className="mt-3 text-sm text-red-400">Error applying changes: {(applyMut.error as Error).message}</div>
          )}
        </>
      )}

      {/* Empty state after search */}
      {queryEnabled && !isLoading && !isFetching && rows.length === 0 && appliedConfig && (
        <div className="text-center text-secondary py-12">
          No videos matched the pattern. Try a different pattern or check that videos have files.
        </div>
      )}
    </div>
  );
}
