# Cove CLI

Cove CLI is an experimental command-line client for Cove's REST API.

> [!WARNING]
> This is an alpha-quality tool. Expect incomplete features and breaking changes, and do not rely on it for critical workflows. It is not distributed through package managers or as a prebuilt release; build it from source.

## Build and install

Building requires [Bun](https://bun.sh/) 1.4 or newer. From the repository checkout:

```sh
cd cli
bun install --frozen-lockfile
mkdir -p ~/bin
bun build src/index.ts --compile --outfile="$HOME/bin/cove-cli"
chmod +x ~/bin/cove-cli
```

Ensure `~/bin` is on your `PATH`. For the current shell:

```sh
export PATH="$HOME/bin:$PATH"
```

Add that export to your shell configuration to make it persistent, then verify the installation:

```sh
cove-cli --version
cove-cli --help
```

## Use

The built-in help is the command reference:

```sh
cove-cli --help
cove-cli help <command>
cove-cli help <command> <subcommand>
```

For example, use `cove-cli help videos list` to see the available video filters, sorting, pagination, and output options.

Create and update a video worklist:

```sh
cove-cli videos filters add-ids "Selected videos" 42 67 91
cove-cli videos list --saved-filter "Selected videos"
cove-cli videos filters remove-ids "Selected videos" 42
```

Removing the last video ID deletes the saved filter.

Organize tags into tag groups by name or ID:

```sh
cove-cli tag-groups create Season --color "#6ee7b7"
cove-cli tags set-group Season Summer Winter
cove-cli tags clear-group Winter
cove-cli tag-groups update Season --name Seasons --description ""
cove-cli tag-groups delete Seasons --yes
```

An empty `--description` or `--color` clears it. Deleting a tag group keeps its tags and leaves them ungrouped.

Create, show, and delete groups. Commands that act on a group take its ID or its name:

```sh
cove-cli groups create "Road Trip" --description "Summer drive" --date 2026-07
cove-cli groups show "Road Trip"
cove-cli groups delete "Road Trip" --yes
```

A reference made only of digits is tried as an ID first and then as a name, except in `groups delete`, where it is always an ID. Names match exactly, including spaces; a name differing only in the case of A–Z letters is accepted when no exact match exists. Group names need not be unique, so a name shared by several groups is rejected with their IDs; use one of those IDs instead. Deleting a group keeps the videos and other records it held.

Add records to a static group by type and record ID, then reorder or remove them by their group item ID:

```sh
cove-cli groups items add "Road Trip" video 7 8 9
cove-cli groups items add 42 image 15 --first
cove-cli groups items list "Road Trip"
cove-cli groups items move 42 103 --to-position 2
cove-cli groups items remove 42 103
```

New items go at the end unless `--first` or `--to-position` is given. Every ID is checked before anything is added or removed, so an unknown ID leaves the group unchanged. Removing an item keeps the record itself in the library.

Register files that are already on the server as videos, then fill in their metadata and cover:

```sh
cove-cli videos import-file /media/videos/incoming/example.mp4 --json
cove-cli library update videos 42 --data '{"title":"Example","date":"2026-07-01"}'
cove-cli library image videos 42 --file cover.jpg
cove-cli library image performers 17 --file portrait.webp
```

`import-file` sends each path to Cove as given, so use the absolute path the server sees, which may differ from yours when Cove runs in a container. Importing a file Cove already knows returns its existing video. Several paths are imported in order and the first failure stops the run; in `--json` output the error's `details.imported` lists the paths and video IDs already imported. `library image` accepts JPEG, PNG, GIF, WebP, AVIF, and BMP files for videos, performers, studios, tags, galleries, audios, and texts.

To pick up a whole folder instead, scan just that folder and wait for the job:

```sh
job=$(cove-cli maintenance scan --path /media/videos/incoming --json | jq -r .jobId)
cove-cli jobs wait "$job"
```

Each `--path` must be an absolute server path inside a configured library path; Cove skips any other path without reporting an error, so a mistyped path yields a scan that finds nothing. A scan needs the `library.scan` permission; `import-file` needs only `videos.write`.

Find records by the ID a metadata server such as StashDB gives them:

```sh
cove-cli performers list --remote-id stashdb.org=3a1c7f0e-5b2d-4c8e-9f61-0d4b7a2e8c13 --json
cove-cli studios show --remote-id stashdb.org=3a1c7f0e-5b2d-4c8e-9f61-0d4b7a2e8c13 --json
cove-cli videos show --remote-id https://stashdb.org/graphql=3a1c7f0e-5b2d-4c8e-9f61-0d4b7a2e8c13
cove-cli tags list --remote-id 3a1c7f0e-5b2d-4c8e-9f61-0d4b7a2e8c13
```

`--remote-id` works on `videos`, `performers`, `studios`, and `tags`, in both `list` and `show`. The endpoint is the metadata server's GraphQL URL; a bare host such as `stashdb.org` stands for `https://stashdb.org/graphql`, and leaving out `endpoint=` matches the ID on any endpoint. `list` returns every match, including none. `show` fails with `PERFORMER_NOT_FOUND` (or `VIDEO_`, `STUDIO_`, `TAG_`) when nothing matches and `PERFORMER_AMBIGUOUS` with up to 10 candidate IDs when several records share the ID.

Find duplicate videos and choose which copies to keep. Start a search and wait for it:

```sh
cove-cli duplicates search --match-type phash --keeper-rule resolution --keeper-rule codec:av1,hevc --wait
```

The output gives the search ID. Use it to list the groups:

```sh
search=3f2b8c1e-7a54-4d0b-9c66-5e1f0a2d4b83
cove-cli duplicates groups "$search" --sort-by reclaimable
```

```text
Group 12 · no. 1 in the web UI · 2 videos · Auto: highest resolution · 580 MB reclaimable
  KEEP  video 101  1920×1080  24:10  8.1 Mbps  H.264  1.5 GB
        /media/videos/sorted/harbor-walk.mp4
        video 102  1280×720   24:10  3.2 Mbps  H.264  580 MB
        /media/videos/incoming/harbor-walk-720.mp4
```

Keep a different video in one group, mark another group as not duplicates, and check the result:

```sh
cove-cli duplicates keep "$search" 12 --video 102
cove-cli duplicates ignore "$search" 14
cove-cli duplicates groups "$search" --group 12 --group 14
```

Group 12 now shows `Chosen by you`, and group 14 shows `Not duplicates`. These commands record choices only. They remove no videos or files. The Duplicates page in Cove numbers the groups of a search from 1, so look for the number after `no.`, not for the group ID.

Keeper rules run in the order you give. Each rule keeps only the best copies, and the next rule decides between those that are left. `path:<path-text>` prefers copies with that text anywhere in the path, ignoring case; it does not match whole folder names only. To choose keepers again with other rules, use `duplicates auto-select`. It skips groups that you chose by hand unless you add `--overwrite-manual`.

Resolve the group. The first command only shows what would happen:

```sh
cove-cli duplicates resolve "$search" --group 12 --action merge --file-handling remove
```

```text
Group 12 · no. 1 in the web UI · 2 videos · Chosen by you
  REMOVE  video 101  1920×1080  24:10  8.1 Mbps  H.264  1.5 GB  file stays on disk
          /media/videos/sorted/harbor-walk.mp4
  KEEP    video 102  1280×720   24:10  3.2 Mbps  H.264  580 MB  receives the metadata
          /media/videos/incoming/harbor-walk-720.mp4
```

If the preview is correct, run the command that it prints. That command adds `--yes` and a plan code. Add `--wait` to see the result:

```sh
cove-cli duplicates resolve "$search" --group 12 --action merge --file-handling remove --yes --plan 4c1d9e07ab52 --wait
```

The plan code stops the command if the options, the groups, their keepers or the copies that go are different from the preview. `--delete-files` also deletes the removed files from disk and always needs the code. Without it, the files stay on disk, and the next scan adds them back unless you move or exclude them.

To keep every file, use `--file-handling attach`. The kept video then gets the files of the other copies. To discard the metadata of the copies, use `--action remove`. To resolve every group to review, use `--all` instead of `--group`. The generated files of removed videos stay on disk unless you add `--delete-generated`; the web UI deletes them by default.

A search with `--match-type files` compares the files on one video. For its groups, use `duplicates keep` with `--file` instead of `--video`.

`--json` and `--output jsonl` print a compact form of each group. `--full` prints the API objects, which contain image URLs that can carry access tokens. Do not share that output.

List the items you saved for later:

```sh
cove-cli save-for-later list
cove-cli save-for-later list --json
```

The API calls these records bookmarks, and `cove-cli bookmarks` is an alias for the same command.

For endpoints without a dedicated command, `api` sends authenticated requests under `/api`:

```sh
cove-cli api get videos/42
cove-cli api put videos/42 --data '{"organized":true}'
cove-cli api patch system/log-level --data '{"level":"Debug"}'
cove-cli api post studios/9/image --file logo.png
cove-cli api delete videos/42/image --yes
```

`--file` sends a multipart upload in the `file` form field; use `--field` to name another field.

Authenticate interactively with a Cove server:

```sh
cove-cli auth login --server https://cove.example --username user
```

For automation, provide an API token without saving a profile:

```sh
COVE_SERVER=https://cove.example COVE_TOKEN=... cove-cli auth status --json
```

Run `cove-cli help auth login` for all authentication options. Configuration is stored in the platform configuration directory. Set `COVE_CONFIG_DIR` to override its location.

Issue API tokens for the signed-in identity, optionally scoping one below your own permissions:

```sh
cove-cli tokens create agent --scope viewer
cove-cli tokens create ci --scope videos.read,images.read --expires 2026-12-31T00:00:00Z
cove-cli tokens list
cove-cli tokens revoke agent
```

A token acts as its owner. Its effective permissions are the intersection of the owner's current permissions and the token's scope, so a scope can only remove access relative to its owner, never add it; Cove refuses to issue a token whose scope exceeds its owner. `--scope viewer` is a read-only preset, and `--scope` otherwise takes permission keys, repeated or comma-separated. The plaintext token is shown once at creation and never again.

Cove expands implied permissions, so a scope key also grants what it implies: `--scope images.delete.file` reaches `images.delete` and `images.read` as well. List read keys only when a token should stay read-only. A scope that includes a permission the current identity does not hold is reported before the request is sent; in `--json` and `--jsonl` output a preset is never narrowed silently, so name the permissions explicitly when the identity holds only part of a preset.

Install extension packages from local ZIP files or package URLs:

```sh
cove-cli extensions install ./cove.example-0.8.1-dev.20261018143000.zip --trust-unverified
cove-cli extensions install core.zip faces.zip --trust-unverified --profile personal
```

An installed extension with the same ID is replaced. Packages are installed in the order given, so list dependencies first; the first failure stops the run and names the packages already installed. Cove downloads a URL itself, so it must be reachable from the server. `--trust-unverified` is required because these packages are not verified by an extension registry.

## Develop

Run the CLI directly from the checkout:

```sh
cd cli
bun install
bun run src/index.ts --help
```

Available checks:

```sh
bun run typecheck
bun test
bun run build
bun run test:compiled
```
