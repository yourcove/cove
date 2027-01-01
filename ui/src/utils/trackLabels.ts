/** The language code in its shortest standard form, so that "eng" and "en" compare equal, or null when unknown. */
export function canonicalLanguage(language: string | null | undefined): string | null {
  const code = language?.trim();
  if (!code || code.toLowerCase() === "und") return null;
  try {
    return Intl.getCanonicalLocales(code)[0] ?? code;
  } catch {
    // Not a language tag, so keep what the file says.
    return code;
  }
}

/** The name of a language in the browser's own language, or null when unknown. */
export function languageName(language: string | null | undefined): string | null {
  const code = canonicalLanguage(language);
  if (!code) return null;
  try {
    return new Intl.DisplayNames(undefined, { type: "language" }).of(code) ?? code;
  } catch {
    return code;
  }
}

/** Numbers the tracks that have no name and those that would read the same as another. */
export function distinctTrackLabels(names: readonly string[]): string[] {
  return names.map((name, index) => {
    if (!name) return `Track ${index + 1}`;
    return names.indexOf(name) === names.lastIndexOf(name) ? name : `${name} (track ${index + 1})`;
  });
}
