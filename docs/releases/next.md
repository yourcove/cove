# Cove next | 9cf9e6f0ac1251d0171ab023d49b75d47769037c

Switch to the director’s commentary mid-scene, correct a whole set of mistaken face matches, or leave Research running overnight and choose what to import in the morning.

**Before upgrading a shared server**, check the tag rules and proxy settings under **Security and access changes** below. Both can change who has access.

## Switch soundtracks without losing your place

Did you catch how they filmed that last shot? Wind back a few seconds, open **Audio track** and choose the commentary. Playback picks up at the same spot. Switch back to the original soundtrack when you’re ready.

![The player’s Audio track menu with the original French audio selected, an English dub and French commentary](../feature-guides/assets/audio-track-menu.png)

**Subtitles** now brings together the tracks inside the video and the subtitle files beside it. Pick a language once and Cove looks for it again when the next episode starts. On a small screen, both menus live in the player options.

[Open Videos and pick a file with several tracks](#try-videos)

### Where are my tracks?

Open **File Info** to see what Cove found. The audio menu appears when Cove knows about at least two tracks. The first time you choose a subtitle track in a large MKV, it can take a few minutes to extract the text. Picture subtitles such as PGS aren’t supported.

**After upgrading**, the next library scan reads track information from existing videos. Allow extra time for a large library, especially on a network drive. To defer that work, pause any scan automation before upgrading. Then open **Settings → Library → Scanning & Assets** before the first scan, clear **Update details of existing videos after an upgrade** and wait for the change to save automatically. Your videos still play. Turn the setting back on and scan again when you’re ready.

[Check scan settings](#try-scanning)

## Spot and fix mistaken face matches

Open a group photo and turn on **X-ray**. A box follows each detected face as you zoom in. You can see exactly which person a name belongs to, even in a crowd. You need permission to read segments for the boxes and to read faces for the names.

[Find photos with a face count above one](#try-group-photos)

Notice more boxes than the **Face Count** suggests? A person standing beside a mirror can appear twice. Cove draws both boxes but counts the same identified face once. If the list is empty, check whether your images have been processed for faces.

### One wrong match can lead you to the others

Suppose two people keep getting mistaken for each other. You’ve spotted one bad match, but the same face has hundreds of appearances. Where do you start?

1. In **Faces**, choose **Suspicious faces** and open a face. You’ll land on **Appears In → Suspicious**, with the weakest matches first. Switch to **All** for the usual date order.
2. Select one appearance of the wrong person and choose **Select similar**. Check the selection, then choose **This is…** and pick the right person. Only the selected appearances move.
3. For a match that was right all along, choose **Correct** to clear the flag. If the mix-up goes back to a merge, open **History** to find **Undo merge**.

[Browse faces](#try-faces)

Suspicious face review requires permission to edit faces and read performers, plus a face extension that supports suggestion groups. Moving appearances also requires an extension that can edit them. The latest AI Faces supports both and speeds up moves to a named person.

You can also approach this from **Performers**. A **Face Count** of zero means no face is linked yet. Search Faces by the performer’s name or alias to see whether there’s a suggestion waiting.

[Find performers without a linked face](#try-unlinked-performers)

## Research overnight, review in the morning

In Cove 1.9.0, Research could look up a batch of videos for you. The new **Research** view in **Videos** gives you a place to come back to. It opens the results Cove has already stored, without sending a single new search to your metadata servers.

[Open the Research view](#try-research)

### Try a preview

To start a run, you need permission to edit videos and run Research. Filter Videos down to a small batch, choose **Start Research…** and select a metadata server under **Sources**. Keep **Only videos with no stored result** to pick up where you left off. Check the counts before you start. Cove skips videos already linked to a selected server unless you include them.

![Research is ready to preview 21 videos and skip four already linked to the selected server](../feature-guides/assets/research-dialog.webp)

Choose **Don’t apply anything, only show what would be applied**, then **Preview**. Cove saves the matches for review and leaves your videos untouched. This is the new default unless you’ve saved a different choice.

### Keep your title, bring in the cast

Choose **Review waiting matches** to start with the strongest candidates. If a match has the right performers but you prefer your own title, tick the performers and leave the title unticked before applying it. You can also type a correction in Tagger. Choose **None of these** if every candidate is wrong.

[Find videos with matches waiting for review](#try-waiting-research)

Nothing waiting? Clear the waiting filter to see other outcomes, including videos where the search found no match.

**Before your first automatic run**, check **Fields to bring in**. Research and Tagger now share this checklist. A field previously ignored in either starts unticked in both. Changing a tick affects just this run unless you save it as the default. Cove remembers **Overwrite** choices for the next run.

## Find the gaps in a gallery

You’ve credited the performers in a gallery. Which photos inside it still need names?

In **Images → Filters**, set **Performer Count** to zero. Add **Related Galleries** and require a **Performer Count** greater than zero there. The count inside **At least one gallery matching all** checks the gallery’s credits. The count outside it checks the photo’s own credits.

![An image with zero performers must belong to at least one gallery with more than zero performers](../feature-guides/assets/gallery-performer-gaps.png)

[Find uncredited images in credited galleries](#try-gallery-gaps)

If nothing matches, remove the gallery condition to include loose images too.

For more complex questions, open **Filters** in Images or Galleries and choose **Combine Filters** at the bottom of the dialog. Group conditions with **All**, **Any**, **Just One** or **None**. When two performer conditions overlap, choose **Must be different** to stop one person satisfying both.

## Queue up music or reading

Select tracks in **Audios** and choose **Play**, or select documents in **Texts** and choose **Read**. The position indicator opens the queue. Press `[` or `]` to step through it. For uninterrupted listening, turn on **Auto** in the audio queue.

[Browse Audios](#try-audios)

[Browse Texts](#try-texts)

Want to come back another day? Choose **Save for Later** in bulk Edit. You can combine the **Save for Later** filter with other conditions to narrow down a long shortlist. It works on performers, studios and tags too.

## Try what’s new in your own library

Ever read about a useful filter and then had to figure out how to build it? Open **What’s new** on Cove’s **About** page. You can now jump straight from an illustrated release note to a working example.

Suppose you’re looking for a video with two women and one man, and at least one of the women is in your favorites.

[Find videos with this cast](#try-favorite-trio)

![Performer Count set to three with separate conditions for a favorite woman, a second woman and a man](../feature-guides/assets/related-performers-trio.png)

In **Videos**, select **All of 2** to open **Combine Filters**. **Performer Count** limits the cast to three. Under **Related Performers**, the first condition asks for a woman marked **Favorite**, the second for a woman and the third for a man. **Must be different** keeps the same woman from satisfying both of the first two conditions.

No matches? Remove **Favorite** from the first performer and choose **Apply** to include any two women. Your saved filters stay as they are. Press **Back** in your browser to return here.

Missed a few releases? Use the version menu at the top of the article to see how **1.9.0** weighs Research matches, give segments their own covers in **1.8.0**, or build a playback queue from your dashboard in **1.7.0**. Open **Detailed changelog** at the end of each article for the smaller fixes.

Cove includes the articles, screenshots and older changelogs with the app, so you can read them even when your server has no internet connection.

## Security and access changes

- **Tag rules.** A tag on a performer’s appearance now also belongs to the video, image, audio or text. The migration applies this to existing tags. Review allow and deny rules before upgrading, then check what a restricted account can see. Removing a tag from an item also removes it from the performers on that item.
- **Reverse proxies.** Check that the nearest trusted proxy sets or appends to `X-Forwarded-For`. Verify the client address in the audit log. With sign-in intentionally disabled behind multiple proxies, review **Trusted hosts** before upgrading or Cove may enable authentication. Only the owner can change these trust settings or turn authentication on or off.
- **Accounts.** Administrators need the target account’s permissions to reset its password, change its roles or delete it. The last owner with a password cannot be removed until another owner has a password. Resetting a password signs the user out everywhere. API tokens remain active. Review tokens issued by a limited token with `apitokens.write`. Existing child tokens may have broader access than their parent.
- **Server programs.** FFmpeg and FFprobe paths are now read-only in Settings. Existing paths continue to work. To change them, use `COVE__FfmpegPath` and `COVE__FfprobePath` or the server configuration file. A configuration restore keeps the paths on the destination server.

## Breaking changes for integrations

**Face review** now groups findings by face. Read one entry per face from `GET /api/faces/review/assignments`, then load `GET /api/faces/{id}/suspicious-appearances`. Replace the old per-finding keep and move calls with `POST /api/faces/{id}/suspicious-appearances/keep` and `POST /api/faces/{id}/move-appearances`. Pass `appearanceIds` with each video or image to detect stale selections.

**Tag updates** in performer context now require permission to edit the item. When replacing `tagIds` in an update or bulk **Set**, include any tags you want to keep on the performers in that item.

## Detailed changelog

### Playback and files

- Safari and browsers on iPhone and iPad can play compatible HEVC MP4 and MOV files directly on devices that decode HEVC. Check the codec tag in **File Info**. Cove tries direct playback for `hvc1` and still converts `hev1`.
- The player offers audio and subtitle selection. It displays one subtitle track at a time and no longer mistakes MP4 chapters for subtitles. Hovering the seek bar shows the time even without a preview.
- File Info includes codec tags, color, bit depth, frame rate and track information. The scan corrects inaccurate frame rates and accepts complete QuickTime and MP4 files with trailing XMP metadata.
- Audio and text queues follow list order, including dashboard filter rows. For random playback, sort by **Random** and open the first item. **Shuffle** picks a new order. This replaces **Play random** in Videos.
- Failed conversions and cuts show the first three reasons in the job and all of them in the log.

### Faces and performers

- **Appears In → All** groups gallery pictures together and sorts by date. Use list view to correct individual images in a gallery. **Suspicious faces** replaces the separate suspicious assignments page.
- Review Faces reuses comparisons between pages and checks again before linking. Moving many appearances to a named person takes less work.
- Reject a top suggestion from a face card. Rejecting a suggestion affects only your account. Suggestions exclude performers you cannot access.
- Filter a video’s segments by linked or suggested face matches. Sort performers and images by Face Count. X-ray has separate settings for images and video.

### Search, lists and metadata

- Double quotes match consecutive whole words in order, including within a single path or alias. This works in global search and content lists except Segments and search inside a group.
- Images and Galleries support combined filters, multiple paths and related performers. Images can also match a saved gallery filter.
- **Has Image** finds missing artwork on studios, tags and groups. For groups, only the group’s own front image counts.
- Date custom fields preserve a year or month without inventing a day. Existing full dates stay unchanged. Date filters cover the whole specified period, so review saved filters that use partial dates.
- Edit custom fields while reviewing a video match, enter your own values during a merge and inspect lower-confidence Tagger candidates. Research can limit a run to videos without a stored result.
- Touch and narrow layouts keep card selection available. Bulk edits to personal ratings, favorites and saved items work independently of editing shared metadata.

### Large libraries and maintenance

- Clean now preserves files’ library records when a folder directly inside a library path goes offline. File Health reports one offline folder. Use **Folder was removed** only if you deliberately removed it and want to delete its records. Deeper mount points still need their own library path.
- Large JPEG thumbnails and face crops use less processing time. Concurrent image work uses less memory, and Docker images release more memory after large thumbnail batches.
- Image searches, title sorting, totals and deep pages do less repeated work. Folder filters on Videos, Faces and Images handle large paths more efficiently. Stats can show counts while totals are still loading.
- **Settings → Server → Host & Network → Request timeout** lets administrators extend the standard 15-second wait for slow requests.
- Recent duplicate searches show the groups still to review.

### Accounts and integrations

- Password lockout leaves existing sessions, tokens and linked sign-in usable. Password changes are rate-limited. Behind a configured proxy, sign-in limits apply per client.
- Creating or inviting a user with roles requires permission to edit roles. The built-in Admin role gets its full default permissions on new installations.
- Creating a token through a limited token without specifying a scope now inherits that limit. The configuration API ignores FFmpeg and FFprobe path changes.
- The API exposes text subtitle tracks, grouped face appearances and suspicious face filters. Image and gallery repositories accept filter expressions. Extensions can supply SVG icons and add controls to detail-page list toolbars.
- `cove-cli duplicates` searches and reviews duplicate groups. `resolve` previews changes until you add `--yes`. The CLI also supports `api patch` and `save-for-later list`. The `bookmarks` alias still works.
