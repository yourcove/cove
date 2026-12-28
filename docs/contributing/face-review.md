# Face review in Cove

This reference describes how Cove shows candidates, saves performer links and restores faces after a merge. It also specifies the interfaces for face providers.

| Question | Section |
| --- | --- |
| Why does a suggestion appear in only one list? | [Views and search limits](#choose-the-correct-view) |
| How can I inspect the source before I link a face? | [Review procedure](#review-a-group-of-faces) |
| Why did Cove skip a face? | [Save checks](#checks-during-a-save) |
| Why are two faces still separate after a link? | [Automatic checks](#automatic-checks-after-a-link) |
| Can I add a vector index to make face searches faster? | [Exact face searches](#keep-face-searches-exact) |
| How can I correct an error? | [Corrections and undo](#correct-a-face-or-a-merge) |

## Design priorities

Use this order when two requirements conflict.

1. Keep different people separate. If the identity is uncertain, keep the faces separate.
2. Identify the same person in different conditions. Different camera angles, ages or lighting can give one person several faces.
3. Decrease the number of manual decisions. Give the reviewer the best evidence first.

A performer can have 10 correct faces. Hundreds of almost identical faces can indicate a problem. Neither number is a limit or a reason to merge.

## Data and operations

| Term | Meaning in Cove |
| --- | --- |
| Face | A record that groups observations of a person. A face can have one performer link. |
| Host | A video or an image. The media type and the record ID together identify a host. |
| Appearance | A record that connects a face to a host. A host can have several appearances of the same face. |
| Embedding | A vector that represents an observation. Cove uses compatible vectors to find similar faces. |
| Suggestion | A possible performer for a face. A suggestion can refer to a local performer or an external reference. |
| Link | A saved assignment of one face to one performer. A link keeps the face as a separate record. |
| Merge | An operation that combines face records. The target remains visible. Cove hides the source. |
| Local rejection | A decision by one reviewer about one face and one performer. Other reviewers have their own decisions. |

## Choose the correct view

| Task | View | Search scope |
| --- | --- | --- |
| Find unlinked faces throughout the library | **Faces** | The current list filters and saved suggestions |
| Find people with a similar appearance | **Similar Performers** on a face or **Similar** on a performer | One match per other performer |
| Check possible links to a performer | **Review Faces** on a linked face | The performer and all eligible candidates for that performer |
| Start a review without a linked face | **Faces** on a performer, then **Review faces** | The same performer review list |

A saved suggestion can exist before the first link. Checking for possible conflicts requires a linked face with an embedding.

### Similar Performers

Both views request `otherPerformer=true`. Cove considers only visible, linked faces and excludes ignored faces, merged faces and the source performer. If the source face is unlinked, any eligible performer can match. Without a source embedding, the result is empty.

The face page requests up to 250 performers and shows 18 per page by default. The performer's **Similar** tab searches from up to six linked faces, requests up to 12 matches for each and shows the eight closest distinct performers.

Cove compares each face using the average of its normalized samples from the same model and provider. If a majority is within cosine distance 0.45 of the average, Cove uses only those samples. It keeps the closest face per performer before applying the limit. The sample counts show how much evidence went into each comparison. A lower distance indicates a closer visual match.

### Review Faces

Review Faces opens in **Suggested**, which lists unlinked faces whose top suggestion is this performer. The default page size is 18. Cove excludes ignored and merged faces. If you reject a match, you can revisit it through **View rejected**. That decision applies only to your account.

For a local suggestion, the saved first choice is active until this reviewer records a decision for that suggestion. A reference can resolve to a local performer. Cove uses the local performer ID to find suggestions for the target.

| View | API category | Entry condition | Selection in the interface |
| --- | --- | --- | --- |
| Suggested | `suggested` | The active suggestion identifies the target. | Individual or group |
| Strong matches | `supported` | The provider reports strong support and no shared media. | Individual or group |
| Shared media | `shared` | The provider reports strong support and shared media. Two people can appear together. | Individual |
| Limited evidence | `limited` | The provider reports weaker support. This group can include shared media. | Individual |
| Possible Conflicts | `conflicts` | The visual neighbor has an active suggestion for another performer or an unresolved external reference. | Individual |
| View rejected | `rejected` | This reviewer rejected the target for this face. | Individual override |

The three evidence groups are subsets of **Suggested**. A suggestion can fail all three checks and remain in **Suggested**. The selection limits for a group apply in that view. The reviewer can still select a group of faces in the parent list.

Open **Potential Issues** to see counts for **Suspicious Assignments**, **Held Apart** and **Possible Conflicts**. Expand a section to review its findings. Cove hides empty sections. If a check fails, the section shows **Unavailable** and offers a retry. **View rejected** remains available separately.

For **Possible Conflicts**, Cove searches up to 250 neighbors for each of the six active linked faces with the most appearances. It keeps the closest observation per candidate and requires cosine distance at most 0.45 (similarity at least 0.55) before counting and paging. The competing suggestion may still be correct. Inspect the evidence before linking.

The API still accepts `visual` for neighbors without an active suggestion. Review Faces no longer offers that category.

### Suspicious assignments

**Faces** shows the button **Suspicious faces** with the number of linked faces that have appearances which may not show their performer. The button appears when there is something for you to review. It applies the filter **Has Suspicious Appearances** to the list, with the most suspicious faces first. You can combine the filter with others and save it. While the filter is on, a face opens on **Appears In → Suspicious**. These checks require the same access and provider availability as the evidence groups. Without them, Cove does not offer the filter or the sort, and refuses a saved one.

The button and the filter use the saved results of the last comparison, so that **Faces** does not wait for a new one. If faces changed, the comparison runs in the background, and the button follows within a minute. The **Suspicious** view of a face always waits for current results.

Open **Review Faces → Potential Issues → Suspicious Assignments** on a face or performer to see the doubtful faces of that performer. This list has one entry for each face. Mixed faces come first, then the faces with the most suspicious appearances. An entry shows a reference picture of the performer, up to three of the weakest appearances and a count, such as "99 suspicious of 1,098 compared". The count covers only appearances with a usable face vector.

| Entry | Meaning |
| --- | --- |
| **Possible mixed identity** | Some appearances match the performer closely. Others look very different. |
| **Possibly incorrect link** | All appearances match the performer weakly, and they resemble one another. |
| **Possible other performers** | Several appearances look more like another performer. |
| A comparison of single pictures | One appearance is suspicious. You can decide about it in the list. |

| Action in the list | Result |
| --- | --- |
| **Review N appearances** | Opens the suspicious appearances of the face. |
| **Keep assignment** | Hides all current suspicious appearances of the face for you. A new suspicious appearance brings the face back. |
| **Change performer for whole face** | Changes the link of the face, including appearances that the entry does not show. Separate different people first. Cove checks for changed appearances and vectors before it applies the new link. |

#### Correct a mixed face

For example, a face linked to Jane Doe also contains 50 appearances of Maria Lopez and 25 of John Smith.

1. On **Faces**, select **Suspicious faces**, then open the face. Cove opens **Appears In → Suspicious**, with the weakest matches first.
2. Select one appearance of Maria. To check the source, open its title. Cove opens the video at that time, or the image, in a new tab.
3. Select **Select similar**. Cove selects the other appearances on this face that look like the selected one, and marks them **Added as similar**.
4. Clear each appearance that shows someone else. If you search again, Cove keeps these cleared.
5. Select **This is...** and choose Maria. If you do not know the person, select **Not this person**.
6. Check the number of appearances in the confirmation, then select **Move**.
7. Repeat the steps for John.
8. Check the result list. It has a link to each face that received appearances. Failed items stay selected, so that you can try again.

If a selected appearance does show Jane, select **Correct**. Cove no longer shows it to you as suspicious. Other reviewers have their own decisions. If all suspicious appearances show Jane, select **Mark all as correct**. The face leaves the filtered list until Cove finds a new suspicious appearance.

If no appearance looks like Jane and they all show one other person, do not move them. Link the face to that performer on **Overview**.

**Also show less suspicious** adds appearances that match the performer weakly, but not weakly enough to count. **All** shows every appearance of the face. The address of the page keeps these choices.

An empty **Suspicious** view does not show that every appearance is correct. The view tells you when the performer has no trusted reference and when appearances could not be compared. Check those appearances under **All**.

#### What a move changes

From **Suspicious**, Cove always names the selected tracks with `groupKeys`, so the provider moves only those. It also sends the `appearanceIds`. A group key is only a number within a file, and a later analysis can give it to another person. If the keys no longer name exactly these appearances, Cove moves nothing on that file and asks you to select them again. If two appearances of the face on one file have the same key, Cove cannot name one of them, and the move is not available for it.

If you choose a performer, Cove tells the provider who it is in `FaceOccurrenceTarget`. The appearances join the face of that performer that matches them best. If none matches, they go to one new face, and later files of the same move use that face too. They never join a face of someone else or an unlinked face, even if it is more similar. The provider then compares only the samples of the two performers. A provider that does not read the target chooses among all faces, and Cove leaves an existing face as it is.

If you select **Not this person**, the provider searches all faces, because nobody has said who it is. This is much slower in a large library.

If the move removes the last appearances of the face, Cove also marks the face as **Not present** on the last file. The confirmation tells you when the selection contains every appearance of the face.

The interface sends a long move in groups of 10 files. A later group names the face that an earlier group created in `combineWithFaceId`, so one person does not get several new faces. If a whole group fails, the interface does not start the next one.

#### How Cove finds suspicious appearances

The [review runner](../../src/Cove.Data/Services/FaceAssignmentReviewRunner.cs) does not poll. Link changes, AI runs over a file and face edits mark the findings out of date, and the next read of a face or a performer list brings them up to date first, recomputing only the performers whose linked tracks changed. The **Faces** list and its button only start that work and show the saved findings meanwhile. The review matches linked appearances to embeddings by source, run, asset and track. Sparse or missing evidence can leave an incorrect link unflagged. The worker never changes links.

The worker stores one row for each weak appearance and one summary for each compared face. If a move replaces a sample before the worker saves, the worker reads the changed performers again, up to three times. An appearance is suspicious in these cases:

- It looks more like another performer. The comparison requires a consistent majority for the linked performer and support from at least three other media items for the alternative. It skips close ties.
- Its face is a possible mixed identity, and its similarity to the performer is at most 0.10.
- Its face is a possibly incorrect link.

To judge a face as a whole, the worker takes the linked face with the most distinct files as the reference. A majority of those files must supply a consistent sample, with at least three files contributing. The comparison excludes the sample's own file from the reference.

| Limit | Value | Use |
| --- | --- | --- |
| Suspicious | 0.10 | Highest similarity of a suspicious appearance on a mixed face |
| Stored | 0.25 | Highest similarity of a less suspicious appearance, and of the best match on a weak link |
| Strong match | 0.55 | A mixed face needs one appearance with at least this similarity, on another file |
| Same person | 0.40 | A weak link needs two files with at least this similarity to each other |
| Corroborated | 0.65 | A weak appearance is left out if a trusted sample on another file is this similar to it |
| Similar | 0.50 | **Select similar** adds appearances with at least this similarity to a selected one |
| Similar margin | 0.05 | A similar appearance must match the selection better than the performer by at least this value |

These are review thresholds, not probabilities. [FaceAssignmentLimits](../../src/Cove.Data/Services/FaceAssignmentFinding.cs) defines them.

**Select similar** compares every appearance of the face with each selected appearance and uses the closest match. A selection can therefore show several people. It adds at most the 500 closest appearances and tells you when there are more. The [assignment endpoints](../../src/Cove.Api/Controllers/FacesController.Assignments.cs) check the current links and source evidence again on every read and decision.

## Review a group of faces

1. Open **Review Faces** for the target performer.
2. If available, open **Strong matches** under **Suggested**.
3. Check each face before you select it.
4. To inspect the source, open the image or video count on the face card.
5. Select a thumbnail or a video row. Cove opens the source in a new tab. A video link includes the first appearance time when available.
6. If the suggestion is uncertain, select **Check evidence**. Compare the saved suggestion with the current results.
7. Select only the faces that you can identify. **Select all** applies to the page or to the items already loaded during continuous scrolling.
8. Select the link action for the target performer.
9. Check the counts for linked, rejected, skipped and failed faces.
10. Review skipped faces again.
11. Retry failed faces after you correct the cause.

To reject a match, select the face and choose **Mark 1 as not** followed by the performer’s name. To reverse that decision, open **View rejected**, select the face individually and link it to the performer. A range selection cannot reverse a rejection.

## Saved suggestions and current evidence

The [background service](../../src/Cove.Data/Services/FaceTopSuggestionMaterializerService.cs) starts after 10 seconds. It checks up to 200 unlinked, unmerged faces without a completed calculation per batch. When nothing is left it sleeps until a saved face needs a calculation, stored suggestions are cleared, or a face provider is published; it does not poll. It waits 30 seconds after a processing error.

The [suggestion service](../../src/Cove.Data/Services/FaceTopSuggestionService.cs) requests up to three suggestions per face from each active [suggestion provider](../../src/Cove.Core/Interfaces/IFaceSuggester.cs). It includes reference matches. It groups results by performer ID and stores the first choice by confidence. The performer name breaks a tie between performers.

A link clears the saved suggestion for that face. Cove does not recalculate every neighbor after each link. A provider can request a new calculation for specific faces or all unlinked faces. A saved suggestion can therefore differ from the current result.

**Check evidence** requests current suggestions for one face. The default limit is five. The check does not change the link. A confidence score indicates rank. It does not give the probability that two people are the same person.

### Provider and access requirements

Cove requires `faces.read` for face requests. Performer review also requires `faces.write` and `performers.read`. The user must have access to the target performer. A path filter requires file access.

For evidence groups, Cove also requires a user ID and the permissions `embeddings.read`, `videos.read` and `images.read`. A share link cannot request these groups. Read restrictions on videos, images or performers disable the comparison. A restriction can hide a competing performer or a shared host.

The capabilities response sets `canGroupSuggestions` when the access checks pass and a provider is available. Cove uses the first available [evidence provider](../../src/Cove.Core/Interfaces/IFaceReviewEvidenceProvider.cs). Without a provider or sufficient access, the group check returns no matches. Ordinary suggestions remain available if a suggestion provider supplies them.

| Field in `FaceReviewSupport` | Meaning |
| --- | --- |
| `Similarity` | The lowest of the best target scores for the candidate observations |
| `CompetingSimilarity` | The highest score for a competing performer |
| `SupportingAssets` | The smallest number of distinct supporting assets for any candidate observation |
| `SharesMedia` | An indication that the candidate shares media with another relevant face |

The provider defines the model, comparison method and thresholds. The group check is read-only. Cove requests weaker matches with `limitedOnly=true`. For strong matches, Cove uses `SharesMedia` to select the correct group.

## Keep face searches exact

Do not add an approximate index (HNSW or IVFFlat) for the face vectors in `embeddings`. A slow face search is not a sufficient reason.

An approximate index can miss the nearest face and gives no warning when it does. Cove uses the results to decide which face receives a moved appearance and which performers to show as similar. A missed neighbor can put an appearance on the wrong face, or hide the correct one. This conflicts with the first [design priority](#design-priorities).

A trial in December 2026 used an HNSW index on about 354,000 face vectors with 512 dimensions. It compared 40 random searches for 20 neighbors with the exact results.

| Search | Same nearest face | Same 20 neighbors, average | Time |
| --- | --- | --- | --- |
| Exact, with parallel workers | 40 of 40 | 100% | About 500 ms |
| HNSW, `hnsw.ef_search` = 100 | 36 of 40 | 80.5% | 20 ms |
| HNSW, `hnsw.ef_search` = 400 | 40 of 40 | 90.3% | 28 ms |
| HNSW, `hnsw.ef_search` = 1000 | 40 of 40 | 92.8% | 30 ms |

A higher `hnsw.ef_search` decreases the number of errors but does not remove them. The 40 correct results are a small sample, not a guarantee.

PostgreSQL uses a matching index automatically, so an index that you add by hand also makes these searches approximate. [EmbeddingAnnIndexReconciler](../../src/Cove.Data/Services/EmbeddingAnnIndexReconciler.cs) builds indexes only for the visual and audio families. A different order is acceptable there, because the results are only suggestions of similar media.

To make a face search faster, keep the result the same. For example, run fewer searches, read fewer rows with an exact filter, or let PostgreSQL use parallel workers.

This rule applies to the face vectors that Cove stores. A provider selects its own search method. AI Faces uses an HNSW index on its own table of face snapshots for identity matching and local suggestions.

## Checks during a save

The [review panel](../../ui/src/components/FaceReviewPanel.tsx) sends the category and face IDs to [the batch link action](../../src/Cove.Api/Controllers/FacesController.cs). A preview does not reserve a face.

1. Cove verifies the performer and the request. It checks write access to the faces in all three input lists. The same face cannot be in both the link list and the rejection list.
2. Cove saves rejections for the current user first. It reads the current links and rejection marks.
3. Cove skips missing, merged, ignored and already linked faces. It skips a rejected face unless the request explicitly reverses the rejection.
4. Cove applies the category checks in the table below.
5. Cove records each link and updates the performer assignments on affected media.
6. Cove saves suggestion cleanup with the batch. When a provider supports durable checks, the same save records a pending check until the provider confirms it. The suggestion worker retries interrupted deliveries after a minute. It also recovers older user links whose stale suggestion still points to the same performer. Cove continues to publish the link event.

| Request category | Additional check |
| --- | --- |
| `supported`, `shared`, `limited` | Check the saved target and group again. Then apply the checks for `suggested`. These categories prohibit rejection overrides. |
| `suggested` | Request up to five current suggestions. The first choice must resolve to the target. |
| `visual` | Permit no current suggestion or a first choice that resolves to the target. |
| `conflicts`, `rejected` | The explicit choice can override the ranking. The link and rejection checks still apply. |

For the first three rows, Cove skips a face if the first choice has competing results in the same reference conflict group. Resolve that conflict on the face overview. A changed group or first choice can also cause a skip.

### Local and external decisions

An ordinary batch link does not create an explicit acceptance decision. A successful rejection override changes the applicable rejection to an acceptance. A separate suggestion decision can also record acceptance. Providers can distinguish these decisions from a link.

Cove sends decisions about external references to a [decision handler](../../src/Cove.Core/Interfaces/IFaceSuggester.cs). The provider can apply a rejection to all reviewers. An external acceptance can create a performer link without a local acceptance decision.

**Caution.** A provider can combine performer records when you resolve competing references. **Undo merge** on a face cannot reverse a performer merge.

### Media updates and partial results

The [propagation service](../../src/Cove.Data/Services/FacePerformerPropagationService.cs) uses distinct appearance hosts. If the face has no appearances, it uses detection hosts. It skips deleted media. It records which performer assignments it added. Removal of a link preserves independent assignments and assignments that another linked face still needs.

Cove uses a limit of 2,500 host changes per save. If the next face exceeds the available capacity, Cove saves the current changes first. It then reads the other faces and rejection marks again. One face can exceed the limit. Cove does not divide one face between saves.

Earlier saves can succeed before a later failure. A concurrent rejection can also arrive after the check for the current group. Check the current links before you repeat a request.

## After a link

Cove publishes `performer.faces-linked` for each affected performer after a save. The event contains only the IDs from that save that still have a link and remain active. Linking never merges faces; a provider offers merging as a task the user runs.

After the request, Cove re-scores only the unlinked faces whose stored suggestion the change can affect. A [link impact provider](../../src/Cove.Core/Interfaces/IFaceLinkImpactProvider.cs) names them; Cove adds faces that were just unlinked.

## Correct a face or a merge

| Condition | Action |
| --- | --- |
| The performer link is incorrect. | Correct the link on the face. Check the affected media. |
| Only some appearances belong to a different person. | Open **Appears In → Suspicious**. Use the [procedure for a mixed face](#correct-a-mixed-face). For other appearances, use **All**. |
| The face does not occur in a source. | Use **Not present** for that source. This action corrects the occurrence on the source. |
| A merge combined different people. | Use the procedure below. |

**Caution.** A provider can select an existing destination face. When you move everything on a host from **All**, it can also move appearances on additional hosts. Check the affected hosts and performer links after the move.

The [occurrence editor](../../src/Cove.Core/Interfaces/IFaceOccurrenceEditor.cs) supplies the track operations. Without an editor, the occurrence endpoints can return HTTP 501. A move can link and combine newly created faces in one request. Cove preserves the identity of an existing destination face.

In a move request, omit `groupKeys` to move all occurrences on a host. Cove rejects an empty list. With specific keys, Cove first requests a split. Add `appearanceIds` to refuse the move on a host where the keys no longer name exactly those appearances. If the split removes all source appearances, Cove uses **Not present** instead. It also uses **Not present** when the request omits the keys. Set `combineWithFaceId` to combine the new faces into a face that an earlier request of the same move created. Cove ignores it if that face no longer has the same performer.

### Undo a merge

1. Open the surviving face.
2. Open the **History** tab.
3. If another merge absorbed the target, undo that later merge first.
4. Select **Undo merge** for the required source.
5. Confirm the action.
6. Check both faces, their performer links and their appearances.
7. If Cove reports an error, refresh both faces before you retry.

A manual merge copies the source appearances to the target. An unlinked target can take the source link. Cove records the copies and the transferred link. Before restoration, Cove asks providers to keep the two face keys separate.

For a provider merge, the [merge provider](../../src/Cove.Core/Interfaces/IFaceMergeUndoer.cs) must restore its own evidence. Undo can be unavailable if the record or the original evidence is missing. Separation can succeed before a later operation fails. Cove checks the saved state and refreshes the cover and suggestions after separation. A label or reference can remain on the target.

## Recovery after an interruption

| Symptom | Check | Action |
| --- | --- | --- |
| A suggestion has no result yet. | A calculation can still be in the queue. | Wait for the background service. Use **Check evidence** for a current comparison. |
| A save stopped before the result appeared. | An earlier part of the batch can have a permanent result. | Refresh the list. Check the performer links before you retry. |
| A merge has no undo action. | The source can lack a record or recoverable evidence. | Check the merge order and the available provider. Do not assume that another analysis can restore the source. |

## API and verification

All paths below start with `/api/faces`. Use the source face ID for undo and the surviving face ID for the merge list.

| Method and path | Function |
| --- | --- |
| `GET /capabilities` | Check the available suggestion, comparison and occurrence operations. |
| `GET /{id}/similar` | Search from one face. |
| `GET /?suspicious=true` | List the faces with suspicious appearances, from the last saved comparison. `sort=suspicious_count` orders by their number. |
| `GET /review/assignments` | List the same faces with a preview of the appearances, in the library or for one performer. `perPage=0` returns only the number, from the last saved comparison. |
| `GET /{id}/suspicious-appearances` | List the suspicious appearances of a face. Use `includeLess=true` to include the less suspicious ones. |
| `POST /{id}/suspicious-appearances/keep` | Hide the `appearanceIds`, or `all`, for this reviewer. With `all`, send `expectedCount` to refuse the change if the number is different by then. |
| `POST /{id}/similar-appearances` | Find appearances of the face that look like the `appearanceIds`. |
| `GET /review/performer/{performerId}` | Get a review list by category. |
| `GET /{id}/suggestions` | Check current evidence. |
| `POST /{id}/suggestions/decision` | Record a decision about a suggestion. |
| `POST /batch/link` | Submit `faceIds`, `rejectFaceIds`, `overrideRejectFaceIds`, `performerId` and `reviewCategory`. |
| `GET /review/performer/{performerId}/consolidation` | Get the current provider status. |
| `GET /review/performer/{performerId}/held` | Check previously excluded links and get the current evidence for each pair. |
| `POST /{id}/review/performer/{performerId}/merge-held/{mainFaceId}` | Recheck and merge one confirmed pair. |
| `GET /{id}/appearance-groups` | List the videos, galleries and images the face is in, with their dates and performers. An image in several galleries is listed once, under the gallery with the most images of the face. |
| `GET /{id}/appearance-groups/gallery/{galleryId}` | Get every image of the face in one gallery entry. |
| `GET /{id}/host-tracks` | Get the tracks on one host. |
| `POST /{id}/split` | Separate selected tracks. |
| `POST /{id}/not-present` | Correct the assignment on a host. |
| `POST /{id}/move-appearances` | Move appearances and optionally link the new faces. |
| `POST /{id}/merge-into` | Merge the source into the specified target. |
| `GET /{id}/merged-faces` | List the merged sources and the available undo actions. |
| `POST /{id}/undo-merge` | Restore a merged source when a record permits restoration. |

For the category queries, see [FacesController.Review.cs](../../src/Cove.Api/Controllers/FacesController.Review.cs). For regression tests, see [FaceSuggestionControllerTests.cs](../../src/Cove.Tests/FaceSuggestionControllerTests.cs), [FaceAssignmentReviewTests.cs](../../src/Cove.Tests/FaceAssignmentReviewTests.cs) and [FaceDetailPage.test.tsx](../../ui/src/test/FaceDetailPage.test.tsx).
