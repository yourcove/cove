# Face review in Cove

This reference describes how Cove shows candidates, saves performer links and restores faces after a merge. It also specifies the interfaces for face providers.

| Question | Section |
| --- | --- |
| Why does a suggestion appear in only one list? | [Views and search limits](#choose-the-correct-view) |
| How can I inspect the source before I link a face? | [Review procedure](#review-a-group-of-faces) |
| Why did Cove skip a face? | [Save checks](#checks-during-a-save) |
| Why are two faces still separate after a link? | [Automatic checks](#automatic-checks-after-a-link) |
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

Open **Faces → Suspicious assignments** to see all pending findings. The button appears when there are findings for you. Open **Review Faces → Potential Issues → Suspicious Assignments** on a face or performer to limit the list to that performer. These checks require the same access and provider availability as the evidence groups.

**Possible mixed identity** highlights a face with both strong and weak matches to the linked performer. **Possibly incorrect link** highlights a face with consistently weak matches and similar appearances on different files. These findings do not need an alternative performer. Review the reference and the highest and lowest scoring samples. Higher similarity means a closer match. The counts cover only searchable samples. Open a time or image to inspect its source, or open the face to review all appearances.

Select one or more samples and choose **Separate selected** to move them off the face. If an alternative is shown, it applies only to the flagged sample. **Change performer for whole face** asks you to choose and confirm a performer for every appearance, including ones outside the card. Separate any different people first. Cove checks for changed appearances and vectors before applying the new link.

On a single-appearance finding, compare the flagged appearance in the middle with examples of the assigned performer and a possible alternative. **Inspect source** opens the original image or video in another tab. **Keep assignment** dismisses this finding for you. When the provider supports editing, you can separate the appearance or move it to the suggested performer. Review the confirmation before proceeding. The provider can also move related appearances or reuse an existing face.

The existing suggestion worker checks for changed evidence about once a minute. It matches linked appearances to embeddings by source, run, asset and track, then compares each observation with the remaining samples for that performer. It requires a consistent majority and support from at least three other media items for an alternative. It skips close ties. Sparse or missing evidence can leave an incorrect link unflagged. The worker never changes links.

For face-level checks the worker uses the linked face with the most distinct files. A majority of those files must supply a consistent sample, with at least three files contributing. The comparison excludes the sample’s own file from the reference. A mixed finding needs similarity of at least 0.55 and at most 0.10 on different files. A weak link needs a low of at most 0.10, a high of at most 0.25 and mutual similarity of at least 0.40 across two files. These are review thresholds. Cove stores at most six sample references per card.

The [assignment endpoints](../../src/Cove.Api/Controllers/FacesController.Assignments.cs) serve saved findings separately from unlinked candidates. They check the current links and source evidence again before a decision. A move requires an unambiguous track key on that face and host.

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

The [background service](../../src/Cove.Data/Services/FaceTopSuggestionMaterializerService.cs) starts after 10 seconds. It checks up to 200 unlinked, unmerged faces without a completed calculation per batch. It waits 5 seconds when idle and 30 seconds after a processing error.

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

## Automatic checks after a link

Cove publishes `performer.faces-linked` for each affected performer after a save. The event contains only the IDs from that save that still have a link and remain active. To check all links, the provider must read the current faces for the performer.

A provider can schedule a merge check. Each provider controls its delay, merge criteria and recovery procedure. If the event fails, the link stays in effect. A provider can also complete a check without a merge.

The review panel checks for a new job every 2 seconds for up to 10 seconds. After it observes `waiting` or `running`, it checks every 5 seconds during activity. It ignores an old result until it observes activity. The status endpoint returns `idle` if no [status provider](../../src/Cove.Core/Interfaces/IFaceConsolidationStatusProvider.cs) reports a status.

After a merge, Cove immediately requests new face and performer details. It delays the review list update during selection, evidence inspection or a save.

An idle face page opens the merge target automatically when the target becomes available. If the page is busy, Cove shows a link to the target. The page stays open after the edit ends.

### Review faces held apart

Open **Review Faces → Potential Issues → Held Apart** for a performer with a supported provider. An earlier check found that these linked faces looked different from the main face. The link can still be correct. Open either thumbnail to inspect the appearances. The provider can explain why a pair must remain separate or offer **Review merge** when independent evidence supports the match.

Confirmation checks the selected face and main face again. A changed link, a recorded separation or insufficient evidence can block the merge. Other held faces stay separate. This review runs on demand.

## Correct a face or a merge

| Condition | Action |
| --- | --- |
| The performer link is incorrect. | Correct the link on the face. Check the affected media. |
| Only some appearances belong to a different person. | Open **Appears In**. Move the incorrect appearances or split the applicable tracks. |
| The face does not occur in a source. | Use **Not present** for that source. This action corrects the occurrence on the source. |
| A merge combined different people. | Use the procedure below. |

**Caution.** A provider can move appearances on additional hosts or select an existing destination face. Check the affected hosts and performer links after the move.

The [occurrence editor](../../src/Cove.Core/Interfaces/IFaceOccurrenceEditor.cs) supplies the track operations. Without an editor, the occurrence endpoints can return HTTP 501. A move can link and combine newly created faces in one request. Cove preserves the identity of an existing destination face.

In a move request, omit `groupKeys` to move all occurrences on a host. Cove rejects an empty list. With specific keys, Cove first requests a split. If the split removes all source appearances, Cove uses **Not present** instead. It also uses **Not present** when the request omits the keys.

### Undo a merge

1. Open the surviving face.
2. Open **Merged Faces** on the overview.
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
| The merge check failed or no status appeared. | The provider can be absent, busy or unable to start the check. | Check **Jobs** and the provider log. Use the recovery procedure for that provider. |
| A merge has no undo action. | The source can lack a record or recoverable evidence. | Check the merge order and the available provider. Do not assume that another analysis can restore the source. |

## API and verification

All paths below start with `/api/faces`. Use the source face ID for undo and the surviving face ID for the merge list.

| Method and path | Function |
| --- | --- |
| `GET /capabilities` | Check the available suggestion, comparison and occurrence operations. |
| `GET /{id}/similar` | Search from one face. |
| `GET /review/assignments` | Read library or performer findings and sample evidence. |
| `POST /review/performer/{performerId}/assignments/{findingId}/keep` | Dismiss a finding for this reviewer. |
| `POST /{id}/assignments/{findingId}/move` | Separate selected tracks with repeated `appearanceIds` query parameters or move the flagged sample to its suggested performer. |
| `GET /review/performer/{performerId}` | Get a review list by category. |
| `GET /{id}/suggestions` | Check current evidence. |
| `POST /{id}/suggestions/decision` | Record a decision about a suggestion. |
| `POST /batch/link` | Submit `faceIds`, `rejectFaceIds`, `overrideRejectFaceIds`, `performerId` and `reviewCategory`. |
| `GET /review/performer/{performerId}/consolidation` | Get the current provider status. |
| `GET /review/performer/{performerId}/held` | Check previously excluded links and get the current evidence for each pair. |
| `POST /{id}/review/performer/{performerId}/merge-held/{mainFaceId}` | Recheck and merge one confirmed pair. |
| `GET /{id}/host-tracks` | Get the tracks on one host. |
| `POST /{id}/split` | Separate selected tracks. |
| `POST /{id}/not-present` | Correct the assignment on a host. |
| `POST /{id}/move-appearances` | Move appearances and optionally link the new faces. |
| `POST /{id}/merge-into` | Merge the source into the specified target. |
| `GET /{id}/merged-faces` | List the merged sources and the available undo actions. |
| `POST /{id}/undo-merge` | Restore a merged source when a record permits restoration. |

For the category queries, see [FacesController.Review.cs](../../src/Cove.Api/Controllers/FacesController.Review.cs). For regression tests, see [FaceSuggestionControllerTests.cs](../../src/Cove.Tests/FaceSuggestionControllerTests.cs) and [FaceDetailPage.test.tsx](../../ui/src/test/FaceDetailPage.test.tsx).
