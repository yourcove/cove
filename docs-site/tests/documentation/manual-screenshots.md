# User Guide and manual screenshots

The website and in-app guide both read the images referenced by the JSON topics in `docs/feature-guides/`. The annotated PNG sources live in `ui/public/manual/screenshots/`. Updating a PNG alone does not refresh the shared guide.

Use the [complete capture instructions](../../README.md#refresh-all-documentation-screenshots) for a release. The full command runs the Playwright suites serially, then runs `scripts/refresh-guide-images.mjs` only after all tests pass. That script maps annotated PNGs and public gallery originals to the corresponding guide files, using lossless WebP where required. It leaves separate crops and unrelated illustrations alone.

For a focused refresh, choose the relevant command from the repository root.

```sh
source gitignored/dev/agent.env
npm --prefix docs-site run capture:manual-getting-started
npm --prefix docs-site run capture:manual-list-pages
npm --prefix docs-site run capture:manual-search-browsing
npm --prefix docs-site run capture:manual-content-types
npm --prefix docs-site run capture:manual-settings-access
npm --prefix docs-site run capture:manual-organization-playback
npm --prefix docs-site run capture:manual-video-metadata
npm --prefix docs-site run capture:manual-troubleshooting
```

The filter dialog, tagged video timeline, tagger evidence and SRT player tests write directly to the shared assets folder. For mapped images, run `node docs-site/scripts/refresh-guide-images.mjs` after the focused capture. This reads all mapped source files. Review the resulting diff before publishing.

Use role or label locators, check the intended state before capture and block engagement writes. The manual helpers draw colored callouts from the live element bounds. Check their positions, the visible data and the guide captions together. Keep examples fictional and use capture-only overrides for private values. The captions example exposes only the SRT track from a demo video that also has a WebVTT sidecar.

The tagged timeline capture imports `fixtures/last-waltz.mp4` into the demo library. This 72-second sequence uses generated stills. A two-second cutaway separates the two Kissing ranges. The test captures the Raw profile and checks the joined range in Default.
