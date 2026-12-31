---
name: prepare-release
description: Prepare or refresh Cove’s upcoming release article during development, or finalize release notes and generated artifacts before tagging.
---

## Choose the operation

- **Prepare** when there is no draft. Find the previous stable release on the intended line with `git tag --merged HEAD --sort=-v:refname` and inspect the lineage. Use that tag as the review base. Create `docs/releases/next.md`. Leave the version and release date undecided.
- **Refresh** when the draft exists. Read the full commit hash after the pipe in its first line. Check `git merge-base --is-ancestor <hash> HEAD`. If it succeeds, review `<hash>..HEAD` and revisit earlier stories affected by those changes. If signing or rebasing invalidated the hash, inspect the history of the draft and fall back to the full range from the previous stable tag. Keep the existing editorial work.
- **Finalize** only for an explicitly requested release with a confirmed version, date and branch. Refresh first and audit the complete range from the previous stable tag, including prerelease work. Do not tag or publish.

## Review and write

1. Record `git rev-parse HEAD` as the end of the range. Review `git log --reverse <base>..<end>`, `git diff --stat <base>..<end>`, available PRs with gh and every file in releases/pending. Keep a working list of changes and the story or detailed category each belongs to. Include the legacy Unreleased material. Check the last few commits for changes made during review.
2. Trace the final behavior through source, migrations, tests, docs and the running app. Group related PRs into workflows, exclude reverted work and separate developer changes. Audit permissions, defaults, API contracts, packaging, security and upgrades independently. Describe who is affected, what to do and how to verify it. Coordinate sensitive disclosures with maintainers before writing public content.
3. Start the draft with `# Cove next | <40-character reviewed commit>`, a blank line and a one-line plain summary. Use the actual end hash only after reviewing the range. Update that header at each editorial pass. Write concrete tasks and revise existing stories as features evolve. The first three level-two headings outside Security, Breaking changes and Upgrade become About highlights. End with optional `## Detailed changelog` and level-three categories. Keep minor releases proportionate.
4. Reuse reviewed screenshots or capture sanitized demo data with Playwright. Check for private identifiers, library names and environment addresses. Store PNG or WebP under docs/feature-guides/assets. Write `![Meaningful description](../feature-guides/assets/file.webp)`. Explain equivalent steps in prose for external readers. Use standalone actions such as `[Find videos over 2 GiB](#try-large)`. Register examples in ui/src/data/documentActions.ts with permission checks and tests. Never save preferences or use entity IDs.

## Verify the draft

Run `node scripts/releases.mjs check`. Keep pending notes in place and leave CHANGELOG.md unchanged. Local and nightly builds show the draft in About and at `/releases?version=next`. Preview the docs at `/docs/releases/next/` on a preview build. Restart Astro after editing. Check the mobile and desktop presentation, keyboard zoom, restricted accounts, empty results, each example and Back.

## Promote only at finalization

1. Resolve every required note against the article. Flag omissions before removing consumed notes in the release commit. Keep unrelated work on its development branch.
2. Run `node scripts/releases.mjs finalize vVERSION YYYY-MM-DD` to replace next.md with the dated article and regenerate the root index. Run `node scripts/releases.mjs preflight vVERSION` and read the output used by GitHub and the update manifest. If the article changes again, regenerate with `node scripts/releases.mjs write` and repeat preflight.
3. Verify About, `/releases?version=VERSION` and the generated website. Confirm the draft is gone, and the index, screenshots and versioned article are tracked before the tag. Hand off unresolved risks and the proposed commit for human review.

## Checks for every operation

Run `node --test scripts/releases.test.mjs scripts/generate-release-manifest.test.mjs`, then in ui run `npx vitest run src/test/releases.test.tsx` and `npm run build`. In docs-site run `npm run build`. Astro generates ignored pages at config load.
