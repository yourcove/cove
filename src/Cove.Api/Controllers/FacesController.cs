using System.Diagnostics;
using System.Data;
using System.Text.Json;
using Cove.Api.Middleware;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Enums;
using Cove.Core.Events;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Data.Services;
using Cove.Plugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cove.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[RequiresPermission(Permissions.FacesRead)]
public partial class FacesController(
    CoveContext db,
    IEmbeddingService embeddingService,
    IBlobService blobService,
    FacePerformerPropagationService facePerformerPropagationService,
    IEnumerable<IFaceLifecycleParticipant> faceLifecycleParticipants,
    ILogger<FacesController> logger,
    IEnumerable<IFaceSuggester>? faceSuggesters = null,
    ICurrentPrincipalAccessor? principalAccessor = null,
    IFieldProvenanceService? fieldProvenanceService = null,
    IEnumerable<IFaceSuggestionDecisionHandler>? faceSuggestionDecisionHandlers = null,
    IExtensionServiceExchange? serviceExchange = null,
    IFaceTopSuggestionMaintenance? suggestionMaintenance = null,
    IReferencePerformerImporter? referencePerformerImporter = null,
    BulkDeletionJobService? bulkDeletionJobService = null,
    BulkEntityDeletionService? bulkEntityDeletionService = null,
    IThumbnailService? thumbnailService = null,
    IFaceRepository? faceRepository = null,
    FaceCoverService? faceCoverService = null,
    Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Mvc.JsonOptions>? jsonOptions = null,
    IEventBus? eventBus = null,
    FaceReviewPreviewCache? reviewPreviews = null) : ControllerBase
{
    private const int TopSuggestionCandidateCount = 3;
    private const int ReviewSuggestionCount = 5;
    // Reads the related performer filter when no MVC JSON options were injected, as in a controller a test builds by hand.
    private static readonly JsonSerializerOptions FallbackFilterJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
    // Hosts a batch link stages before saving and clearing the change tracker. Each staged host also holds an advisory
    // lock during the save, and PostgreSQL's lock table is shared server-wide and sized in the thousands by default.
    private const int BatchLinkSaveHostBudget = 2500;
    private bool CanReadFiles => principalAccessor?.Current?.Has(Permissions.FilesRead) == true;
    // Tests and older call sites construct the controller without a repository, so fall back to the
    // same implementation DI would hand us for this request's context.
    private readonly IFaceRepository _faceRepository = faceRepository ?? new FaceRepository(db);

    // Extensions live in isolated DI containers since the extensions-runtime redesign and surface
    // their face contributions through the cross-extension service exchange. The host-injected
    // enumerables only carry host registrations (e.g. the EmptyFaceSuggester stub), so merge in the
    // exchange-published implementations before using them. Without this the face list/detail show
    // no suggestions because the real AI.Faces suggester never runs.
    private IReadOnlyList<IFaceSuggester> ActiveSuggesters()
        => (faceSuggesters ?? Enumerable.Empty<IFaceSuggester>())
            .Concat(serviceExchange?.GetAll<IFaceSuggester>() ?? [])
            .Where(suggester => suggester is not EmptyFaceSuggester)
            .Distinct()
            .ToArray();

    private IReadOnlyList<IFaceSuggestionDecisionHandler> ActiveSuggestionDecisionHandlers()
        => (faceSuggestionDecisionHandlers ?? Enumerable.Empty<IFaceSuggestionDecisionHandler>())
            .Concat(serviceExchange?.GetAll<IFaceSuggestionDecisionHandler>() ?? [])
            .Distinct()
            .ToArray();

    private IReadOnlyList<IFaceLifecycleParticipant> ActiveLifecycleParticipants()
        => faceLifecycleParticipants
            .Concat(serviceExchange?.GetAll<IFaceLifecycleParticipant>() ?? [])
            .Distinct()
            .ToArray();

    // The provider that owns per-track face evidence, if one is installed. Occurrence editing is
    // meaningless without it, so the endpoints below report it as unimplemented rather than guessing.
    private IFaceOccurrenceEditor? ActiveOccurrenceEditor()
        => (serviceExchange?.GetAll<IFaceOccurrenceEditor>() ?? []).FirstOrDefault();

    // The occurrences have already moved by the time this runs, so a failure here must not report the edit as
    // failed; the cover is then merely left as it was. A client that has gone away does not stop it either.
    private async Task ReleaseCoverIfSourceLeftAsync(int faceId)
    {
        if (faceCoverService is null)
            return;

        try
        {
            await faceCoverService.ReleaseIfSourceLeftAsync(faceId, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to release the cover of face {FaceId} after its occurrences moved", faceId);
        }
    }

    private static string? NormalizeOccurrenceHostType(string? hostType)
        => hostType?.Trim().ToLowerInvariant() switch
        {
            "video" or "videos" => "video",
            "image" or "images" => "image",
            _ => null,
        };

    [HttpGet("capabilities")]
    public ActionResult<FaceCapabilitiesDto> GetCapabilities()
        => Ok(new FaceCapabilitiesDto(
            CanEditOccurrences: ActiveOccurrenceEditor() is not null,
            CanSuggest: ActiveSuggesters().Count > 0) { CanGroupSuggestions = ReviewEvidenceProvider() is not null, CanReviewHeldFaces = HeldFaceProvider() is not null });

    /// <summary>The face's separate tracked appearances on one host, for the occurrence-split UI.</summary>
    [HttpGet("{id:int}/host-tracks")]
    public async Task<ActionResult<IReadOnlyList<FaceHostTrackDto>>> GetHostTracks(
        int id,
        [FromQuery] string? hostType,
        [FromQuery] int hostId,
        CancellationToken cancellationToken)
    {
        var editor = ActiveOccurrenceEditor();
        if (editor is null)
            return StatusCode(StatusCodes.Status501NotImplemented, new { error = "No installed extension provides face occurrence editing." });

        var normalizedHostType = NormalizeOccurrenceHostType(hostType);
        if (normalizedHostType is null || hostId <= 0)
            return BadRequest(new { error = "A hostType of 'video' or 'image' and a positive hostId are required." });

        if (!await db.Faces.AnyAsync(face => face.Id == id, cancellationToken))
            return NotFound();

        return Ok(await editor.GetHostTracksAsync(id, normalizedHostType, hostId, cancellationToken));
    }

    /// <summary>
    /// Moves selected appearances of a face on one host onto another face. The finer-grained counterpart
    /// to <see cref="MarkNotPresent"/>, which can only reject a face from a whole host.
    /// </summary>
    [HttpPost("{id:int}/split")]
    [RequiresPermission(Permissions.FacesWrite)]
    public async Task<ActionResult<FaceOccurrenceSplitResultDto>> Split(
        int id,
        [FromBody] FaceSplitDto request,
        CancellationToken cancellationToken)
    {
        var editor = ActiveOccurrenceEditor();
        if (editor is null)
            return StatusCode(StatusCodes.Status501NotImplemented, new { error = "No installed extension provides face occurrence editing." });

        var normalizedHostType = NormalizeOccurrenceHostType(request?.HostType);
        if (normalizedHostType is null || request is null || request.HostId <= 0 || request.GroupKeys is not { Count: > 0 })
            return BadRequest(new { error = "A hostType of 'video' or 'image', a positive hostId, and at least one groupKey are required." });

        var result = await editor.SplitAsync(id, normalizedHostType, request.HostId, request.GroupKeys, cancellationToken);
        if (!result.FaceFound)
            return NotFound(new { error = "Face was not found." });
        if (!result.HostHadFace)
            return BadRequest(new { error = "That face is not present on the specified host." });
        if (!result.GroupKeysMatched)
            return BadRequest(new { error = "None of the supplied appearances belong to that face on that host." });
        if (result.WouldEmptyFace)
            return BadRequest(new { error = "Separating every appearance would leave the face empty here — mark it not present instead." });

        await ReleaseCoverIfSourceLeftAsync(id);
        return Ok(result);
    }

    /// <summary>Records that a face is not really present on a host and re-homes its occurrences there.</summary>
    [HttpPost("{id:int}/not-present")]
    [RequiresPermission(Permissions.FacesWrite)]
    public async Task<ActionResult<FaceNotPresentResultDto>> MarkNotPresent(
        int id,
        [FromBody] FaceOccurrenceHostDto request,
        CancellationToken cancellationToken)
    {
        var editor = ActiveOccurrenceEditor();
        if (editor is null)
            return StatusCode(StatusCodes.Status501NotImplemented, new { error = "No installed extension provides face occurrence editing." });

        var normalizedHostType = NormalizeOccurrenceHostType(request?.HostType);
        if (normalizedHostType is null || request is null || request.HostId <= 0)
            return BadRequest(new { error = "A hostType of 'video' or 'image' and a positive hostId are required." });

        var result = await editor.MarkNotPresentAsync(id, normalizedHostType, request.HostId, cancellationToken);
        if (!result.FaceFound)
            return NotFound(new { error = "Face was not found." });
        if (!result.HostHadFace)
            return BadRequest(new { error = "That face is not present on the specified host." });

        await ReleaseCoverIfSourceLeftAsync(id);
        return Ok(result);
    }

    /// <summary>
    /// Moves selected appearances off a face, one video or image at a time, and optionally says who they are: the
    /// faces the move created are linked to that performer and combined into one. The provider is told who it is, so
    /// that appearances join a face of that performer or a new one. A provider that ignores this can still pick
    /// another face; a face that already existed is neither relabelled nor folded in. Doing all
    /// of it in one request means the link is announced to face providers only once the new faces are combined,
    /// so a provider that reacts to the link never works on faces this request is still changing.
    /// </summary>
    [HttpPost("{id:int}/move-appearances")]
    [RequiresPermission(Permissions.FacesWrite)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite)]
    public async Task<ActionResult<FaceMoveAppearancesResultDto>> MoveAppearances(
        int id,
        [FromBody] FaceMoveAppearancesDto request,
        CancellationToken cancellationToken)
    {
        var editor = ActiveOccurrenceEditor();
        if (editor is null)
            return StatusCode(StatusCodes.Status501NotImplemented, new { error = "No installed extension provides face occurrence editing." });

        if (request?.Moves is not { Count: > 0 })
            return BadRequest(new { error = "At least one video or image to move appearances on is required." });

        var moves = new List<(string HostType, int HostId, IReadOnlyList<string> GroupKeys, IReadOnlyList<int>? AppearanceIds)>();
        foreach (var move in request.Moves)
        {
            var normalizedHostType = NormalizeOccurrenceHostType(move?.HostType);
            if (normalizedHostType is null || move is null || move.HostId <= 0)
                return BadRequest(new { error = "Each move needs a hostType of 'video' or 'image' and a positive hostId." });
            // Naming no appearances means all of them; an empty list is more likely a caller's mistake.
            if (move.GroupKeys is { Count: 0 })
                return BadRequest(new { error = "A move that names appearances needs at least one groupKey. Leave groupKeys out to move everything the face has there." });
            if (move.AppearanceIds is not null && move.GroupKeys is null)
                return BadRequest(new { error = "A move with appearanceIds also needs the groupKeys that name them." });
            moves.Add((normalizedHostType, move.HostId, move.GroupKeys ?? [], move.AppearanceIds));
        }

        if (!await db.Faces.AnyAsync(face => face.Id == id, cancellationToken))
            return NotFound(new { error = "Face was not found." });

        Performer? performer = null;
        if (request.PerformerId is int performerId)
        {
            performer = await db.Performers.FirstOrDefaultAsync(item => item.Id == performerId, cancellationToken);
            if (performer is null)
                return ValidationProblem($"Performer {performerId} was not found.");
        }

        // From the first move on, the request finishes what it started even if the client goes away: stopping
        // between the moves and the link would leave new faces behind that nobody was told about.
        var outcomes = new List<FaceMoveAppearancesOutcomeDto>();
        var anyMoved = false;

        // Naming a person sends the appearances to a face of that person, and every file that matches none of
        // them to the same new face.
        var newFaceId = performer is null ? null : await FindEarlierMoveFaceAsync(request.CombineWithFaceId, performer.Id);
        foreach (var (hostType, hostId, groupKeys, appearanceIds) in moves)
        {
            var target = performer is null ? null : new FaceOccurrenceTarget { PerformerId = performer.Id, NewFaceId = newFaceId };

            FaceMoveAppearancesOutcomeDto Outcome(int? targetFaceId = null, bool createdNewFace = false, bool alreadyMoved = false, string? error = null)
                => new(hostType, hostId, targetFaceId, createdNewFace, alreadyMoved, null, error);

            try
            {
                FaceOccurrenceSplitResultDto? split = null;
                if (groupKeys.Count > 0)
                {
                    if (appearanceIds is not null && !await StillNamedByAsync(id, hostType, hostId, groupKeys, appearanceIds))
                    {
                        outcomes.Add(Outcome(error: "The appearances here changed after you selected them. Clear them, then select them again."));
                        continue;
                    }
                    split = target is null
                        ? await editor.SplitAsync(id, hostType, hostId, groupKeys, CancellationToken.None)
                        : await editor.SplitAsync(id, hostType, hostId, groupKeys, target, CancellationToken.None);
                    if (!split.FaceFound)
                    {
                        outcomes.Add(Outcome(error: "Face was not found."));
                        continue;
                    }
                    if (!split.HostHadFace)
                    {
                        outcomes.Add(Outcome(alreadyMoved: true));
                        continue;
                    }
                    if (!split.GroupKeysMatched)
                    {
                        outcomes.Add(Outcome(error: "None of the supplied appearances belong to that face on that host."));
                        continue;
                    }
                }

                // No appearances named, or the ones named turned out to be everything the face has there.
                if (split is null || split.WouldEmptyFace)
                {
                    var notPresent = target is null
                        ? await editor.MarkNotPresentAsync(id, hostType, hostId, CancellationToken.None)
                        : await editor.MarkNotPresentAsync(id, hostType, hostId, target, CancellationToken.None);
                    if (!notPresent.FaceFound)
                        outcomes.Add(Outcome(error: "Face was not found."));
                    else if (!notPresent.HostHadFace)
                        outcomes.Add(Outcome(alreadyMoved: true));
                    else
                    {
                        anyMoved = true;
                        if (notPresent.CreatedNewFace)
                            newFaceId ??= notPresent.TargetFaceId;
                        outcomes.Add(Outcome(notPresent.TargetFaceId, notPresent.CreatedNewFace));
                    }
                    continue;
                }

                anyMoved = true;
                if (split.CreatedNewFace)
                    newFaceId ??= split.TargetFaceId;
                outcomes.Add(Outcome(split.TargetFaceId, split.CreatedNewFace));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not move appearances of face {FaceId} on {HostType} {HostId}", id, hostType, hostId);
                outcomes.Add(Outcome(error: ex.Message));
            }
        }

        if (anyMoved)
            await ReleaseCoverIfSourceLeftAsync(id);

        if (performer is null)
            return Ok(new FaceMoveAppearancesResultDto(outcomes));

        void Note(int faceId, Func<FaceMoveAppearancesOutcomeDto, FaceMoveAppearancesOutcomeDto> change)
        {
            for (var index = 0; index < outcomes.Count; index++)
            {
                if (outcomes[index].TargetFaceId == faceId)
                    outcomes[index] = change(outcomes[index]);
            }
        }

        var createdFaceIds = outcomes
            .Where(outcome => outcome is { CreatedNewFace: true, TargetFaceId: not null })
            .Select(outcome => outcome.TargetFaceId!.Value)
            .Distinct()
            .ToArray();
        var linkedFaceIds = new List<int>();

        // A later file that joined a face this move had just created landed on a new face as well.
        foreach (var createdFaceId in createdFaceIds)
            Note(createdFaceId, outcome => outcome with { CreatedNewFace = true });

        // Every new face is linked before any is combined: a merged face keeps its own detections and segments, and
        // those are named after the performer of the face they refer to.
        foreach (var createdFaceId in createdFaceIds)
        {
            try
            {
                var created = await db.Faces.FirstOrDefaultAsync(face => face.Id == createdFaceId && face.MergedIntoFaceId == null, CancellationToken.None)
                    ?? throw new InvalidOperationException("The new face no longer exists.");
                await SaveFaceLinkAsync(created, performer, setPerformerImage: false, CancellationToken.None);
                linkedFaceIds.Add(createdFaceId);
                Note(createdFaceId, outcome => outcome with { LinkedPerformerName = performer.Name });
                try
                {
                    await CleanUpAfterFaceLinkAsync(created);
                }
                catch (Exception ex)
                {
                    // The face is linked; only its old reject marks or stored suggestion may be stale.
                    logger.LogWarning(ex, "Could not clean up after linking face {FaceId} to performer {PerformerId}", createdFaceId, performer.Id);
                    db.ChangeTracker.Clear();
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not link face {FaceId}, created by moving appearances, to performer {PerformerId}", createdFaceId, performer.Id);
                db.ChangeTracker.Clear();
                Note(createdFaceId, outcome => outcome with { Error = $"Moved, but linking failed: {ex.Message}" });
            }
        }

        // Naming one person for all of them says the new faces are the same person, so they become one face. The
        // one kept is the face an earlier part of this move created, or else one that was linked, so the face users
        // see carries the link; one whose link failed still joins it.
        var earlierFaceId = await FindEarlierMoveFaceAsync(request.CombineWithFaceId, performer.Id);
        if (earlierFaceId is int joined)
            Note(joined, outcome => outcome with { LinkedPerformerName = performer.Name });

        // Appearances that joined a face the performer already had are where the user said they belong.
        var targetFaceIds = outcomes.Where(outcome => outcome.TargetFaceId is not null).Select(outcome => outcome.TargetFaceId!.Value).Distinct().ToArray();
        foreach (var joinedFaceId in await db.Faces.AsNoTracking().Where(face => targetFaceIds.Contains(face.Id) && face.PerformerId == performer.Id).Select(face => face.Id).ToListAsync(CancellationToken.None))
            Note(joinedFaceId, outcome => outcome with { LinkedPerformerName = performer.Name });
        if (createdFaceIds.Length > (earlierFaceId is null ? 1 : 0))
        {
            var keptFaceId = earlierFaceId ?? (linkedFaceIds.Count > 0 ? linkedFaceIds[0] : createdFaceIds[0]);
            foreach (var otherFaceId in createdFaceIds.Where(faceId => faceId != keptFaceId))
            {
                string? mergeError;
                try
                {
                    (mergeError, _) = await MergeFaceIntoAsync(otherFaceId, keptFaceId, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Could not combine face {FaceId} into face {TargetFaceId} after moving appearances", otherFaceId, keptFaceId);
                    db.ChangeTracker.Clear();
                    mergeError = ex.Message;
                }

                Note(otherFaceId, outcome => mergeError is null
                    ? outcome with { TargetFaceId = keptFaceId }
                    : outcome with { Error = $"Moved, but it could not be combined with the other new face: {mergeError}" });
            }
        }

        // Announced last, and for every new face: the announcement reads the links back, so it reports those that
        // ended up linked, whatever failed on the way, and leaves out any that were merged away.
        await PublishFacesLinkedAsync(createdFaceIds);
        await InvalidateSuggestionAsync(createdFaceIds, CancellationToken.None);
        return Ok(new FaceMoveAppearancesResultDto(outcomes));
    }

    // The occurrence editor takes the keys in any case. A face that has nothing left on the host is for the editor to report.
    private async Task<bool> StillNamedByAsync(int faceId, string hostType, int hostId, IReadOnlyList<string> groupKeys, IReadOnlyList<int> appearanceIds)
    {
        var type = hostType == "video" ? FaceAppearanceHostType.Video : FaceAppearanceHostType.Image;
        var present = await db.FaceAppearances.AsNoTracking().Where(a => a.FaceId == faceId && a.HostType == type && a.HostId == hostId)
            .Select(a => new { a.Id, a.GroupKey }).ToListAsync(CancellationToken.None);
        return present.Count == 0 || present.Where(a => groupKeys.Contains(a.GroupKey, StringComparer.OrdinalIgnoreCase))
            .Select(a => a.Id).ToHashSet().SetEquals(appearanceIds);
    }

    // A provider may have merged the face away since, and a user may have linked it to someone else.
    private async Task<int?> FindEarlierMoveFaceAsync(int? faceId, int performerId)
    {
        for (var step = 0; faceId is int id && step < 8; step++)
        {
            var face = await db.Faces.AsNoTracking().Where(item => item.Id == id)
                .Select(item => new { item.PerformerId, item.MergedIntoFaceId }).FirstOrDefaultAsync(CancellationToken.None);
            if (face is null)
                return null;
            if (face.MergedIntoFaceId is null)
                return face.PerformerId == performerId ? id : null;
            faceId = face.MergedIntoFaceId;
        }
        return null;
    }

    [HttpGet]
    public async Task<ActionResult<PaginatedResponse<FaceDto>>> List(
        [FromQuery] string? q = null,
        [FromQuery] int? performerId = null,
        [FromQuery] string? performerIds = null,
        [FromQuery] string? performersModifier = null,
        [FromQuery] string? performerExcludes = null,
        [FromQuery] bool? linked = null,
        [FromQuery] bool? ignored = null,
        [FromQuery] bool? merged = null,
        [FromQuery] int? mergedIntoFaceId = null,
        [FromQuery] string? label = null,
        [FromQuery] string? labelModifier = null,
        [FromQuery] string? primarySourceKey = null,
        [FromQuery] string? primarySourceKeyModifier = null,
        [FromQuery] string? path = null,
        [FromQuery] string? pathModifier = null,
        [FromQuery] bool? hasCover = null,
        [FromQuery] bool? hasSuggestion = null,
        [FromQuery] bool? suspicious = null,
        [FromQuery] int? detectionCount = null,
        [FromQuery] int? detectionCount2 = null,
        [FromQuery] string? detectionCountModifier = null,
        [FromQuery] int? appearanceCount = null,
        [FromQuery] int? appearanceCount2 = null,
        [FromQuery] string? appearanceCountModifier = null,
        [FromQuery] int? frameSampleCount = null,
        [FromQuery] int? frameSampleCount2 = null,
        [FromQuery] string? frameSampleCountModifier = null,
        [FromQuery] int? videoCount = null,
        [FromQuery] int? videoCount2 = null,
        [FromQuery] string? videoCountModifier = null,
        [FromQuery] int? imageCount = null,
        [FromQuery] int? imageCount2 = null,
        [FromQuery] string? imageCountModifier = null,
        [FromQuery] float? minSuggestionConfidence = null,
        [FromQuery] float? suggestionConfidence = null,
        [FromQuery] float? suggestionConfidence2 = null,
        [FromQuery] string? suggestionConfidenceModifier = null,
        [FromQuery] string? topSuggestionPerformerIds = null,
        [FromQuery] string? topSuggestionPerformersModifier = null,
        [FromQuery] string? topSuggestionPerformerExcludes = null,
        [FromQuery] string? performerFilter = null,
        [FromQuery] string? sort = null,
        [FromQuery] SortDirection direction = SortDirection.Asc,
        [FromQuery] int? seed = null,
        [FromQuery] string? customFieldCriteria = null,
        [FromQuery] int page = 1,
        [FromQuery] int perPage = 50,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        perPage = Math.Clamp(perPage, 1, ListPaging.MaxPerPage);
        var pathCriterion = BuildPathCriterion(path, pathModifier);
        if (pathCriterion is not null && !CanReadFiles)
            return Forbid();
        if (!TryParsePerformerFilter(performerFilter, out var performerFilterCriterion))
            return BadRequest(new { error = "performerFilter is not a valid related performer filter." });

        var filter = new FaceFilter
        {
            PerformerId = performerId,
            PerformersCriterion = BuildMultiIdCriterion(performerIds, performerExcludes, performersModifier),
            LinkedCriterion = BuildBoolCriterion(linked),
            IgnoredCriterion = BuildBoolCriterion(ignored),
            MergedIntoFaceId = mergedIntoFaceId,
            LabelCriterion = BuildStringCriterion(label, labelModifier),
            PrimarySourceKeyCriterion = BuildStringCriterion(primarySourceKey, primarySourceKeyModifier),
            PathCriterion = pathCriterion,
            HasCoverCriterion = BuildBoolCriterion(hasCover),
            HasSuggestionCriterion = BuildBoolCriterion(hasSuggestion),
            SuspiciousCriterion = BuildBoolCriterion(suspicious),
            DetectionCountCriterion = BuildIntCriterion(detectionCount, detectionCount2, detectionCountModifier),
            AppearanceCountCriterion = BuildIntCriterion(appearanceCount, appearanceCount2, appearanceCountModifier),
            FrameSampleCountCriterion = BuildIntCriterion(frameSampleCount, frameSampleCount2, frameSampleCountModifier),
            VideoCountCriterion = BuildIntCriterion(videoCount, videoCount2, videoCountModifier),
            ImageCountCriterion = BuildIntCriterion(imageCount, imageCount2, imageCountModifier),
            MinSuggestionConfidence = minSuggestionConfidence,
            SuggestionConfidenceCriterion = BuildConfidenceCriterion(suggestionConfidence, suggestionConfidence2, suggestionConfidenceModifier),
            TopSuggestionPerformersCriterion = BuildMultiIdCriterion(topSuggestionPerformerIds, topSuggestionPerformerExcludes, topSuggestionPerformersModifier),
            PerformerFilterCriterion = performerFilterCriterion,
            CustomFieldCriteria = ParseCustomFieldCriteria(customFieldCriteria),
        };
        var findFilter = new FindFilter
        {
            Q = q,
            Sort = sort,
            Direction = direction,
            Seed = seed,
            Page = page,
            PerPage = perPage,
        };
        if (!CanListSuspicious(filter, findFilter))
            return Forbid();

        return Ok(await FindFacePageAsync(filter, findFilter, cancellationToken));
    }

    /// <summary>POST-based filtered query supporting advanced criteria (JSON body).</summary>
    [HttpPost("find")]
    [LeavesFacesUnchanged]
    public async Task<ActionResult<PaginatedResponse<FaceDto>>> FindPost([FromBody] FilteredQueryRequest<FaceFilter> req, CancellationToken cancellationToken)
    {
        var filter = req.ObjectFilter ?? new FaceFilter();
        if (!FilterExpressionQuery.TryValidate(req.FilterExpression, out var expressionError))
            return BadRequest(new { message = expressionError });
        filter.Expression = req.FilterExpression;
        if (FilterExpressionQuery.Contains(req.FilterExpression, leaf =>
                (leaf.PathCriterion != null && !CanReadFiles) || !CanListSuspicious(leaf, req.FindFilter ?? new FindFilter())))
            return Forbid();
        if (filter.PathCriterion is not null && !CanReadFiles)
            return Forbid();

        var findFilter = req.FindFilter ?? new FindFilter();
        if (!CanListSuspicious(filter, findFilter))
            return Forbid();
        findFilter.Page = Math.Max(findFilter.Page, 1);
        // PerPage <= 0 is a count-only request; otherwise the page is capped like the GET list.
        if (findFilter.PerPage > 0)
            findFilter.PerPage = Math.Min(findFilter.PerPage, ListPaging.MaxPerPage);

        return Ok(await FindFacePageAsync(filter, findFilter, cancellationToken));
    }

    private async Task<PaginatedResponse<FaceDto>> FindFacePageAsync(FaceFilter filter, FindFilter findFilter, CancellationToken cancellationToken)
    {
        var totalSw = Stopwatch.StartNew();
        var (items, totalCount) = await _faceRepository.FindAsync(filter, findFilter, cancellationToken);
        logger.LogDebug("Faces.List DB query: {Ms}ms (items={Count}, total={Total})", totalSw.ElapsedMilliseconds, items.Count, totalCount);

        var computedCounts = await LoadComputedCountsAsync(items.Select(face => face.Id).ToArray(), cancellationToken);
        var ordinals = await LoadPerformerFaceOrdinalsAsync(items, cancellationToken);
        var coverFallbacks = await LoadFaceCoverFallbackUrlsAsync(items, cancellationToken);
        var topSuggestions = await LoadShownTopSuggestionsAsync(items, cancellationToken);
        logger.LogDebug("Faces.List total: {Ms}ms", totalSw.ElapsedMilliseconds);

        return new PaginatedResponse<FaceDto>(
            items.Select(face => MapToDto(
                face,
                computedCounts.TryGetValue(face.Id, out var counts) ? counts : null,
                topSuggestions.GetValueOrDefault(face.Id),
                performerFaceOrdinal: ordinals.TryGetValue(face.Id, out var ord) ? ord : null,
                coverFallbackUrl: coverFallbacks.GetValueOrDefault(face.Id))).ToList(),
            totalCount,
            findFilter.Page,
            findFilter.PerPage);
    }

    private static List<int> ParseIntList(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(static part => int.TryParse(part, out var parsed) ? parsed : 0)
                .Where(static id => id > 0)
                .Distinct()
                .ToList();

    private static string? NormalizeCriterionModifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var normalized = value.Trim().ToUpperInvariant();
        return normalized is "EQUALS" or "NOT_EQUALS" or "GREATER_THAN" or "LESS_THAN" or "BETWEEN" or "NOT_BETWEEN" or "IS_NULL" or "NOT_NULL" or "INCLUDES" or "EXCLUDES" or "MATCHES_REGEX" or "NOT_MATCHES_REGEX"
            ? normalized
            : null;
    }

    private static CriterionModifier? ParseCriterionModifier(string? value)
    {
        var normalized = NormalizeCriterionModifier(value);
        return normalized switch
        {
            "EQUALS" => CriterionModifier.Equals,
            "NOT_EQUALS" => CriterionModifier.NotEquals,
            "GREATER_THAN" => CriterionModifier.GreaterThan,
            "LESS_THAN" => CriterionModifier.LessThan,
            "BETWEEN" => CriterionModifier.Between,
            "NOT_BETWEEN" => CriterionModifier.NotBetween,
            "IS_NULL" => CriterionModifier.IsNull,
            "NOT_NULL" => CriterionModifier.NotNull,
            "INCLUDES" => CriterionModifier.Includes,
            "EXCLUDES" => CriterionModifier.Excludes,
            "MATCHES_REGEX" => CriterionModifier.MatchesRegex,
            "NOT_MATCHES_REGEX" => CriterionModifier.NotMatchesRegex,
            _ => null,
        };
    }

    private static StringCriterion? BuildStringCriterion(string? value, string? modifier)
    {
        var parsedModifier = ParseCriterionModifier(modifier) ?? CriterionModifier.Includes;
        if ((parsedModifier == CriterionModifier.IsNull || parsedModifier == CriterionModifier.NotNull) || !string.IsNullOrWhiteSpace(value))
            return new StringCriterion { Value = value?.Trim() ?? string.Empty, Modifier = parsedModifier };

        return null;
    }

    // The related performer filter is a nested object, so the list takes it as JSON in the shape the
    // find endpoint reads it from a body, and with the same serializer settings.
    private bool TryParsePerformerFilter(string? json, out RelatedFilterCriterion<PerformerFilter>? criterion)
    {
        criterion = null;
        if (string.IsNullOrWhiteSpace(json))
            return true;

        try
        {
            criterion = JsonSerializer.Deserialize<RelatedFilterCriterion<PerformerFilter>>(
                json,
                jsonOptions?.Value.JsonSerializerOptions ?? FallbackFilterJsonOptions);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static StringCriterion? BuildPathCriterion(string? value, string? modifier)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var parsedModifier = modifier?.Trim().ToUpperInvariant() switch
        {
            "NOT_UNDER_PATH" => CriterionModifier.NotUnderPath,
            "UNDER_PATH" or null or "" => CriterionModifier.UnderPath,
            _ => ParseCriterionModifier(modifier) ?? CriterionModifier.UnderPath,
        };

        return parsedModifier is CriterionModifier.IsNull or CriterionModifier.NotNull
            ? null
            : new StringCriterion { Value = value.Trim(), Modifier = parsedModifier };
    }

    private static BoolCriterion? BuildBoolCriterion(bool? value)
        => value.HasValue ? new BoolCriterion { Value = value.Value } : null;

    // A performer criterion as the filter dialog writes it: the selected ids, the match mode, and the ids it excludes.
    // Without a modifier the ids are included, as the list always took them. IS_NULL and NOT_NULL need no ids.
    private static MultiIdCriterion? BuildMultiIdCriterion(string? ids, string? excludes, string? modifier)
    {
        var parsedModifier = ParseMultiIdModifier(modifier) ?? CriterionModifier.Includes;
        var value = ParseIntList(ids);
        var excluded = ParseIntList(excludes);
        if (parsedModifier is CriterionModifier.IsNull or CriterionModifier.NotNull)
            return new MultiIdCriterion { Modifier = parsedModifier };
        if (value.Count == 0 && excluded.Count == 0)
            return null;

        return new MultiIdCriterion { Value = value, Modifier = parsedModifier, Excludes = excluded.Count > 0 ? excluded : null };
    }

    private static CriterionModifier? ParseMultiIdModifier(string? value)
        => value?.Trim().ToUpperInvariant() switch
        {
            "INCLUDES" => CriterionModifier.Includes,
            "INCLUDES_ALL" => CriterionModifier.IncludesAll,
            "EXCLUDES" => CriterionModifier.Excludes,
            "EXCLUDES_ALL" => CriterionModifier.ExcludesAll,
            "IS_NULL" => CriterionModifier.IsNull,
            "NOT_NULL" => CriterionModifier.NotNull,
            _ => null,
        };

    // The confidence params are percents, compared as the whole percent the cards show. A modifier without
    // a value has nothing to compare against and is ignored, as the list always did; without a modifier
    // the value is a strict lower bound ("greater than").
    private static DoubleCriterion? BuildConfidenceCriterion(float? value, float? value2, string? modifier)
        => value.HasValue
            ? new DoubleCriterion { Value = value.Value, Value2 = value2, Modifier = ParseCriterionModifier(modifier) ?? CriterionModifier.GreaterThan }
            : null;

    private static IntCriterion? BuildIntCriterion(int? value, int? value2, string? modifier)
    {
        var parsedModifier = ParseCriterionModifier(modifier) ?? CriterionModifier.Equals;
        if (parsedModifier is CriterionModifier.IsNull or CriterionModifier.NotNull || value.HasValue)
            return new IntCriterion { Value = value ?? 0, Value2 = value2, Modifier = parsedModifier };

        return null;
    }

    private static List<CustomFieldCriterion> ParseCustomFieldCriteria(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return [];

            var criteria = new List<CustomFieldCriterion>();
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object)
                    continue;

                var key = GetString(element, "key");
                if (string.IsNullOrWhiteSpace(key))
                    continue;

                criteria.Add(new CustomFieldCriterion
                {
                    Key = key.Trim(),
                    JsonPath = GetString(element, "jsonPath"),
                    Type = GetString(element, "type") ?? CustomFieldTypes.Text,
                    Value = GetString(element, "value") ?? string.Empty,
                    Value2 = GetString(element, "value2"),
                    Modifier = ParseCriterionModifier(GetString(element, "modifier")) ?? CriterionModifier.Equals,
                });
            }

            return criteria;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property))
            return null;

        return property.ValueKind switch
        {
            JsonValueKind.String => property.GetString(),
            JsonValueKind.Number => property.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<FaceDto>> GetById(int id, CancellationToken cancellationToken)
    {
        var face = await db.Faces
            .AsNoTracking()
            .Include(item => item.Performer)
            .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (face is null)
            return NotFound();

        var computedCounts = await LoadComputedCountsAsync(new[] { id }, cancellationToken);
        var topSuggestions = await LoadShownTopSuggestionsAsync([face], cancellationToken);
        var fieldProvenance = await LoadFaceFieldProvenanceAsync(face.Id, cancellationToken);
        var ordinals = await LoadPerformerFaceOrdinalsAsync([face], cancellationToken);
        return Ok(MapToDto(
            face,
            computedCounts.TryGetValue(face.Id, out var counts) ? counts : null,
            topSuggestions.GetValueOrDefault(face.Id),
            fieldProvenance,
            ordinals.TryGetValue(face.Id, out var ord) ? ord : null));
    }

    [HttpGet("{id:int}/appearances")]
    public async Task<ActionResult<PaginatedResponse<FaceAppearanceDto>>> GetAppearances(
        int id,
        [FromQuery] string? q,
        [FromQuery] string? sort,
        [FromQuery] string? direction,
        [FromQuery] int? seed,
        [FromQuery] int page = 1,
        [FromQuery] int perPage = 24,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        perPage = Math.Clamp(perPage, 1, ListPaging.MaxPerPage);

        var faceExists = await db.Faces.AsNoTracking().AnyAsync(face => face.Id == id, cancellationToken);
        if (!faceExists)
            return NotFound();

        var items = await LoadFaceAppearanceItemsAsync(id, cancellationToken);
        if (!string.IsNullOrWhiteSpace(q))
        {
            items = items
                .Where(item =>
                    item.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || item.HostType.Contains(q, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        items = ApplyAppearanceSort(items, sort, direction, seed);
        var totalCount = items.Count;
        var pageItems = items
            .Skip((page - 1) * perPage)
            .Take(perPage)
            .ToList();

        return Ok(new PaginatedResponse<FaceAppearanceDto>(pageItems, totalCount, page, perPage));
    }

    [HttpGet("{id:int}/detections")]
    public async Task<ActionResult<IReadOnlyList<DetectionDto>>> GetDetections(int id, CancellationToken cancellationToken)
    {
        var faceExists = await db.Faces.AsNoTracking().AnyAsync(face => face.Id == id, cancellationToken);
        if (!faceExists)
            return NotFound();

        // Detections of faces merged into this one still refer to the merged face.
        var faceRefIds = await FaceMergedIds.LoadWithMergedAsync(db, id, cancellationToken);
        var detections = await db.Detections
            .AsNoTracking()
            .Where(detection => detection.RefId != null && faceRefIds.Contains(detection.RefId.Value) && detection.RefKind != null && detection.RefKind.ToLower() == "face")
            .OrderByDescending(detection => detection.UpdatedAt)
            .ThenBy(detection => detection.Id)
            .ToListAsync(cancellationToken);

        return Ok(detections.Select(MapDetectionToDto).ToList());
    }

    [HttpGet("/api/videos/{videoId:int}/faces")]
    public async Task<ActionResult<IReadOnlyList<FaceHostFaceDto>>> GetVideoFaces(int videoId, CancellationToken cancellationToken)
        => Ok(await LoadHostFacesAsync(FaceAppearanceHostType.Video, videoId, cancellationToken));

    [HttpGet("/api/images/{imageId:int}/faces")]
    public async Task<ActionResult<IReadOnlyList<FaceHostFaceDto>>> GetImageFaces(int imageId, CancellationToken cancellationToken)
        => Ok(await LoadHostFacesAsync(FaceAppearanceHostType.Image, imageId, cancellationToken));

    [HttpGet("/api/performers/{performerId:int}/faces")]
    public async Task<ActionResult<IReadOnlyList<FaceDto>>> GetPerformerFaces(int performerId, CancellationToken cancellationToken)
    {
        var faces = await db.Faces
            .AsNoTracking()
            .Include(face => face.Performer)
            .Where(face => face.PerformerId == performerId && face.MergedIntoFaceId == null)
            .OrderByDescending(face => face.AppearanceCount)
            .ThenBy(face => NaturalSort.Key(face.Label))
            .ThenBy(face => face.Id)
            .ToListAsync(cancellationToken);

        var computedCounts = await LoadComputedCountsAsync(faces.Select(face => face.Id).ToArray(), cancellationToken);
        var ordinals = await LoadPerformerFaceOrdinalsAsync(faces, cancellationToken);
        var coverFallbacks = await LoadFaceCoverFallbackUrlsAsync(faces, cancellationToken);
        return Ok(faces.Select(face => MapToDto(
            face,
            computedCounts.GetValueOrDefault(face.Id),
            performerFaceOrdinal: ordinals.TryGetValue(face.Id, out var ord) ? ord : null,
            coverFallbackUrl: coverFallbacks.GetValueOrDefault(face.Id))).ToList());
    }

    [HttpGet("review/unlinked")]
    public async Task<ActionResult<IReadOnlyList<FaceDto>>> GetUnlinkedReviewFaces(
        [FromQuery] int take = 24,
        CancellationToken cancellationToken = default)
    {
        take = Math.Clamp(take, 1, 100);
        var faces = await db.Faces
            .AsNoTracking()
            .Include(face => face.Performer)
            .Where(face => face.PerformerId == null && face.MergedIntoFaceId == null && !face.Ignored)
            .OrderByDescending(face => face.AppearanceCount)
            .ThenByDescending(face => face.FrameSampleCount)
            .ThenBy(face => face.Id)
            .Take(take)
            .ToListAsync(cancellationToken);

        var computedCounts = await LoadComputedCountsAsync(faces.Select(face => face.Id).ToArray(), cancellationToken);
        var topSuggestions = await BuildTopSuggestionsAsync(faces, cancellationToken);
        var coverFallbacks = await LoadFaceCoverFallbackUrlsAsync(faces, cancellationToken);
        return Ok(faces.Select(face => MapToDto(
            face,
            computedCounts.GetValueOrDefault(face.Id),
            topSuggestions.GetValueOrDefault(face.Id),
            coverFallbackUrl: coverFallbacks.GetValueOrDefault(face.Id))).ToList());
    }

    [HttpGet("review/ai-run")]
    public async Task<ActionResult<IReadOnlyList<FaceDto>>> GetAiRunReviewFaces(
        [FromQuery] DateTime? startedAt,
        [FromQuery] DateTime? completedAt,
        [FromQuery] int take = 12,
        CancellationToken cancellationToken = default)
    {
        if (!startedAt.HasValue || !completedAt.HasValue)
            return Ok(Array.Empty<FaceDto>());

        take = Math.Clamp(take, 1, 100);
        var windowStart = startedAt.Value.ToUniversalTime().AddMinutes(-1);
        var windowEnd = completedAt.Value.ToUniversalTime().AddMinutes(1);
        // Run provenance is internal correlation data for this face-reading endpoint. The
        // FaceAppearance query below still applies face and media-host visibility filters.
        var runKeys = await db.AiRuns
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(run => run.Status == AiRunStatus.Completed
                && run.StartedAt >= windowStart
                && (run.CompletedAt ?? run.StartedAt) <= windowEnd
                && (run.TargetType == AiRunTargetType.Video || run.TargetType == AiRunTargetType.Image))
            .OrderByDescending(run => run.CompletedAt ?? run.StartedAt)
            .Select(run => run.RunKey)
            .ToArrayAsync(cancellationToken);

        if (runKeys.Length == 0)
            return Ok(Array.Empty<FaceDto>());

        var targets = await db.FaceAppearances
            .AsNoTracking()
            .Where(appearance => appearance.SourceRunId != null && runKeys.Contains(appearance.SourceRunId))
            .Select(appearance => new
            {
                TargetType = appearance.HostType == FaceAppearanceHostType.Video ? AiRunTargetType.Video : AiRunTargetType.Image,
                TargetId = appearance.HostId,
            })
            .Distinct()
            .ToArrayAsync(cancellationToken);
        if (targets.Length != 1)
            return Ok(Array.Empty<FaceDto>());

        var target = targets[0];
        var hostType = target.TargetType == AiRunTargetType.Video ? FaceAppearanceHostType.Video : FaceAppearanceHostType.Image;
        return Ok(await LoadReviewFacesForHostAsync(hostType, target.TargetId, take, cancellationToken));
    }

    [HttpGet("{id:int}/delete-impact")]
    [RequiresPermission(Permissions.FacesDelete)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesDelete)]
    public async Task<ActionResult<FaceDeleteImpactDto>> GetDeleteImpact(int id, CancellationToken cancellationToken)
    {
        var face = await db.Faces
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);

        return face is null
            ? NotFound()
            : Ok(await BuildDeleteImpactAsync(id, face.CoverBlobId is not null, cancellationToken));
    }

    [HttpGet("{id:int}/suggestions")]
    [RequiresPermission(Permissions.FacesRead)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesRead)]
    public async Task<ActionResult<IReadOnlyList<FaceSuggestionDto>>> GetSuggestions(
        int id,
        [FromQuery] int maxResults = ReviewSuggestionCount,
        CancellationToken cancellationToken = default)
    {
        var face = await db.Faces
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (face is null)
            return NotFound();

        if (face.PerformerId.HasValue)
            return Ok(Array.Empty<FaceSuggestionDto>());

        var ranked = await BuildRankedSuggestionsAsync(id, maxResults, cancellationToken);
        await SyncStoredTopSuggestionAsync(face, ranked.FirstOrDefault(), cancellationToken);
        var hidden = await LoadHiddenPerformerIdsAsync(ranked.Select(ResolveLocalPerformerId), cancellationToken);
        return Ok(ranked.Where(s => ResolveLocalPerformerId(s) is not int local || !hidden.Contains(local)).ToList());
    }

    [HttpPost]
    [RequiresPermission(Permissions.FacesWrite)]
    public async Task<ActionResult<FaceDto>> Create([FromBody] FaceCreateDto dto, CancellationToken cancellationToken)
    {
        if (dto.PerformerId.HasValue)
        {
            var performerExists = await db.Performers.AnyAsync(performer => performer.Id == dto.PerformerId.Value, cancellationToken);
            if (!performerExists)
                return ValidationProblem($"Performer {dto.PerformerId.Value} was not found.");
        }

        var face = new Face
        {
            Label = Clean(dto.Label),
            PerformerId = dto.PerformerId,
            Ignored = dto.Ignored,
            PrimarySourceKey = Clean(dto.PrimarySourceKey),
        };

        db.Faces.Add(face);
        await db.SaveChangesAsync(cancellationToken);
        if (face.PerformerId.HasValue)
            await PublishFacesLinkedAsync([face.Id]);

        var created = await db.Faces
            .AsNoTracking()
            .Include(item => item.Performer)
            .FirstAsync(item => item.Id == face.Id, cancellationToken);

        return CreatedAtAction(nameof(GetById), new { id = face.Id }, MapToDto(created));
    }

    [HttpPost("batch/link-top-suggestion")]
    [RequiresPermission(Permissions.FacesWrite)]
    public async Task<ActionResult<FaceBatchOperationResultDto>> BatchLinkTopSuggestion([FromBody] FaceBatchLinkTopSuggestionDto dto, CancellationToken cancellationToken)
    {
        var succeeded = new List<int>();
        var skipped = new List<FaceBatchSkippedDto>();
        var failed = new List<FaceBatchFailedDto>();
        var requestedFaceIds = dto.FaceIds.Distinct().ToArray();
        var facesById = requestedFaceIds.Length == 0
            ? new Dictionary<int, Face>()
            : await db.Faces
                .Where(face => requestedFaceIds.Contains(face.Id))
                .ToDictionaryAsync(face => face.Id, cancellationToken);
        var eligibleFaceIds = facesById.Values
            .Where(face => !face.PerformerId.HasValue && !face.MergedIntoFaceId.HasValue)
            .Select(face => face.Id)
            .ToArray();
        var blockedByFaceId = await LoadBlockedSuggestionIdsAsync(eligibleFaceIds, cancellationToken);
        var suggestionsByFaceId = await BuildRankedSuggestionsByFaceAsync(
            eligibleFaceIds,
            blockedByFaceId,
            TopSuggestionCandidateCount,
            cancellationToken,
            includeReferenceMatches: true);

        var hiddenPerformerIds = await LoadHiddenPerformerIdsAsync(
            suggestionsByFaceId.Values.SelectMany(items => items).Select(ResolveLocalPerformerId), cancellationToken);

        // Each linked face stages rows for every host it appears on, so a large selection is saved in chunks with the
        // tracker cleared between them, keeping memory and held locks bounded by the chunk rather than the selection.
        var hostCountsByFace = await facePerformerPropagationService.CountFaceHostsAsync(eligibleFaceIds, cancellationToken);
        var pendingHostChanges = 0;
        var invalidatedCount = 0;
        var changedTopMatchFaceIds = new List<int>();

        // Each save announces the links it saved before anything else can stop the request, so a client that
        // disconnects part-way through a long selection does not leave saved links unannounced.
        async Task SaveAsync()
        {
            await SaveLinkedBatchAsync(succeeded.Skip(invalidatedCount).ToArray(), facesById, cancellationToken);
            invalidatedCount = succeeded.Count;
        }

        async Task SaveChunkAsync(int nextFaceIndex)
        {
            await SaveAsync();
            db.ChangeTracker.Clear();
            // Reload rather than re-attach: the saved instances still reference the previous chunk's graph
            // through their navigations, and attaching them would track it again.
            var remainingFaceIds = requestedFaceIds[nextFaceIndex..];
            facesById = await db.Faces
                .Where(face => remainingFaceIds.Contains(face.Id))
                .ToDictionaryAsync(face => face.Id, cancellationToken);
            pendingHostChanges = 0;
        }

        for (var faceIndex = 0; faceIndex < requestedFaceIds.Length; faceIndex++)
        {
            var faceId = requestedFaceIds[faceIndex];
            var faceHostCount = hostCountsByFace.GetValueOrDefault(faceId);
            if (pendingHostChanges > 0 && pendingHostChanges + faceHostCount > BatchLinkSaveHostBudget)
                await SaveChunkAsync(faceIndex);
            pendingHostChanges += faceHostCount;

            try
            {
                if (!facesById.TryGetValue(faceId, out var face))
                {
                    skipped.Add(new FaceBatchSkippedDto(faceId, "Face was not found."));
                    continue;
                }

                if (face.MergedIntoFaceId.HasValue)
                {
                    skipped.Add(new FaceBatchSkippedDto(faceId, "Face was merged into another face."));
                    continue;
                }

                if (face.PerformerId.HasValue)
                {
                    skipped.Add(new FaceBatchSkippedDto(faceId, "Face is already linked."));
                    continue;
                }

                suggestionsByFaceId.TryGetValue(faceId, out var suggestions);
                var ordered = suggestions ?? [];

                // A face whose highest-ranked match belongs to a conflict group (the same face matched
                // more than one performer) needs an explicit choice: skip it, link the top directly, or
                // merge the competing matches into the top one.
                var top = ordered.Count > 0 ? ordered[0] : null;

                // The faces list shows each face's stored top match, while this ranks afresh, and the two can differ:
                // the stored match is not recomputed when, say, another face's link tags this face's videos. Linking
                // a performer other than the one the user saw next to the face is never what they asked for, so the
                // face is left for review and its stored match is recomputed. A stored match the user has since
                // rejected was already replaced in their list, so it says nothing about what they saw.
                if (top is not null
                    && face.TopSuggestionPerformerId is int shownPerformerId
                    && shownPerformerId != top.PerformerId
                    && (face.TopSuggestionLocalPerformerId is not int shownLocalPerformerId || shownLocalPerformerId != ResolveLocalPerformerId(top))
                    && !(blockedByFaceId.TryGetValue(faceId, out var blockedPerformerIds) && blockedPerformerIds.Contains(shownPerformerId)))
                {
                    skipped.Add(new FaceBatchSkippedDto(faceId, "The top match changed. Review this face again."));
                    changedTopMatchFaceIds.Add(faceId);
                    continue;
                }

                // The list shows no suggestion when the user cannot read its performer, so there is nothing to link.
                if (top is not null && ResolveLocalPerformerId(top) is int topPerformerId && hiddenPerformerIds.Contains(topPerformerId))
                {
                    skipped.Add(new FaceBatchSkippedDto(faceId, "No linkable top suggestion was available."));
                    continue;
                }

                var conflictGroupId = top?.ConflictGroupId;
                var conflictCandidates = string.IsNullOrEmpty(conflictGroupId)
                    ? []
                    : ordered.Where(item => item.ConflictGroupId == conflictGroupId).ToList();
                if (top is not null && conflictCandidates.Count >= 2)
                {
                    if (!dto.LinkConflicting)
                    {
                        skipped.Add(new FaceBatchSkippedDto(faceId, "Face has conflicting matches."));
                        continue;
                    }

                    // Merging adds the names of the other matches to the top one, so it leaves out a performer the user
                    // cannot read. With none left to merge, the top match is linked directly.
                    var secondaryIds = conflictCandidates
                        .Where(item => item.PerformerId != top.PerformerId
                            && !(ResolveLocalPerformerId(item) is int localId && hiddenPerformerIds.Contains(localId)))
                        .Select(item => item.PerformerId)
                        .ToList();
                    if (dto.MergeConflicting && secondaryIds.Count > 0)
                    {
                        var mergeDecision = new FaceSuggestionDecisionDto(top.PerformerId, FaceSuggestionDecisionValues.Merge, SecondaryPerformerIds: secondaryIds);
                        var mergeOutcome = await TryHandleProviderSuggestionDecisionAsync(faceId, mergeDecision, FaceSuggestionDecisionValues.Merge, cancellationToken);
                        if (mergeOutcome is { Succeeded: true }) { succeeded.Add(faceId); continue; }
                        if (mergeOutcome is { Succeeded: false }) { failed.Add(new FaceBatchFailedDto(faceId, mergeOutcome.Error ?? "Merge was rejected by the provider.")); continue; }
                        skipped.Add(new FaceBatchSkippedDto(faceId, "No provider was available to merge the conflicting matches."));
                        continue;
                    }

                    // Take the top match directly.
                    var topLocalId = ResolveLocalPerformerId(top);
                    if (topLocalId.HasValue)
                    {
                        await facePerformerPropagationService.ApplyLinkChangeAsync(faceId, face.PerformerId, topLocalId, cancellationToken);
                        face.PerformerId = topLocalId;
                        await RecordReferencePerformerLinkAsync(topLocalId.Value, top.ReferenceEndpoint, top.ReferenceExternalId, top.ReferenceWillRefreshFromMetadata, cancellationToken);
                        succeeded.Add(faceId);
                        continue;
                    }

                    if (top.PerformerId < 0)
                    {
                        var topDecision = new FaceSuggestionDecisionDto(top.PerformerId, FaceSuggestionDecisionValues.Accept);
                        var topOutcome = await TryHandleProviderSuggestionDecisionAsync(faceId, topDecision, FaceSuggestionDecisionValues.Accept, cancellationToken);
                        if (topOutcome is { Succeeded: true }) { succeeded.Add(faceId); continue; }
                        if (topOutcome is { Succeeded: false }) { failed.Add(new FaceBatchFailedDto(faceId, topOutcome.Error ?? "Reference performer creation was rejected by the provider.")); continue; }
                    }

                    skipped.Add(new FaceBatchSkippedDto(faceId, "No linkable top match was available."));
                    continue;
                }

                var suggestion = ordered
                    .FirstOrDefault(item => ResolveLocalPerformerId(item) is int localId && !hiddenPerformerIds.Contains(localId));
                var performerId = suggestion is null ? null : ResolveLocalPerformerId(suggestion);
                if (performerId.HasValue)
                {
                    await facePerformerPropagationService.ApplyLinkChangeAsync(faceId, face.PerformerId, performerId, cancellationToken);
                    face.PerformerId = performerId;
                    if (suggestion is not null)
                        await RecordReferencePerformerLinkAsync(performerId.Value, suggestion.ReferenceEndpoint, suggestion.ReferenceExternalId, suggestion.ReferenceWillRefreshFromMetadata, cancellationToken);
                    succeeded.Add(faceId);
                    continue;
                }

                // No local performer to link. If the caller opted in, create-and-link from a reference
                // (SAIE) match via its provider, which may scrape a configured metadata server.
                if (dto.CreateFromReference)
                {
                    var referenceSuggestion = ordered
                        .FirstOrDefault(item => !ResolveLocalPerformerId(item).HasValue
                            && item.PerformerId < 0);
                    if (referenceSuggestion is not null)
                    {
                        var decision = new FaceSuggestionDecisionDto(referenceSuggestion.PerformerId, FaceSuggestionDecisionValues.Accept);
                        var outcome = await TryHandleProviderSuggestionDecisionAsync(faceId, decision, FaceSuggestionDecisionValues.Accept, cancellationToken);
                        if (outcome is { Succeeded: true })
                        {
                            succeeded.Add(faceId);
                            continue;
                        }

                        if (outcome is { Succeeded: false })
                        {
                            failed.Add(new FaceBatchFailedDto(faceId, outcome.Error ?? "Reference performer creation was rejected by the provider."));
                            continue;
                        }
                    }
                }

                skipped.Add(new FaceBatchSkippedDto(faceId, "No linkable top suggestion was available."));
                continue;
            }
            catch (Exception ex)
            {
                failed.Add(new FaceBatchFailedDto(faceId, ex.Message));
            }
        }

        await SaveAsync();
        if (changedTopMatchFaceIds.Count > 0)
            await InvalidateSuggestionAsync(changedTopMatchFaceIds, CancellationToken.None);
        return Ok(new FaceBatchOperationResultDto(succeeded, skipped, failed));
    }

    /// <summary>
    /// Links reviewed faces to one performer, typically the unlinked similar faces of a face already
    /// linked to it, and records a reject decision for each face the reviewer skipped so it stops
    /// suggesting that performer. Faces that are merged, ignored or already linked are left alone, and so is a face
    /// the user marked as not this performer unless the request overrides that mark; an overridden face is linked
    /// and its reject becomes an accept. The skips are saved before any link.
    /// </summary>
    [HttpPost("batch/link")]
    [RequiresPermission(Permissions.FacesWrite)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite, ActionArgumentName = "dto", PropertyName = "FaceIds")]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite, ActionArgumentName = "dto", PropertyName = "RejectFaceIds")]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite, ActionArgumentName = "dto", PropertyName = "OverrideRejectFaceIds")]
    public async Task<ActionResult<FaceBatchLinkResultDto>> BatchLink([FromBody] FaceBatchLinkDto dto, CancellationToken cancellationToken)
    {
        // Ready to link is rechecked like Strong matches; faces from Needs a look are chosen one at a time, so they
        // get the per-face recheck of All suggestions.
        var reviewCategory = dto.ReviewCategory switch { "ready" => "supported", "review" => "suggested", var other => other };
        if (reviewCategory is not (null or "suggested" or "supported" or "shared" or "limited" or "visual" or "conflicts" or "rejected"))
            return BadRequest("Unknown face review category.");
        if (reviewCategory is "supported" or "shared" or "limited" && dto.OverrideRejectFaceIds is { Count: > 0 })
            return BadRequest("Reverse a rejection from the Rejected list.");
        var overrideRejectFaceIds = (dto.OverrideRejectFaceIds ?? []).ToHashSet();
        // A face listed both to link and to override its reject is taken as the override, the more explicit of the two.
        var linkFaceIds = dto.FaceIds.Concat(overrideRejectFaceIds).Distinct().ToArray();
        var rejectFaceIds = (dto.RejectFaceIds ?? []).Distinct().ToArray();
        if (linkFaceIds.Length == 0 && rejectFaceIds.Length == 0)
            return ValidationProblem("Select at least one face to link or skip.");
        if (linkFaceIds.Intersect(rejectFaceIds).Any())
            return ValidationProblem("A face cannot be both linked and skipped.");

        // Reject decisions are per user, so remembering a skip needs a signed-in user.
        int? userId = principalAccessor?.Current?.UserId;
        if (rejectFaceIds.Length > 0 && userId is null)
            return Unauthorized();

        var performerExists = await db.Performers.AnyAsync(item => item.Id == dto.PerformerId, cancellationToken);
        if (!performerExists)
            return ValidationProblem($"Performer {dto.PerformerId} was not found.");

        var linked = new List<int>();
        var rejected = new List<int>();
        var skipped = new List<FaceBatchSkippedDto>();
        var failed = new List<FaceBatchFailedDto>();

        // The skips are saved first, on their own, so another batch that reads this user's marks after this save
        // already sees them. This narrows the race between concurrent batches but does not close it: another
        // request that read the marks before this save, and is still linking, can link a face skipped here, which
        // then ends up linked with the reject kept beside it.
        if (rejectFaceIds.Length > 0)
        {
            var rejectFaces = await db.Faces
                .AsNoTracking()
                .Where(face => rejectFaceIds.Contains(face.Id))
                .ToDictionaryAsync(face => face.Id, cancellationToken);
            var existingDecisions = await db.FaceSuggestionDecisions
                .Where(item => rejectFaceIds.Contains(item.FaceId) && item.PerformerId == dto.PerformerId && item.UserId == userId)
                .ToDictionaryAsync(item => item.FaceId, cancellationToken);
            foreach (var faceId in rejectFaceIds)
            {
                rejectFaces.TryGetValue(faceId, out var face);
                if (face is null)
                {
                    skipped.Add(new FaceBatchSkippedDto(faceId, "Face was not found."));
                    continue;
                }

                if (face.MergedIntoFaceId is not null)
                {
                    skipped.Add(new FaceBatchSkippedDto(faceId, "Face was merged into another face."));
                    continue;
                }

                if (face.PerformerId == dto.PerformerId)
                {
                    skipped.Add(new FaceBatchSkippedDto(faceId, "Face is already linked to this performer."));
                    continue;
                }

                if (existingDecisions.TryGetValue(faceId, out var decision))
                    decision.Decision = FaceSuggestionDecisionValues.Reject;
                else
                    db.FaceSuggestionDecisions.Add(new FaceSuggestionDecision
                    {
                        FaceId = faceId,
                        PerformerId = dto.PerformerId,
                        UserId = userId!.Value,
                        Decision = FaceSuggestionDecisionValues.Reject,
                    });
                rejected.Add(faceId);
            }
        }

        // The stored suggestions stay: reads leave out a performer this user rejected, and other users still see them.
        if (rejected.Count > 0)
            await db.SaveChangesAsync(cancellationToken);

        // The user's "not this performer" marks are read here, inside the request and after the skips are saved,
        // so a client showing a list from before a reject was saved cannot link that face without saying so.
        // They are read again whenever a chunk reloads its faces, so a reject another request saves meanwhile
        // stops this request's later chunks, though not the chunk already being linked. The explicit user check
        // matters for a principal that bypasses the per-user decision filter.
        async Task<HashSet<int>> ReadMarksAsync(IReadOnlyCollection<int> faceIds)
        {
            if (userId is not int deciderId || faceIds.Count == 0)
                return [];
            return (await db.FaceSuggestionDecisions
                .AsNoTracking()
                .Where(item => faceIds.Contains(item.FaceId)
                    && item.PerformerId == dto.PerformerId
                    && item.UserId == deciderId
                    && item.Decision == FaceSuggestionDecisionValues.Reject)
                .Select(item => item.FaceId)
                .ToListAsync(cancellationToken))
                .ToHashSet();
        }

        var markedNotThisPerformer = await ReadMarksAsync(linkFaceIds);

        FaceBatchSkippedDto? SkipReason(int faceId, Face? face) => face switch
        {
            null => new(faceId, "Face was not found."),
            { MergedIntoFaceId: not null } => new(faceId, "Face was merged into another face."),
            _ when face.PerformerId == dto.PerformerId => new(faceId, "Face is already linked to this performer."),
            { PerformerId: not null } => new(faceId, "Face is linked to another performer."),
            { Ignored: true } => new(faceId, "Face is ignored."),
            _ when markedNotThisPerformer.Contains(faceId) && !overrideRejectFaceIds.Contains(faceId)
                => new(faceId, "Face is marked as not this performer."),
            _ => null,
        };

        // Each linked face stages rows for every host it appears on, so a large batch is saved in chunks with the
        // tracker cleared between them, as BatchLinkTopSuggestion does.
        var facesById = linkFaceIds.Length == 0
            ? new Dictionary<int, Face>()
            : await db.Faces
                .Where(face => linkFaceIds.Contains(face.Id))
                .ToDictionaryAsync(face => face.Id, cancellationToken);
        var hostCountsByFace = await facePerformerPropagationService.CountFaceHostsAsync(
            facesById.Values.Where(face => SkipReason(face.Id, face) is null).Select(face => face.Id).ToArray(),
            cancellationToken);
        // An explicit choice in Conflicts or Rejected may override the ranking. Suggested and
        // visual bulk selections must not silently accept new evidence for a different person.
        var changedTopMatchFaceIds = new HashSet<int>();
        var conflictingFaceIds = new HashSet<int>();
        var changedGroup = new HashSet<int>();
        if (reviewCategory is "suggested" or "supported" or "shared" or "limited" or "visual" && linkFaceIds.Length > 0)
        {
            var eligible = facesById.Values.Where(f => SkipReason(f.Id, f) is null).Select(f => f.Id).ToArray();
            if (reviewCategory is "supported" or "shared" or "limited")
            {
                // A grouped preview is advisory. Recheck both the saved suggestion and its independent
                // support before asking the suggesters for the current winner and reference conflicts.
                var candidates = db.Faces.AsNoTracking().Where(f => eligible.Contains(f.Id)
                    && f.TopSuggestionPerformerId != null && f.TopSuggestionLocalPerformerId == dto.PerformerId
                    && f.PerformerId == null && !f.Ignored && f.MergedIntoFaceId == null);
                var group = await GroupSuggestionsAsync(dto.PerformerId, candidates, reviewCategory, cancellationToken);
                changedGroup.UnionWith(eligible.Where(id => !group.ContainsKey(id)));
                eligible = eligible.Where(group.ContainsKey).ToArray();
            }
            var blocked = await LoadBlockedSuggestionIdsAsync(eligible, cancellationToken);
            var current = await BuildRankedSuggestionsByFaceAsync(eligible, blocked, ReviewSuggestionCount,
                cancellationToken, includeReferenceMatches: true);
            foreach (var faceId in eligible)
            {
                var suggestions = current.GetValueOrDefault(faceId) ?? [];
                var top = suggestions.FirstOrDefault();
                if (top is null ? reviewCategory != "visual" : ResolveLocalPerformerId(top) != dto.PerformerId)
                    changedTopMatchFaceIds.Add(faceId);
                else if (top?.ConflictGroupId is { Length: > 0 } group && suggestions.Count(s => s.ConflictGroupId == group) > 1)
                    conflictingFaceIds.Add(faceId);
            }
            if (changedTopMatchFaceIds.Count > 0)
                await InvalidateSuggestionAsync(changedTopMatchFaceIds.ToArray(), cancellationToken);
        }
        var pendingHostChanges = 0;
        var invalidatedCount = 0;

        async Task SaveAsync()
        {
            await SaveLinkedBatchAsync(linked.Skip(invalidatedCount).ToArray(), facesById, cancellationToken);
            invalidatedCount = linked.Count;
        }

        for (var faceIndex = 0; faceIndex < linkFaceIds.Length; faceIndex++)
        {
            var faceId = linkFaceIds[faceIndex];
            var faceHostCount = hostCountsByFace.GetValueOrDefault(faceId);
            if (pendingHostChanges > 0 && pendingHostChanges + faceHostCount > BatchLinkSaveHostBudget)
            {
                await SaveAsync();
                db.ChangeTracker.Clear();
                var remainingFaceIds = linkFaceIds[faceIndex..];
                facesById = await db.Faces
                    .Where(face => remainingFaceIds.Contains(face.Id))
                    .ToDictionaryAsync(face => face.Id, cancellationToken);
                markedNotThisPerformer = await ReadMarksAsync(remainingFaceIds);
                pendingHostChanges = 0;
            }

            facesById.TryGetValue(faceId, out var face);
            if (SkipReason(faceId, face) is { } skip)
            {
                skipped.Add(skip);
                continue;
            }

            if (changedGroup.Contains(faceId))
            {
                skipped.Add(new FaceBatchSkippedDto(faceId, "The evidence for this group changed. Review this face again."));
                continue;
            }
            if (conflictingFaceIds.Contains(faceId))
            {
                skipped.Add(new FaceBatchSkippedDto(faceId, "Competing reference matches need a decision on the face overview."));
                continue;
            }
            if (changedTopMatchFaceIds.Contains(faceId))
            {
                skipped.Add(new FaceBatchSkippedDto(faceId, "The suggested match changed. Review this face again."));
                continue;
            }

            pendingHostChanges += faceHostCount;
            try
            {
                await facePerformerPropagationService.ApplyLinkChangeAsync(faceId, null, dto.PerformerId, cancellationToken);
                face!.PerformerId = dto.PerformerId;
                await RecordManualFaceFieldProvenanceAsync(faceId, new Dictionary<string, object?> { ["performer_id"] = dto.PerformerId }, cancellationToken);
                linked.Add(faceId);
            }
            catch (Exception ex)
            {
                failed.Add(new FaceBatchFailedDto(faceId, ex.Message));
            }
        }

        await SaveAsync();
        // Only an overridden face had a reject when the marks were read. A reject found later on any other linked
        // face was written meanwhile by another request, such as another face's review skipping it, and stays.
        await SupersedeRejectsByLinkAsync(linked.Where(overrideRejectFaceIds.Contains).ToArray(), dto.PerformerId, CancellationToken.None);
        return Ok(new FaceBatchLinkResultDto(linked, rejected, skipped, failed));
    }

    [HttpPost("batch/delete")]
    [RequiresPermission(Permissions.FacesDelete)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesDelete, ActionArgumentName = "dto", PropertyName = "FaceIds")]
    public IActionResult BatchDelete([FromBody] FaceBatchDeleteDto dto, CancellationToken cancellationToken)
    {
        var ids = dto.FaceIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0)
            return BadRequest("Select at least one face to delete.");

        return Accepted(bulkDeletionJobService!.Start(
            principalAccessor?.Current,
            BulkDeletionEntityKind.Face,
            ids));
    }

    [HttpPost("{id:int}/create-performer")]
    [RequiresPermission(Permissions.FacesWrite)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite)]
    public async Task<ActionResult<FaceDto>> CreatePerformerFromFace(int id, [FromBody] FaceCreatePerformerDto dto, CancellationToken cancellationToken)
    {
        var name = Clean(dto.Name);
        if (string.IsNullOrWhiteSpace(name))
            return ValidationProblem("A performer name is required.");

        var face = await db.Faces.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (face is null)
            return NotFound();
        if (face.MergedIntoFaceId is int mergedIntoFaceId)
            return ValidationProblem($"Face {id} was merged into face {mergedIntoFaceId}. Change that face's link instead.");
        if (face.PerformerId.HasValue)
            return ValidationProblem("This face is already linked to a performer.");

        var performer = new Performer { Name = name };
        await TrySetLocalPerformerImageFromFaceAsync(face, performer, dto.SetPerformerImage, cancellationToken);

        db.Performers.Add(performer);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (EntityNameConflictException exception)
        {
            return Conflict(new { code = "PERFORMER_NAME_CONFLICT", message = exception.Message });
        }

        await facePerformerPropagationService.ApplyLinkChangeAsync(id, face.PerformerId, performer.Id, cancellationToken);
        face.PerformerId = performer.Id;
        await RecordManualFaceFieldProvenanceAsync(face.Id, new Dictionary<string, object?> { ["performer_id"] = performer.Id }, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await PublishFacesLinkedAsync([id]);
        await InvalidateSuggestionForLinkChangeAsync(id, CancellationToken.None);

        var updated = await db.Faces
            .AsNoTracking()
            .Include(item => item.Performer)
            .FirstAsync(item => item.Id == id, cancellationToken);

        return Ok(MapToDto(updated));
    }

    [HttpPut("{id:int}")]
    [RequiresPermission(Permissions.FacesWrite)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite)]
    public async Task<ActionResult<FaceDto>> Update(int id, [FromBody] FaceUpdateDto dto, CancellationToken cancellationToken)
    {
        var face = await db.Faces.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (face is null)
            return NotFound();
        if (face.MergedIntoFaceId is int mergedIntoFaceId)
            return ValidationProblem($"Face {id} was merged into face {mergedIntoFaceId}. Change that face's link instead.");

        var originalLabel = face.Label;
        var originalPerformerId = face.PerformerId;
        var originalIgnored = face.Ignored;
        var originalPrimarySourceKey = face.PrimarySourceKey;

        if (dto.PerformerId.HasValue)
        {
            var performerExists = await db.Performers.AnyAsync(performer => performer.Id == dto.PerformerId.Value, cancellationToken);
            if (!performerExists)
                return ValidationProblem($"Performer {dto.PerformerId.Value} was not found.");
        }

        face.Label = Clean(dto.Label);
        await facePerformerPropagationService.ApplyLinkChangeAsync(id, face.PerformerId, dto.PerformerId, cancellationToken);
        face.PerformerId = dto.PerformerId;
        face.Ignored = dto.Ignored;
        face.PrimarySourceKey = Clean(dto.PrimarySourceKey);

        var manualFields = new Dictionary<string, object?>();
        if (!string.Equals(originalLabel, face.Label, StringComparison.Ordinal))
            manualFields["label"] = face.Label;
        if (originalPerformerId != face.PerformerId)
            manualFields["performer_id"] = face.PerformerId;
        if (originalIgnored != face.Ignored)
            manualFields["ignored"] = face.Ignored;
        if (!string.Equals(originalPrimarySourceKey, face.PrimarySourceKey, StringComparison.Ordinal))
            manualFields["primary_source_key"] = face.PrimarySourceKey;
        await RecordManualFaceFieldProvenanceAsync(face.Id, manualFields, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        if (originalPerformerId != face.PerformerId)
        {
            await PublishFacesLinkedAsync([id]);
            if (face.PerformerId is int linkedPerformerId)
                await SupersedeRejectsByLinkAsync([id], linkedPerformerId, CancellationToken.None);
            await InvalidateSuggestionForLinkChangeAsync(id, CancellationToken.None);
        }

        var updated = await db.Faces
            .AsNoTracking()
            .Include(item => item.Performer)
            .FirstAsync(item => item.Id == id, cancellationToken);

        return Ok(MapToDto(updated, fieldProvenance: await LoadFaceFieldProvenanceAsync(updated.Id, cancellationToken)));
    }

    [HttpDelete("{id:int}")]
    [RequiresPermission(Permissions.FacesDelete)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesDelete)]
    public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
    {
        if (bulkEntityDeletionService is not null)
        {
            var deletedBySharedService = await bulkEntityDeletionService.DeleteAsync(
                BulkDeletionEntityKind.Face,
                id,
                new BulkDeletionExecutionContext(),
                deleteFiles: false,
                deleteGenerated: true,
                cancellationToken,
                publishEvent: false);
            return deletedBySharedService ? NoContent() : NotFound();
        }

        var clearedEvidence = new List<ClearedFaceRunEvidence>();
        var deleted = false;
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            clearedEvidence.Clear();
            var propagationHosts = new HashSet<(FaceAppearanceHostType HostType, int HostId)>();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            deleted = await DeleteFaceAsync(id, cancellationToken, clearedEvidence, propagationHosts);
            if (!deleted)
                return;

            await db.SaveChangesAsync(cancellationToken);
            await facePerformerPropagationService.ReconcileHostsUnscopedAsync(propagationHosts, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
        if (!deleted)
            return NotFound();
        await NotifyHostFacesClearedAsync(clearedEvidence, cancellationToken);

        return NoContent();
    }

    [HttpPost("{id:int}/link")]
    [RequiresPermission(Permissions.FacesWrite)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite)]
    public async Task<ActionResult<FaceDto>> Link(int id, [FromBody] FaceLinkDto dto, CancellationToken cancellationToken)
    {
        var face = await db.Faces.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (face is null)
            return NotFound();

        if (dto.AssignmentFindingId is int findingId)
        {
            if (ReviewEvidenceProvider() is null || principalAccessor?.Current?.UserId is not int reviewer)
                return Forbid();
            // Only a doubt about the face as a whole is a reason to relink all of it from the review.
            if (!await SuspiciousFindings(reviewer, face.PerformerId, id).AnyAsync(x => x.Id == findingId
                    && db.Set<FaceAssignmentSummary>().Any(s => s.FaceId == id && s.Concern != null), cancellationToken)
                || dto.AssignmentVersion != (await AssignmentVersions([id], cancellationToken))[id])
                return Conflict(new { error = "The face assignment changed. Refresh the review." });
        }

        // A merged face is a hidden tombstone: its appearances belong to the face it was merged into, so changing
        // its link would report success and change nothing the user can see. The link to change is that face's.
        if (face.MergedIntoFaceId is int mergedIntoFaceId)
            return ValidationProblem($"Face {id} was merged into face {mergedIntoFaceId}. Change that face's link instead.");

        Performer? performer = null;
        if (dto.PerformerId.HasValue)
        {
            performer = await db.Performers
                .Include(item => item.RemoteIds)
                .FirstOrDefaultAsync(item => item.Id == dto.PerformerId.Value, cancellationToken);
            if (performer is null)
                return ValidationProblem($"Performer {dto.PerformerId.Value} was not found.");
        }

        if (await SaveFaceLinkAsync(face, performer, dto.SetPerformerImage, cancellationToken))
            await PublishFacesLinkedAsync([id]);
        await CleanUpAfterFaceLinkAsync(face);

        var linked = await db.Faces
            .AsNoTracking()
            .Include(item => item.Performer)
            .FirstAsync(item => item.Id == id, cancellationToken);

        return Ok(MapToDto(linked, fieldProvenance: await LoadFaceFieldProvenanceAsync(linked.Id, cancellationToken)));
    }

    [HttpPost("{id:int}/suggestions/decision")]
    [RequiresPermission(Permissions.FacesWrite)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite)]
    public async Task<ActionResult<FaceDto>> RecordSuggestionDecision(int id, [FromBody] FaceSuggestionDecisionDto dto, CancellationToken cancellationToken)
    {
        if (principalAccessor?.Current?.UserId is not int userId)
            return Unauthorized();

        var normalizedDecision = dto.Decision.Trim().ToLowerInvariant();
        if (normalizedDecision is not FaceSuggestionDecisionValues.Accept and not FaceSuggestionDecisionValues.Reject and not FaceSuggestionDecisionValues.Merge)
            return ValidationProblem("Decision must be 'accept', 'reject', or 'merge'.");

        var face = await db.Faces.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (face is null)
            return NotFound();
        if (face.MergedIntoFaceId is int mergedIntoFaceId)
            return ValidationProblem($"Face {id} was merged into face {mergedIntoFaceId}. Change that face's link instead.");
        var previousPerformerId = face.PerformerId;

        // Merging competing reference matches is always provider business (the ids may be reference-encoded
        // and the fold-in logic lives in the reference suggester), so route it straight to the handler.
        if (normalizedDecision == FaceSuggestionDecisionValues.Merge)
        {
            var mergeOutcome = await TryHandleProviderSuggestionDecisionAsync(id, dto, normalizedDecision, cancellationToken);
            if (mergeOutcome is null)
                return ValidationProblem("No provider is available to merge these matches.");
            if (mergeOutcome.Succeeded)
            {
                await PublishFacesLinkedIfChangedAsync(id, previousPerformerId);
                await InvalidateSuggestionForLinkChangeAsync(id, CancellationToken.None);
                return Ok(await LoadFaceDtoAsync(id, cancellationToken));
            }
            return StatusCode(mergeOutcome.StatusCode ?? StatusCodes.Status400BadRequest, new { error = mergeOutcome.Error ?? "Merge was not accepted by the provider." });
        }

        var performer = await db.Performers
            .Include(item => item.RemoteIds)
            .FirstOrDefaultAsync(item => item.Id == dto.PerformerId, cancellationToken);
        if (performer is null)
        {
            var providerOutcome = await TryHandleProviderSuggestionDecisionAsync(id, dto, normalizedDecision, cancellationToken);
            if (providerOutcome is not null)
            {
                if (providerOutcome.Succeeded)
                {
                    // Provider decisions (reference-pack matches) are recorded in the provider's own store
                    // and are global, so the suggester already honours them — but the cached projection
                    // still holds the decided match until it is recomputed. Drop it so the faces list
                    // stops offering a reference match the user just rejected.
                    if (normalizedDecision == FaceSuggestionDecisionValues.Accept)
                    {
                        await PublishFacesLinkedIfChangedAsync(id, previousPerformerId);
                        await InvalidateSuggestionForLinkChangeAsync(id, CancellationToken.None);
                    }
                    else
                        await InvalidateSuggestionAsync(new[] { id }, CancellationToken.None);

                    return Ok(await LoadFaceDtoAsync(id, cancellationToken));
                }

                return StatusCode(providerOutcome.StatusCode ?? StatusCodes.Status400BadRequest, new { error = providerOutcome.Error ?? "Suggestion decision was not accepted by the provider." });
            }

            return ValidationProblem($"Performer {dto.PerformerId} was not found.");
        }

        var decision = await db.FaceSuggestionDecisions
            .FirstOrDefaultAsync(item => item.FaceId == id && item.PerformerId == dto.PerformerId && item.UserId == userId, cancellationToken);

        if (decision is null)
        {
            db.FaceSuggestionDecisions.Add(new FaceSuggestionDecision
            {
                FaceId = id,
                PerformerId = dto.PerformerId,
                UserId = userId,
                Decision = normalizedDecision,
            });
        }
        else
        {
            decision.Decision = normalizedDecision;
        }

        var acceptChangesLink = normalizedDecision == FaceSuggestionDecisionValues.Accept && face.PerformerId != dto.PerformerId;
        if (normalizedDecision == FaceSuggestionDecisionValues.Accept)
        {
            await facePerformerPropagationService.ApplyLinkChangeAsync(id, face.PerformerId, dto.PerformerId, cancellationToken);
            face.PerformerId = dto.PerformerId;
            await TrySetLocalPerformerImageFromFaceAsync(face, performer, dto.SetPerformerImage, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        if (normalizedDecision == FaceSuggestionDecisionValues.Accept)
        {
            if (acceptChangesLink)
                await PublishFacesLinkedAsync([id]);
            await InvalidateSuggestionForLinkChangeAsync(id, CancellationToken.None);
            // A reference (metadata-server) match that resolved to an existing local performer arrives
            // here as a plain positive-id accept, so the reference enrichment was skipped. Record this
            // server's remote id on the performer (and scrape it when enabled).
            await RecordReferencePerformerLinkAsync(dto.PerformerId, dto.ReferenceEndpoint, dto.ReferenceExternalId, dto.ReferenceUpdateMetadata, cancellationToken);
        }

        // A rejection needs no invalidation: it is this user's own, reads leave the rejected performer out for them,
        // and the stored suggestion belongs to every user.
        return Ok(await LoadFaceDtoAsync(id, cancellationToken));
    }

    // When a reference (metadata-server) match resolved to an existing local performer, the accept comes
    // in as a normal positive-id link, so the reference enrichment never ran. Record this server's remote
    // id on the linked performer (and scrape it to refresh image/bio/aliases when the user enabled
    // "Update existing performers from metadata servers"). No-op for non-reference links, when the
    // performer already carries the id, or when no importer is registered.
    private async Task RecordReferencePerformerLinkAsync(int performerId, string? endpoint, string? externalId, bool updateMetadata, CancellationToken cancellationToken)
    {
        if (referencePerformerImporter is null || performerId <= 0
            || string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(externalId))
            return;

        await referencePerformerImporter.TryImportAsync(performerId, endpoint!, externalId!, importMetadata: updateMetadata, cancellationToken);
    }

    private async Task<FaceDto> LoadFaceDtoAsync(int id, CancellationToken cancellationToken)
    {
        var updated = await db.Faces
            .AsNoTracking()
            .Include(item => item.Performer)
            .FirstAsync(item => item.Id == id, cancellationToken);

        return MapToDto(updated, fieldProvenance: await LoadFaceFieldProvenanceAsync(updated.Id, cancellationToken));
    }

    private async Task<FaceSuggestionDecisionOutcome?> TryHandleProviderSuggestionDecisionAsync(int faceId, FaceSuggestionDecisionDto dto, string normalizedDecision, CancellationToken cancellationToken)
    {
        var handlers = ActiveSuggestionDecisionHandlers();
        if (handlers.Count == 0)
            return null;

        var request = new FaceSuggestionDecisionRequest(faceId, dto.PerformerId, normalizedDecision, dto.SetPerformerImage == true, dto.SecondaryPerformerIds);
        foreach (var handler in handlers)
        {
            var outcome = await handler.TryHandleAsync(request, cancellationToken);
            if (outcome.Handled)
                return outcome;
        }

        return null;
    }

    // Saves a face's link to a performer, or its removal, and says whether the link changed. The caller announces a
    // changed link and then calls CleanUpAfterFaceLinkAsync, in that order: the announcement must follow the save
    // with nothing in between that a disconnecting client could stop.
    private async Task<bool> SaveFaceLinkAsync(Face face, Performer? performer, bool setPerformerImage, CancellationToken cancellationToken)
    {
        var previousPerformerId = face.PerformerId;
        await facePerformerPropagationService.ApplyLinkChangeAsync(face.Id, face.PerformerId, performer?.Id, cancellationToken);
        face.PerformerId = performer?.Id;
        if (performer is not null)
            await TrySetLocalPerformerImageFromFaceAsync(face, performer, setPerformerImage, cancellationToken);
        await RecordManualFaceFieldProvenanceAsync(face.Id, new Dictionary<string, object?> { ["performer_id"] = face.PerformerId }, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return previousPerformerId != face.PerformerId;
    }

    private async Task CleanUpAfterFaceLinkAsync(Face face)
    {
        if (face.PerformerId is int linkedPerformerId)
            await SupersedeRejectsByLinkAsync([face.Id], linkedPerformerId, CancellationToken.None);
        await InvalidateSuggestionForLinkChangeAsync(face.Id, CancellationToken.None);
    }

    [HttpPost("{id:int}/merge-into")]
    [RequiresPermission(Permissions.FacesWrite)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite)]
    public async Task<ActionResult<FaceDto>> MergeInto(int id, [FromBody] FaceMergeDto dto, CancellationToken cancellationToken)
    {
        if (id == dto.TargetFaceId)
            return ValidationProblem("A face cannot be merged into itself.");

        if (!await db.Faces.AnyAsync(item => item.Id == id, cancellationToken))
            return NotFound();

        var (error, targetGainedPerformer) = await MergeFaceIntoAsync(id, dto.TargetFaceId, cancellationToken);
        if (error is not null)
            return ValidationProblem(error);
        if (targetGainedPerformer)
        {
            await PublishFacesLinkedAsync([dto.TargetFaceId]);
            await InvalidateSuggestionForLinkChangeAsync(dto.TargetFaceId, CancellationToken.None);
        }

        var merged = await db.Faces
            .AsNoTracking()
            .Include(item => item.Performer)
            .FirstAsync(item => item.Id == id, cancellationToken);

        return Ok(MapToDto(merged));
    }

    // Merges one face into another and reports whether the target took over the merged face's performer link, which
    // the caller then announces. Returns a message instead when the two faces cannot be merged.
    private async Task<(string? Error, bool TargetGainedPerformer)> MergeFaceIntoAsync(int id, int targetFaceId, CancellationToken cancellationToken)
    {
        var face = await db.Faces.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (face is null)
            return ($"Face {id} was not found.", false);
        if (face.MergedIntoFaceId.HasValue)
            return ("Cannot merge a face that has already been merged.", false);

        var target = await db.Faces.AsNoTracking().FirstOrDefaultAsync(item => item.Id == targetFaceId, cancellationToken);
        if (target is null)
            return ($"Target face {targetFaceId} was not found.", false);

        if (target.MergedIntoFaceId.HasValue)
            return ("Cannot merge into a face that has already been merged.", false);

        var strategy = db.Database.CreateExecutionStrategy();
        var targetGainedPerformer = false;
        await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

            var workingFace = await db.Faces.FirstOrDefaultAsync(item => item.Id == id, cancellationToken)
                ?? throw new InvalidOperationException("The source face changed while the merge was being applied.");
            var workingTarget = await db.Faces.FirstOrDefaultAsync(item => item.Id == targetFaceId, cancellationToken)
                ?? throw new InvalidOperationException("The target face changed while the merge was being applied.");
            if (workingFace.MergedIntoFaceId.HasValue || workingTarget.MergedIntoFaceId.HasValue)
                throw new InvalidOperationException("A face changed merge state while the merge was being applied.");

            var sourceAppearances = await db.FaceAppearances
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(appearance => appearance.FaceId == workingFace.Id)
                .ToListAsync(cancellationToken);
            var targetHosts = await db.FaceAppearances
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(appearance => appearance.FaceId == workingTarget.Id)
                .Select(appearance => new { appearance.HostType, appearance.HostId })
                .ToListAsync(cancellationToken);
            var affectedHosts = sourceAppearances
                .Select(appearance => (appearance.HostType, appearance.HostId))
                .Concat(targetHosts.Select(host => (host.HostType, host.HostId)))
                .Distinct()
                .ToArray();

            var copiedAppearances = sourceAppearances.Select(appearance => new FaceAppearance
            {
                FaceId = workingTarget.Id,
                HostType = appearance.HostType,
                HostId = appearance.HostId,
                FirstSeenAtSec = appearance.FirstSeenAtSec,
                LastSeenAtSec = appearance.LastSeenAtSec,
                SampleCount = appearance.SampleCount,
                RetainedSpatialSampleCount = appearance.RetainedSpatialSampleCount,
                SegmentCount = appearance.SegmentCount,
                RepresentativeFrameSec = appearance.RepresentativeFrameSec,
                TopConfidence = appearance.TopConfidence,
                GroupKey = appearance.GroupKey,
                Payload = appearance.Payload is null
                    ? null
                    : JsonDocument.Parse(appearance.Payload.RootElement.GetRawText()),
                SourceKey = appearance.SourceKey,
                SourceRunId = appearance.SourceRunId,
            }).ToList();
            db.FaceAppearances.AddRange(copiedAppearances);

            workingFace.MergedIntoFaceId = workingTarget.Id;
            targetGainedPerformer = false;
            if (workingFace.PerformerId.HasValue && workingTarget.PerformerId == null)
            {
                workingTarget.PerformerId = workingFace.PerformerId;
                targetGainedPerformer = true;
            }
            if (string.IsNullOrWhiteSpace(workingTarget.Label) && !string.IsNullOrWhiteSpace(workingFace.Label))
                workingTarget.Label = workingFace.Label;

            await db.SaveChangesAsync(cancellationToken);

            // What undoing this merge has to take back: the copies, and the link if the target took it over.
            await SaveMergeRecordAsync(
                new FaceMergeRecord(workingTarget.Id, copiedAppearances.Select(appearance => appearance.Id).ToArray(), targetGainedPerformer ? workingTarget.PerformerId : null, DateTime.UtcNow)
                {
                    SourceAppearanceIds = sourceAppearances.Select(appearance => appearance.Id).ToArray(),
                },
                workingFace.Id,
                cancellationToken);

            await facePerformerPropagationService.ReconcileHostsUnscopedAsync(affectedHosts, cancellationToken);

            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
        return (null, targetGainedPerformer);
    }

    // A merge made on a face's page copies the merged face's appearances to the target. The record of which copies
    // those were is what lets the merge be undone; merges made before records were kept cannot be.
    private const string FaceMergeRecordOwner = "cove.face-merges";

    // The copies are listed in the order of the merged face's own appearances they were made from.
    private sealed record FaceMergeRecord(int TargetFaceId, int[] CopiedAppearanceIds, int? TargetGainedPerformerId, DateTime MergedAt)
    {
        public int[] SourceAppearanceIds { get; init; } = [];
    }

    private static string FaceMergeRecordKey(int mergedFaceId)
        => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"merge:{mergedFaceId}");

    private async Task SaveMergeRecordAsync(FaceMergeRecord record, int mergedFaceId, CancellationToken cancellationToken)
    {
        var key = FaceMergeRecordKey(mergedFaceId);
        var value = JsonSerializer.Serialize(record);
        var row = await db.ExtensionData.FirstOrDefaultAsync(item => item.ExtensionId == FaceMergeRecordOwner && item.Key == key, cancellationToken);
        if (row is null)
            db.ExtensionData.Add(new ExtensionData { ExtensionId = FaceMergeRecordOwner, Key = key, Value = value });
        else
        {
            row.Value = value;
            row.UpdatedAt = DateTime.UtcNow;
        }
    }

    // The records of the given merged faces that still describe their merge: a face merged again elsewhere since
    // its record was written is not described by it.
    private async Task<Dictionary<int, FaceMergeRecord>> LoadMergeRecordsAsync(IReadOnlyCollection<Face> mergedFaces, CancellationToken cancellationToken)
    {
        var keys = mergedFaces.Select(face => FaceMergeRecordKey(face.Id)).ToArray();
        var rows = await db.ExtensionData
            .AsNoTracking()
            .Where(item => item.ExtensionId == FaceMergeRecordOwner && keys.Contains(item.Key))
            .ToDictionaryAsync(item => item.Key, item => item.Value, cancellationToken);
        var records = new Dictionary<int, FaceMergeRecord>();
        foreach (var face in mergedFaces)
        {
            if (!rows.TryGetValue(FaceMergeRecordKey(face.Id), out var value))
                continue;
            try
            {
                if (JsonSerializer.Deserialize<FaceMergeRecord>(value) is { } record && record.TargetFaceId == face.MergedIntoFaceId)
                    records[face.Id] = record;
            }
            catch (JsonException)
            {
                // An unreadable record is the same as none: the merge cannot be undone.
            }
        }

        return records;
    }

    private IReadOnlyList<IFaceMergeUndoer> ActiveMergeUndoers()
        => serviceExchange?.GetAll<IFaceMergeUndoer>() ?? [];

    /// <summary>The faces merged directly into this face, and whether each merge can be undone.</summary>
    [HttpGet("{id:int}/merged-faces")]
    public async Task<ActionResult<IReadOnlyList<FaceMergedFaceDto>>> GetMergedFaces(int id, CancellationToken cancellationToken)
    {
        if (!await db.Faces.AnyAsync(face => face.Id == id, cancellationToken))
            return NotFound();

        // A merged face is part of its target, so the target's visibility is the one that counts.
        var mergedFaces = await db.Faces
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(face => face.MergedIntoFaceId == id)
            .OrderBy(face => face.Id)
            .ToListAsync(cancellationToken);
        if (mergedFaces.Count == 0)
            return Ok(Array.Empty<FaceMergedFaceDto>());

        var records = await LoadMergeRecordsAsync(mergedFaces, cancellationToken);
        var described = new Dictionary<int, FaceMergeDescription>();
        var unrecordedIds = mergedFaces.Select(face => face.Id).Where(faceId => !records.ContainsKey(faceId)).ToArray();
        if (unrecordedIds.Length > 0)
        {
            foreach (var undoer in ActiveMergeUndoers())
            {
                try
                {
                    foreach (var description in await undoer.DescribeAsync(unrecordedIds, cancellationToken))
                        described.TryAdd(description.MergedFaceId, description);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "A face provider could not describe the merges into face {FaceId}", id);
                }
            }
        }

        return Ok(mergedFaces
            .Select(face => records.TryGetValue(face.Id, out var record)
                ? new FaceMergedFaceDto(face.Id, face.Label, record.MergedAt, "Merged by a user", true)
                : described.TryGetValue(face.Id, out var description)
                    ? new FaceMergedFaceDto(face.Id, face.Label, description.MergedAt, description.Cause, true)
                    : new FaceMergedFaceDto(face.Id, face.Label, null, null, false))
            .ToArray());
    }

    /// <summary>
    /// Undoes the merge of this face into another: the face becomes a face of its own again with what it brought,
    /// and the face it was merged into keeps only its own. The face keeps the link it had when it was merged.
    /// </summary>
    [HttpPost("{id:int}/undo-merge")]
    [RequiresPermission(Permissions.FacesWrite)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite)]
    public async Task<ActionResult<FaceDto>> UndoMerge(int id, CancellationToken cancellationToken)
    {
        var face = await db.Faces.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (face is null)
            return NotFound();
        if (face.MergedIntoFaceId is not int targetFaceId)
            return ValidationProblem($"Face {id} is not merged into another face.");

        // The merged face is hidden, so what the user may change is judged by the face it is part of.
        var target = await db.Faces.AsNoTracking().FirstOrDefaultAsync(item => item.Id == targetFaceId, cancellationToken);
        if (target is null)
            return NotFound();
        if (target.MergedIntoFaceId is int furtherFaceId)
            return ValidationProblem($"Face {targetFaceId} was itself merged into face {furtherFaceId}. Undo that merge first.");

        string? providerError = null;
        var records = await LoadMergeRecordsAsync([face], cancellationToken);
        if (records.TryGetValue(id, out var record))
        {
            // Record the decision while the source is still hidden. A queued merge could pick it up as
            // soon as the transaction commits. If a provider fails, the merge is still available to undo.
            if (!string.IsNullOrWhiteSpace(face.PrimarySourceKey) && !string.IsNullOrWhiteSpace(target.PrimarySourceKey))
            {
                foreach (var undoer in ActiveMergeUndoers())
                    await undoer.KeepApartAsync(face.PrimarySourceKey, target.PrimarySourceKey, CancellationToken.None);
            }
            await UndoRecordedMergeAsync(id, targetFaceId, record, CancellationToken.None);
        }
        else
        {
            FaceMergeUndoOutcome? outcome = null;
            foreach (var undoer in ActiveMergeUndoers())
            {
                // A provider's undo is several steps; once begun it must not stop half-way because the client left.
                outcome = await undoer.TryUndoAsync(id, targetFaceId, CancellationToken.None);
                if (outcome.Handled)
                    break;
            }

            if (outcome is not { Handled: true })
                return ValidationProblem("Undo is currently unavailable for this merge.");
            db.ChangeTracker.Clear();
            if (!outcome.Succeeded)
            {
                // A provider can commit separation before a later step fails. Only refresh the
                // two faces if separation persisted, and still report the provider's error.
                providerError = outcome.Error ?? "The face provider could not undo this merge.";
                if (!await db.Faces.IgnoreQueryFilters().AnyAsync(f => f.Id == id && f.MergedIntoFaceId == null, CancellationToken.None))
                    return ValidationProblem(providerError);
            }
        }

        // The target's cover may have been cut from a detection that is the restored face's again.
        await ReleaseCoverIfSourceLeftAsync(targetFaceId);
        await InvalidateSuggestionAsync([id, targetFaceId], CancellationToken.None);
        if (providerError != null)
            return ValidationProblem(providerError);
        return Ok(await LoadFaceDtoAsync(id, CancellationToken.None));
    }

    private async Task UndoRecordedMergeAsync(int id, int targetFaceId, FaceMergeRecord record, CancellationToken cancellationToken)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

            var workingFace = await db.Faces.IgnoreQueryFilters().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
            var workingTarget = await db.Faces.IgnoreQueryFilters().FirstOrDefaultAsync(item => item.Id == targetFaceId, cancellationToken);
            if (workingFace is null || workingTarget is null || workingFace.MergedIntoFaceId != targetFaceId || workingTarget.MergedIntoFaceId.HasValue)
                throw new InvalidOperationException("A face changed merge state while the merge was being undone.");

            // Only copies still on the target are taken back. A copy that is gone was moved off the target since, or
            // written again by a later analysis: those appearances belong where they are now, so the merged face
            // does not get its own row for them back either, or the same appearance would be on two faces.
            var copies = await db.FaceAppearances
                .IgnoreQueryFilters()
                .Where(appearance => record.CopiedAppearanceIds.Contains(appearance.Id) && appearance.FaceId == targetFaceId)
                .ToListAsync(cancellationToken);
            var remainingCopyIds = copies.Select(appearance => appearance.Id).ToHashSet();
            var orphanedSourceIds = record.SourceAppearanceIds
                .Where((_, index) => index < record.CopiedAppearanceIds.Length && !remainingCopyIds.Contains(record.CopiedAppearanceIds[index]))
                .ToArray();
            if (orphanedSourceIds.Length > 0)
            {
                db.FaceAppearances.RemoveRange(await db.FaceAppearances
                    .IgnoreQueryFilters()
                    .Where(appearance => orphanedSourceIds.Contains(appearance.Id) && appearance.FaceId == id)
                    .ToListAsync(cancellationToken));
            }
            var ownAppearanceHosts = await db.FaceAppearances
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(appearance => appearance.FaceId == id)
                .Select(appearance => new { appearance.HostType, appearance.HostId })
                .ToListAsync(cancellationToken);
            var affectedHosts = copies
                .Select(appearance => (appearance.HostType, appearance.HostId))
                .Concat(ownAppearanceHosts.Select(host => (host.HostType, host.HostId)))
                .Distinct()
                .ToArray();
            db.FaceAppearances.RemoveRange(copies);
            workingFace.MergedIntoFaceId = null;

            // A target that had no link took over the merged face's. It gives it back unless it was changed since.
            var unlinkTarget = record.TargetGainedPerformerId is int gainedPerformerId && workingTarget.PerformerId == gainedPerformerId;
            if (unlinkTarget)
            {
                var targetHosts = await db.FaceAppearances
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(appearance => appearance.FaceId == targetFaceId)
                    .Select(appearance => new { appearance.HostType, appearance.HostId })
                    .ToListAsync(cancellationToken);
                affectedHosts = affectedHosts.Concat(targetHosts.Select(host => (host.HostType, host.HostId))).Distinct().ToArray();
                workingTarget.PerformerId = null;
            }

            var key = FaceMergeRecordKey(id);
            db.ExtensionData.RemoveRange(await db.ExtensionData
                .Where(item => item.ExtensionId == FaceMergeRecordOwner && item.Key == key)
                .ToListAsync(cancellationToken));
            await db.SaveChangesAsync(cancellationToken);

            await facePerformerPropagationService.ReconcileHostsUnscopedAsync(affectedHosts, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
    }

    [HttpPost("{id:int}/ignore")]
    [RequiresPermission(Permissions.FacesWrite)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite)]
    public async Task<ActionResult<FaceDto>> SetIgnored(int id, [FromBody] FaceIgnoreDto dto, CancellationToken cancellationToken)
    {
        var face = await db.Faces.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (face is null)
            return NotFound();

        face.Ignored = dto.Ignored;
        await db.SaveChangesAsync(cancellationToken);

        var updated = await db.Faces
            .AsNoTracking()
            .Include(item => item.Performer)
            .FirstAsync(item => item.Id == id, cancellationToken);

        return Ok(MapToDto(updated));
    }

    private async Task<IReadOnlyList<EmbeddingSearchResult>> NearestFacesAsync(int id, string? kindFamily, int candidateCount, CancellationToken cancellationToken)
    {
        Embedding? sourceEmbedding;
        using (db.SuppressEmbeddingReadAuthorizationFilter())
        {
            sourceEmbedding = await db.Embeddings
                .AsNoTracking()
                .Where(embedding =>
                    embedding.HostType == EmbeddingHostType.Face &&
                    embedding.HostId == id &&
                    embedding.Modality == EmbeddingModality.Face &&
                    (kindFamily == null || embedding.KindFamily == kindFamily))
                .OrderByDescending(embedding => embedding.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);

            if (sourceEmbedding is null)
                return [];

            return await embeddingService.KnnAsync(
                sourceEmbedding.Vector,
                candidateCount,
                new EmbeddingSearchOptions
                {
                    HostType = EmbeddingHostType.Face,
                    ExcludeHostId = id,
                    KindFamily = sourceEmbedding.KindFamily,
                    Modality = EmbeddingModality.Face,
                },
                cancellationToken);
        }
    }

    [HttpGet("{id:int}/similar")]
    public async Task<ActionResult<PaginatedResponse<FaceSimilarDto>>> GetSimilar(
        int id,
        [FromQuery] string? kindFamily,
        [FromQuery] string? q,
        [FromQuery] string? sort,
        [FromQuery] string? direction,
        [FromQuery] int? seed,
        [FromQuery] bool? linked = null,
        [FromQuery] string? path = null,
        [FromQuery] string? pathModifier = null,
        [FromQuery] bool? markedNotPerformer = null,
        [FromQuery] int page = 1,
        [FromQuery] int perPage = 18,
        [FromQuery] int k = 80,
        [FromQuery] bool? otherPerformer = null,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        perPage = Math.Clamp(perPage, 1, ListPaging.MaxPerPage);
        var candidateCount = Math.Clamp(k, 1, 250);
        var pathCriterion = BuildPathCriterion(path, pathModifier);
        if (pathCriterion is not null && !CanReadFiles)
            return Forbid();

        // Face similarity is a face-reading feature, so callers do not need broad access to the raw
        // embeddings API. Establish source-face visibility under the normal face filter first, then
        // bypass only the embedding permission filter while resolving and ranking internal vectors.
        var sourceFace = await db.Faces
            .AsNoTracking()
            .Where(face => face.Id == id && face.MergedIntoFaceId == null)
            .Select(face => new { face.PerformerId })
            .FirstOrDefaultAsync(cancellationToken);
        if (sourceFace is null)
            return Ok(new PaginatedResponse<FaceSimilarDto>(Array.Empty<FaceSimilarDto>(), 0, page, perPage));

        var similarFaceQuery = db.Faces
            .AsNoTracking()
            .Include(face => face.Performer)
            // Merged faces are absorbed into their target, so they must not appear as similar-face results.
            .Where(face => face.Id != id && face.MergedIntoFaceId == null);
        if (linked.HasValue)
            similarFaceQuery = linked.Value
                ? similarFaceQuery.Where(face => face.PerformerId != null)
                : similarFaceQuery.Where(face => face.PerformerId == null);
        if (otherPerformer.HasValue)
            similarFaceQuery = otherPerformer.Value
                ? similarFaceQuery.Where(f => f.PerformerId != null && f.PerformerId != sourceFace.PerformerId)
                : similarFaceQuery.Where(f => f.PerformerId == null || f.PerformerId == sourceFace.PerformerId);
        similarFaceQuery = await FaceQueryHelpers.ApplyAppearancePathCriterionAsync(db, similarFaceQuery, pathCriterion, cancellationToken);

        List<FaceProfileSearch.Match> matches;
        if (otherPerformer == true)
        {
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.ToLowerInvariant();
                similarFaceQuery = similarFaceQuery.Where(f => (f.Label != null && f.Label.ToLower().Contains(term))
                    || (f.Performer != null && f.Performer.Name.ToLower().Contains(term)));
            }
            if (markedNotPerformer.HasValue)
            {
                var reviewer = principalAccessor?.Current?.UserId;
                similarFaceQuery = similarFaceQuery.Where(f => db.FaceSuggestionDecisions.Any(d => d.FaceId == f.Id
                    && d.PerformerId == sourceFace.PerformerId && d.UserId == reviewer
                    && d.Decision == FaceSuggestionDecisionValues.Reject) == markedNotPerformer.Value);
            }
            matches = await FaceProfileSearch.SearchAsync(db, id, kindFamily, similarFaceQuery, candidateCount, cancellationToken);
        }
        else
        {
            var results = await NearestFacesAsync(id, kindFamily, candidateCount, cancellationToken);
            matches = results.Where(r => r.Embedding.HostId != id).OrderBy(r => r.Distance)
                .DistinctBy(r => r.Embedding.HostId).Take(candidateCount)
                .Select(r => new FaceProfileSearch.Match(r.Embedding.HostId, r.Distance, 0, 0)).ToList();
        }
        var faceIds = matches.Select(m => m.Id).ToArray();
        if (faceIds.Length == 0)
            return Ok(new PaginatedResponse<FaceSimilarDto>(Array.Empty<FaceSimilarDto>(), 0, page, perPage));
        var faces = await similarFaceQuery.Where(f => faceIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, cancellationToken);
        var computedCounts = await LoadComputedCountsAsync(faceIds, cancellationToken);
        var response = matches.Where(m => faces.ContainsKey(m.Id))
            .Select(m => MapToSimilarDto(faces[m.Id], computedCounts.GetValueOrDefault(m.Id), m.Distance) with
            {
                SourceSamples = m.SourceSamples > 0 ? m.SourceSamples : null,
                MatchSamples = m.MatchSamples > 0 ? m.MatchSamples : null
            }).ToList();

        if (!string.IsNullOrWhiteSpace(q))
        {
            response = response
                .Where(face =>
                    (!string.IsNullOrWhiteSpace(face.Label) && face.Label.Contains(q, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrWhiteSpace(face.PerformerName) && face.PerformerName.Contains(q, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        // The faces this user already turned down for the source face's performer. They are marked so a
        // review of the similar faces does not offer them for that performer again, and markedNotPerformer
        // filters on them before paging, so a review can hide them and keep each page for faces still to decide.
        var rejectedFaceIds = new HashSet<int>();
        if (sourceFace.PerformerId is int sourcePerformerId
            && principalAccessor?.Current?.UserId is int userId
            && response.Count > 0)
        {
            var candidateFaceIds = response.Select(item => item.Id).ToArray();
            rejectedFaceIds = (await db.FaceSuggestionDecisions
                .AsNoTracking()
                .Where(decision => candidateFaceIds.Contains(decision.FaceId)
                    && decision.PerformerId == sourcePerformerId
                    && decision.UserId == userId
                    && decision.Decision == FaceSuggestionDecisionValues.Reject)
                .Select(decision => decision.FaceId)
                .ToListAsync(cancellationToken))
                .ToHashSet();
        }
        if (markedNotPerformer.HasValue)
            response = response.Where(item => rejectedFaceIds.Contains(item.Id) == markedNotPerformer.Value).ToList();

        response = ApplySimilarSort(response, sort, direction, seed);
        var totalCount = response.Count;
        var pageItems = response
            .Skip((page - 1) * perPage)
            .Take(perPage)
            .ToList();
        var coverFallbacks = await LoadFaceCoverFallbackUrlsAsync(
            pageItems.Select(item => faces[item.Id]).ToArray(),
            cancellationToken);
        pageItems = pageItems
            .Select(item => item.CoverImageUrl is null
                ? item with { CoverImageUrl = coverFallbacks.GetValueOrDefault(item.Id) }
                : item)
            .Select(item => rejectedFaceIds.Contains(item.Id) ? item with { RejectedForSourcePerformer = true } : item)
            .ToList();

        return Ok(new PaginatedResponse<FaceSimilarDto>(pageItems, totalCount, page, perPage));
    }

    private async Task<IReadOnlyList<FaceHostFaceDto>> LoadHostFacesAsync(FaceAppearanceHostType hostType, int hostId, CancellationToken cancellationToken)
    {
        var appearances = await db.FaceAppearances
            .AsNoTracking()
            .Include(appearance => appearance.Face)
                .ThenInclude(face => face!.Performer)
            .Where(appearance => appearance.HostType == hostType && appearance.HostId == hostId && appearance.Face != null && appearance.Face.MergedIntoFaceId == null)
            .OrderByDescending(appearance => appearance.TopConfidence ?? 0)
            .ThenBy(appearance => appearance.FaceId)
            .ToListAsync(cancellationToken);

        var computedCounts = await LoadComputedCountsAsync(appearances.Select(appearance => appearance.FaceId).Distinct().ToArray(), cancellationToken);
        var suggestions = await LoadShownTopSuggestionsAsync(
            appearances.Select(a => a.Face!).Where(f => !f.Ignored && f.PerformerId == null).DistinctBy(f => f.Id).ToArray(),
            cancellationToken);
        return appearances
            .GroupBy(appearance => appearance.FaceId)
            .Select(group =>
            {
                var primaryAppearance = group
                    .OrderByDescending(appearance => appearance.TopConfidence ?? 0)
                    .ThenBy(appearance => appearance.Id)
                    .First();
                var face = primaryAppearance.Face!;
                var hasCounts = computedCounts.TryGetValue(face.Id, out var counts);
                return new FaceHostFaceDto(
                    face.Id,
                    face.Label,
                    face.PerformerId,
                    face.Performer?.Name,
                    face.CoverBlobId is null ? null : EntityImageUrls.Face(ControllerContext.HttpContext, face.Id, face.UpdatedAt),
                    hasCounts ? counts.AppearanceCount : face.AppearanceCount,
                    hasCounts ? counts.FrameSampleCount : face.FrameSampleCount,
                    hasCounts ? counts.VideoCount : face.VideoCount,
                    hasCounts ? counts.ImageCount : face.ImageCount,
                    MinOrNull(group.Select(appearance => appearance.FirstSeenAtSec)),
                    MaxOrNull(group.Select(appearance => appearance.LastSeenAtSec)),
                    MaxFloatOrNull(group.Select(appearance => appearance.TopConfidence)),
                    group.Count())
                {
                    SuggestedPerformerName = suggestions.GetValueOrDefault(face.Id)?.PerformerName,
                    PrimarySourceKey = face.PrimarySourceKey,
                };
            })
            .OrderByDescending(face => face.TopConfidence ?? 0)
            .ThenBy(face => face.Id)
            .ToList();

        static double? MinOrNull(IEnumerable<double?> values)
        {
            var resolved = values.Where(static value => value.HasValue).Select(static value => value!.Value).ToArray();
            return resolved.Length == 0 ? null : resolved.Min();
        }

        static double? MaxOrNull(IEnumerable<double?> values)
        {
            var resolved = values.Where(static value => value.HasValue).Select(static value => value!.Value).ToArray();
            return resolved.Length == 0 ? null : resolved.Max();
        }

        static float? MaxFloatOrNull(IEnumerable<float?> values)
        {
            var resolved = values.Where(static value => value.HasValue).Select(static value => value!.Value).ToArray();
            return resolved.Length == 0 ? null : resolved.Max();
        }
    }

    private async Task<List<FaceAppearanceDto>> LoadFaceAppearanceItemsAsync(int faceId, CancellationToken cancellationToken)
    {
        var appearances = await db.FaceAppearances
            .AsNoTracking()
            .Where(appearance => appearance.FaceId == faceId)
            .OrderBy(appearance => appearance.HostType)
            .ThenByDescending(appearance => appearance.LastSeenAtSec ?? appearance.FirstSeenAtSec ?? double.MinValue)
            .ThenByDescending(appearance => appearance.UpdatedAt)
            .ToListAsync(cancellationToken);

        if (appearances.Count == 0)
            return await BuildFallbackAppearanceItemsAsync(faceId, cancellationToken);

        Dictionary<int, string?> videoTitles = [];
        var videoIds = appearances
            .Where(appearance => appearance.HostType == FaceAppearanceHostType.Video)
            .Select(appearance => appearance.HostId)
            .Distinct()
            .ToArray();
        if (videoIds.Length > 0)
        {
            videoTitles = await LoadVideoDisplayTitlesAsync(videoIds, cancellationToken);
        }

        Dictionary<int, string?> imageTitles = [];
        var imageIds = appearances
            .Where(appearance => appearance.HostType == FaceAppearanceHostType.Image)
            .Select(appearance => appearance.HostId)
            .Distinct()
            .ToArray();
        if (imageIds.Length > 0)
        {
            imageTitles = await LoadImageDisplayTitlesAsync(imageIds, cancellationToken);
        }

        return appearances
            .GroupBy(appearance => new { appearance.HostType, appearance.HostId })
            .Select(group =>
            {
                var primaryAppearance = group
                    .OrderByDescending(appearance => appearance.TopConfidence ?? 0)
                    .ThenBy(appearance => appearance.Id)
                    .First();
                return new FaceAppearanceDto(
                    primaryAppearance.Id,
                    primaryAppearance.HostType == FaceAppearanceHostType.Video ? "video" : "image",
                    primaryAppearance.HostId,
                    ResolveAppearanceTitle(primaryAppearance, videoTitles, imageTitles),
                    ResolveAppearanceThumbnailUrl(primaryAppearance.HostType, primaryAppearance.HostId),
                    group.Sum(appearance => appearance.SampleCount),
                    group.Sum(appearance => appearance.RetainedSpatialSampleCount),
                    group.Sum(appearance => appearance.SegmentCount),
                    MinOrNull(group.Select(appearance => appearance.FirstSeenAtSec)),
                    MaxOrNull(group.Select(appearance => appearance.LastSeenAtSec)),
                    MaxFloatOrNull(group.Select(appearance => appearance.TopConfidence)));
            })
            .ToList();
    }

    private static List<FaceAppearanceDto> ApplyAppearanceSort(IEnumerable<FaceAppearanceDto> items, string? sort, string? direction, int? seed)
    {
        var normalized = (sort ?? string.Empty).Trim().ToLowerInvariant();
        var ascending = ResolveSortDirection(direction, normalized is "title" or "host_type");

        return normalized switch
        {
            "random" => OrderSeededRandom(items, item => item.AppearanceId, seed, ascending).ToList(),
            "title" => (ascending ? items.OrderBy(item => item.Title, NaturalStringComparer.Instance) : items.OrderByDescending(item => item.Title, NaturalStringComparer.Instance)).ThenBy(item => item.HostId).ToList(),
            "host_type" => OrderBy(items, item => item.HostType, ascending).ThenBy(item => item.Title, NaturalStringComparer.Instance).ToList(),
            "sample_count" => OrderBy(items, item => item.FrameSampleCount, ascending).ThenBy(item => item.Title, NaturalStringComparer.Instance).ToList(),
            "confidence" => OrderBy(items, item => item.TopConfidence ?? float.MinValue, ascending).ThenBy(item => item.Title, NaturalStringComparer.Instance).ToList(),
            "first_seen" => OrderBy(items, item => item.FirstSeenAtSec ?? double.MinValue, ascending).ThenBy(item => item.Title, NaturalStringComparer.Instance).ToList(),
            _ => OrderBy(items, item => item.LastSeenAtSec ?? item.FirstSeenAtSec ?? double.MinValue, ascending).ThenBy(item => item.Title, NaturalStringComparer.Instance).ToList(),
        };
    }

    private static List<FaceSimilarDto> ApplySimilarSort(IEnumerable<FaceSimilarDto> items, string? sort, string? direction, int? seed)
    {
        var normalized = (sort ?? string.Empty).Trim().ToLowerInvariant();
        var ascending = ResolveSortDirection(direction, normalized is "" or "distance" or "label");

        return normalized switch
        {
            "random" => OrderSeededRandom(items, item => item.Id, seed, ascending).ToList(),
            "label" => OrderBy(items, item => item.Label ?? item.PerformerName ?? string.Empty, ascending).ThenBy(item => item.Id).ToList(),
            "updated_at" => OrderBy(items, item => item.UpdatedAt, ascending).ThenBy(item => item.Id).ToList(),
            "appearance_count" => OrderBy(items, item => item.AppearanceCount, ascending).ThenBy(item => item.Distance).ToList(),
            "video_count" => OrderBy(items, item => item.VideoCount, ascending).ThenBy(item => item.Distance).ToList(),
            "image_count" => OrderBy(items, item => item.ImageCount, ascending).ThenBy(item => item.Distance).ToList(),
            _ => OrderBy(items, item => item.Distance, ascending).ThenBy(item => item.Id).ToList(),
        };
    }

    private static IOrderedEnumerable<TItem> OrderBy<TItem, TKey>(IEnumerable<TItem> items, Func<TItem, TKey> keySelector, bool ascending)
        where TKey : IComparable<TKey>
        => ascending ? items.OrderBy(keySelector) : items.OrderByDescending(keySelector);

    private static IOrderedEnumerable<TItem> OrderSeededRandom<TItem>(IEnumerable<TItem> items, Func<TItem, int> idSelector, int? seed, bool ascending)
    {
        var normalizedSeed = Math.Abs((long)(seed ?? 1));
        if (normalizedSeed == 0) normalizedSeed = 1;
        long Primary(TItem item) => ((long)idSelector(item) * 17L + normalizedSeed * 31L) % 13L;
        long Secondary(TItem item) => ((long)idSelector(item) * 101L + normalizedSeed * 131L) % 97L;
        long Tertiary(TItem item) => ((long)idSelector(item) * 1103515245L + normalizedSeed * 12345L) % 2147483647L;

        return ascending
            ? items.OrderBy(Primary).ThenBy(Secondary).ThenBy(Tertiary).ThenBy(idSelector)
            : items.OrderByDescending(Primary).ThenByDescending(Secondary).ThenByDescending(Tertiary).ThenByDescending(idSelector);
    }

    private static bool ResolveSortDirection(string? direction, bool defaultAscending)
        => string.Equals(direction, "asc", StringComparison.OrdinalIgnoreCase)
            || (!string.Equals(direction, "desc", StringComparison.OrdinalIgnoreCase) && defaultAscending);

    private async Task<IReadOnlyList<FaceDto>> LoadReviewFacesForHostAsync(FaceAppearanceHostType hostType, int hostId, int take, CancellationToken cancellationToken)
    {
        var faceIds = await db.FaceAppearances
            .AsNoTracking()
            .Where(appearance => appearance.HostType == hostType && appearance.HostId == hostId)
            .Select(appearance => appearance.FaceId)
            .Distinct()
            .ToArrayAsync(cancellationToken);
        if (faceIds.Length == 0)
            return [];

        var candidateTake = Math.Clamp(take * 4, take, 100);
        var faces = await db.Faces
            .AsNoTracking()
            .Include(face => face.Performer)
            .Where(face => faceIds.Contains(face.Id) && face.PerformerId == null && face.MergedIntoFaceId == null && !face.Ignored)
            .OrderByDescending(face => face.AppearanceCount)
            .ThenByDescending(face => face.FrameSampleCount)
            .ThenBy(face => face.Id)
            .Take(candidateTake)
            .ToListAsync(cancellationToken);
        if (faces.Count == 0)
            return [];

        var computedCounts = await LoadComputedCountsAsync(faces.Select(face => face.Id).ToArray(), cancellationToken);
        var topSuggestions = await BuildTopSuggestionsAsync(faces, cancellationToken);
        var coverFallbacks = await LoadFaceCoverFallbackUrlsAsync(faces, cancellationToken);
        return faces
            .Where(face => topSuggestions.ContainsKey(face.Id))
            .OrderByDescending(face => topSuggestions[face.Id].Confidence)
            .ThenByDescending(face => face.AppearanceCount)
            .Take(take)
            .Select(face => MapToDto(face, computedCounts.GetValueOrDefault(face.Id), topSuggestions.GetValueOrDefault(face.Id), coverFallbackUrl: coverFallbacks.GetValueOrDefault(face.Id)))
            .ToList();
    }

    private async Task<bool> DeleteFaceAsync(
        int id,
        CancellationToken cancellationToken,
        ICollection<ClearedFaceRunEvidence>? clearedEvidence = null,
        ISet<(FaceAppearanceHostType HostType, int HostId)>? propagationHosts = null)
    {
        var face = await db.Faces.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (face is null)
            return false;

        var mergedFaces = await db.Faces
            .Where(item => item.MergedIntoFaceId == id)
            .ToListAsync(cancellationToken);
        var detections = await db.Detections
            .Where(detection => detection.RefId == id && detection.RefKind != null && detection.RefKind.ToLower() == "face")
            .ToListAsync(cancellationToken);
        var appearances = await db.FaceAppearances
            .IgnoreQueryFilters()
            .Where(appearance => appearance.FaceId == id)
            .ToListAsync(cancellationToken);
        if (propagationHosts is not null)
        {
            foreach (var appearance in appearances)
                propagationHosts.Add((appearance.HostType, appearance.HostId));

            var mergedFaceIds = mergedFaces.Select(item => item.Id).ToArray();
            if (mergedFaceIds.Length > 0)
            {
                var restoredHosts = await db.FaceAppearances
                    .AsNoTracking()
                    .IgnoreQueryFilters()
                    .Where(appearance => mergedFaceIds.Contains(appearance.FaceId))
                    .Select(appearance => new { appearance.HostType, appearance.HostId })
                    .Distinct()
                    .ToListAsync(cancellationToken);
                foreach (var host in restoredHosts)
                    propagationHosts.Add((host.HostType, host.HostId));
            }
        }
        var embeddings = await db.Embeddings
            .Where(embedding => embedding.HostType == EmbeddingHostType.Face && embedding.HostId == id)
            .ToListAsync(cancellationToken);
        var segments = await db.Segments
            .Where(segment => segment.RefId == id && segment.Kind != null && segment.Kind.ToLower() == "face")
            .ToListAsync(cancellationToken);
        var coverBlobId = face.CoverBlobId;

        foreach (var participant in ActiveLifecycleParticipants())
        {
            await participant.OnDeletingAsync(face, cancellationToken);
        }

        foreach (var mergedFace in mergedFaces)
        {
            mergedFace.MergedIntoFaceId = face.MergedIntoFaceId;
        }

        if (clearedEvidence is not null)
        {
            // Capture the (host, model-key) of the face detections AND embeddings being removed so that, once a
            // host has no faces left, the matching face models can be pruned from its AI run records. The keys
            // are the categories the AI server reported the work under (e.g. "face_detections"/"face_embeddings").
            // Embeddings are hosted on the Face, so report them against the asset hosts the face was detected on.
            var faceModelKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var detection in detections)
            {
                if (TryReadModelKey(detection.Extra, out var detectionKey))
                    faceModelKeys.Add(detectionKey);
            }

            foreach (var embedding in embeddings)
            {
                if (TryReadModelKey(embedding.Meta, out var embeddingKey))
                    faceModelKeys.Add(embeddingKey);
            }

            if (faceModelKeys.Count > 0)
            {
                foreach (var host in detections.Select(detection => (detection.HostType, detection.HostId)).Distinct())
                {
                    foreach (var modelKey in faceModelKeys)
                        clearedEvidence.Add(new ClearedFaceRunEvidence(host.HostType, host.HostId, modelKey));
                }
            }
        }

        if (detections.Count > 0)
            db.Detections.RemoveRange(detections);

        if (appearances.Count > 0)
            db.FaceAppearances.RemoveRange(appearances);

        if (embeddings.Count > 0)
            db.Embeddings.RemoveRange(embeddings);

        if (segments.Count > 0)
            db.Segments.RemoveRange(segments);

        db.Faces.Remove(face);

        if (!string.IsNullOrWhiteSpace(coverBlobId))
        {
            try
            {
                await blobService.DeleteBlobAsync(coverBlobId, cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to delete face cover blob {BlobId} after deleting face {FaceId}.", coverBlobId, id);
            }
        }

        return true;
    }

    // (host, model) of a removed face detection, recorded during deletion so its run evidence can be
    // pruned once the host has no faces left.
    private readonly record struct ClearedFaceRunEvidence(DetectionHostType HostType, int HostId, string ModelKey);

    // After a host's faces are deleted, notify lifecycle participants that the host's face run evidence was
    // cleared — but only when no faces remain on the host. A host that genuinely has no faces never reaches
    // here (it never had detections to delete), so it is never needlessly reported. Participants that record
    // run/processing history (e.g. an AI extension) prune their own evidence for the reported model keys so a
    // re-run redoes the work; the host stays agnostic of any extension's run/source layout.
    private async Task NotifyHostFacesClearedAsync(IReadOnlyCollection<ClearedFaceRunEvidence> cleared, CancellationToken cancellationToken)
    {
        var participants = ActiveLifecycleParticipants();
        if (cleared.Count == 0 || participants.Count == 0)
            return;

        foreach (var hostGroup in cleared.GroupBy(item => (item.HostType, item.HostId)))
        {
            var (hostType, hostId) = hostGroup.Key;

            var stillHasFaces = await db.Detections.AnyAsync(
                detection => detection.HostType == hostType
                    && detection.HostId == hostId
                    && detection.RefKind != null
                    && detection.RefKind.ToLower() == "face",
                cancellationToken);
            if (stillHasFaces)
                continue;

            var modelKeys = hostGroup
                .Select(item => item.ModelKey)
                .Where(key => !string.IsNullOrWhiteSpace(key))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (modelKeys.Count == 0)
                continue;

            var evidence = new FaceRunEvidenceCleared(hostType, hostId, modelKeys);
            foreach (var participant in participants)
                await participant.OnHostFacesClearedAsync(evidence, cancellationToken);
        }
    }

    private static bool TryReadModelKey(JsonDocument? document, out string modelKey)
    {
        modelKey = string.Empty;
        if (document is null || document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("modelKey", out var element))
            return false;

        var raw = element.GetString();
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        modelKey = raw.Trim();
        return true;
    }

    private static int? ResolveLocalPerformerId(FaceSuggestionDto suggestion)
        => suggestion.LocalPerformerId ?? (suggestion.PerformerId > 0 ? suggestion.PerformerId : null);

    // Reads the materialized top suggestion straight off the Face row. Linked faces never surface a
    // suggestion; an unmaterialized face (no stored top yet) returns null until the background
    // materializer computes it.
    private static FaceTopSuggestionDto? MapStoredTopSuggestion(Face face)
    {
        if (face.PerformerId.HasValue || face.TopSuggestionPerformerId is not int performerId)
            return null;

        return new FaceTopSuggestionDto(
            performerId,
            face.TopSuggestionPerformerName ?? string.Empty,
            face.TopSuggestionCoverImageUrl,
            face.TopSuggestionConfidence ?? 0f,
            face.TopSuggestionLocalPerformerId,
            face.TopSuggestionExternalUrl,
            face.TopSuggestionLocalPerformerHasImage,
            face.TopSuggestionLocalPerformerIsLocalOnly);
    }

    /// <summary>
    /// Applies the current user's suggestion decisions to the materialized <c>Face.TopSuggestion*</c>
    /// projection. The stored value is the <em>global</em> top suggestion — a single shared projection
    /// cannot encode per-user reject decisions — so a face whose cached top this user already rejected
    /// would keep showing that performer on the faces list even though the detail/suggestions endpoints
    /// have long moved on to the next-best match. For those faces (rare: a decision is a deliberate
    /// per-face action) the suggestion is recomputed through the very same path the detail endpoints
    /// use, so both views agree and a rejection sticks no matter how often the projection is refreshed.
    /// Returns overrides keyed by face id; a present-but-null value means the face has no suggestion
    /// left once the user's decisions are applied.
    /// </summary>
    private async Task<Dictionary<int, FaceTopSuggestionDto?>> ResolveDecidedTopSuggestionsAsync(
        IReadOnlyCollection<Face> faces,
        CancellationToken cancellationToken)
    {
        var materialized = faces
            .Where(face => !face.PerformerId.HasValue && face.TopSuggestionPerformerId.HasValue)
            .ToArray();
        if (materialized.Length == 0)
            return [];

        var blockedByFaceId = await LoadBlockedSuggestionIdsAsync(materialized.Select(face => face.Id).ToArray(), cancellationToken);
        if (blockedByFaceId.Count == 0)
            return [];

        var decidedFaceIds = materialized
            .Where(face => blockedByFaceId.TryGetValue(face.Id, out var blockedPerformerIds)
                && blockedPerformerIds.Contains(face.TopSuggestionPerformerId!.Value))
            .Select(face => face.Id)
            .ToArray();
        if (decidedFaceIds.Length == 0)
            return [];

        var rankedSuggestionsByFaceId = await BuildRankedSuggestionsByFaceAsync(
            decidedFaceIds,
            blockedByFaceId,
            TopSuggestionCandidateCount,
            cancellationToken,
            includeReferenceMatches: true);

        var overrides = new Dictionary<int, FaceTopSuggestionDto?>(decidedFaceIds.Length);
        foreach (var faceId in decidedFaceIds)
        {
            var top = rankedSuggestionsByFaceId.TryGetValue(faceId, out var suggestions)
                ? FaceTopSuggestionService.Shown(suggestions.FirstOrDefault())
                : null;
            overrides[faceId] = top is null ? null : MapTopSuggestion(top);
        }

        return overrides;
    }

    /// <summary>The top suggestion to show the current user for each face that has one.</summary>
    private async Task<Dictionary<int, FaceTopSuggestionDto>> LoadShownTopSuggestionsAsync(
        IReadOnlyCollection<Face> faces,
        CancellationToken cancellationToken)
    {
        var decided = await ResolveDecidedTopSuggestionsAsync(faces, cancellationToken);
        var shown = new Dictionary<int, FaceTopSuggestionDto>(faces.Count);
        foreach (var face in faces)
        {
            if ((decided.TryGetValue(face.Id, out var replacement) ? replacement : MapStoredTopSuggestion(face)) is { } suggestion)
                shown[face.Id] = suggestion;
        }

        await RemoveHiddenPerformersAsync(shown, cancellationToken);
        return shown;
    }

    private async Task RemoveHiddenPerformersAsync(Dictionary<int, FaceTopSuggestionDto> suggestions, CancellationToken cancellationToken)
    {
        var hidden = await LoadHiddenPerformerIdsAsync(suggestions.Values.Select(item => item.LocalPerformerId), cancellationToken);
        foreach (var (faceId, suggestion) in suggestions)
        {
            if (suggestion.LocalPerformerId is int local && hidden.Contains(local))
                suggestions.Remove(faceId);
        }
    }

    /// <summary>The given local performers that the current user cannot read.</summary>
    private async Task<HashSet<int>> LoadHiddenPerformerIdsAsync(IEnumerable<int?> localPerformerIds, CancellationToken cancellationToken)
    {
        if (!FaceTopSuggestionService.NeedsPerformerCheck(principalAccessor?.Current))
            return [];

        var ids = localPerformerIds.OfType<int>().ToHashSet();
        if (ids.Count > 0)
            ids.ExceptWith(await db.Performers.Where(p => ids.Contains(p.Id)).Select(p => p.Id).ToListAsync(cancellationToken));
        return ids;
    }

    private async Task SaveLinkedBatchAsync(int[] ids, IReadOnlyDictionary<int, Face> faces, CancellationToken ct)
    {
        foreach (var face in ids.Select(id => faces[id]).Where(f => f.PerformerId.HasValue))
            FaceTopSuggestionService.ClearProjection(face, DateTime.UtcNow);
        await db.SaveChangesAsync(ct);
        await PublishFacesLinkedAsync(ids);
        foreach (var id in ids)
            await InvalidateSuggestionForLinkChangeAsync(id, CancellationToken.None);
    }

    // For a link a provider may have made in its own store: announces it only when the face ended up linked to
    // someone other than before, so a decision that left the link alone does not start the providers' work again.
    private async Task PublishFacesLinkedIfChangedAsync(int faceId, int? previousPerformerId)
    {
        try
        {
            var performerId = await db.Faces
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(face => face.Id == faceId)
                .Select(face => face.PerformerId)
                .FirstOrDefaultAsync(CancellationToken.None);
            if (performerId is null || performerId == previousPerformerId)
                return;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read the link of face {FaceId} to tell face providers about it", faceId);
            return;
        }

        await PublishFacesLinkedAsync([faceId]);
    }

    // Tells face providers which performers just gained linked faces, one event per performer. A provider can
    // then fold the newly linked faces into the performer's existing ones, so linking a batch of similar faces
    // leaves the performer with one face rather than one per linked face. Reads the links back after saving,
    // so it reports what was actually linked, including links a provider made while handling a decision.
    //
    // The links are already saved when this runs, so it never fails the request: a client that disconnects or a
    // failed read only costs the providers this notification, and is logged.
    private async Task PublishFacesLinkedAsync(IReadOnlyCollection<int> faceIds)
    {
        if (eventBus is null || faceIds.Count == 0)
            return;

        try
        {
            var ids = faceIds.Distinct().ToArray();
            var links = await db.Faces
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(face => ids.Contains(face.Id) && face.PerformerId != null && face.MergedIntoFaceId == null)
                .Select(face => new { face.Id, PerformerId = face.PerformerId!.Value })
                .ToListAsync(CancellationToken.None);
            foreach (var performer in links.GroupBy(link => link.PerformerId))
            {
                eventBus.Publish(new EntityEvent(
                    EventType.PerformerFacesLinked,
                    "performer",
                    performer.Key,
                    new Dictionary<string, object?> { ["faceIds"] = performer.Select(link => link.Id).ToArray() }));
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not tell face providers about {Count} newly linked faces", faceIds.Count);
        }
    }

    private Task InvalidateSuggestionForLinkChangeAsync(int faceId, CancellationToken cancellationToken)
        => suggestionMaintenance?.InvalidateForLinkChangeAsync(faceId, cancellationToken) ?? Task.CompletedTask;

    /// <summary>
    /// The face page ranks afresh while the faces list shows the stored top suggestion, which is only
    /// recomputed on demand. When the two disagree, the stored one is recomputed the way the materializer does,
    /// so the card shows what the page shows. A stored match this user rejected is already hidden from them,
    /// so that difference alone recomputes nothing.
    /// </summary>
    private async Task SyncStoredTopSuggestionAsync(Face face, FaceSuggestionDto? current, CancellationToken cancellationToken)
    {
        if (suggestionMaintenance is not FaceTopSuggestionService service || face.TopSuggestionComputedAt is null)
            return;
        current = FaceTopSuggestionService.Shown(current);
        var stored = face.TopSuggestionPerformerId;
        if (stored == current?.PerformerId
            && (current is null || MathF.Abs((face.TopSuggestionConfidence ?? 0) - current.Confidence) < 1f))
            return;
        if (stored is int storedPerformerId && principalAccessor?.Current?.UserId is int userId
            && await db.FaceSuggestionDecisions.AsNoTracking().AnyAsync(decision => decision.FaceId == face.Id
                && decision.PerformerId == storedPerformerId && decision.UserId == userId
                && decision.Decision == FaceSuggestionDecisionValues.Reject, cancellationToken))
            return;
        await service.MaterializeAsync([face.Id], cancellationToken);
    }

    private Task InvalidateSuggestionAsync(IReadOnlyCollection<int> faceIds, CancellationToken cancellationToken)
        => suggestionMaintenance?.InvalidateAsync(faceIds, cancellationToken) ?? Task.CompletedTask;

    private async Task<Dictionary<int, FaceTopSuggestionDto>> BuildTopSuggestionsAsync(IReadOnlyCollection<Face> faces, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var activeSuggesters = ActiveSuggesters();
        if (activeSuggesters.Count == 0)
        {
            return [];
        }

        var eligibleFaceIds = faces
            .Where(face => !face.PerformerId.HasValue)
            .Select(face => face.Id)
            .ToArray();
        if (eligibleFaceIds.Length == 0)
        {
            return [];
        }

        var blockedByFaceId = await LoadBlockedSuggestionIdsAsync(eligibleFaceIds, cancellationToken);
        logger.LogDebug("BuildTopSuggestions.LoadBlocked: {Ms}ms", sw.ElapsedMilliseconds);
        sw.Restart();

        var rankedSuggestionsByFaceId = await BuildRankedSuggestionsByFaceAsync(
            eligibleFaceIds,
            blockedByFaceId,
            TopSuggestionCandidateCount,
            cancellationToken,
            includeReferenceMatches: true);
        logger.LogDebug("BuildTopSuggestions.BuildRanked: {Ms}ms (eligibleFaces={Count})", sw.ElapsedMilliseconds, eligibleFaceIds.Length);

        var topSuggestions = new Dictionary<int, FaceTopSuggestionDto>(rankedSuggestionsByFaceId.Count);
        foreach (var (faceId, suggestions) in rankedSuggestionsByFaceId)
        {
            var top = FaceTopSuggestionService.Shown(suggestions.FirstOrDefault());
            if (top is not null)
            {
                topSuggestions[faceId] = MapTopSuggestion(top);
            }
        }

        await RemoveHiddenPerformersAsync(topSuggestions, cancellationToken);
        return topSuggestions;
    }

    private async Task<Dictionary<int, IReadOnlyList<FaceSuggestionDto>>> BuildRankedSuggestionsByFaceAsync(
        IReadOnlyCollection<int> faceIds,
        IReadOnlyDictionary<int, HashSet<int>> blockedByFaceId,
        int maxResults,
        CancellationToken cancellationToken,
        bool includeReferenceMatches = true)
    {
        maxResults = Math.Clamp(maxResults, 1, 20);
        var distinctFaceIds = faceIds.Where(static faceId => faceId > 0).Distinct().ToArray();
        if (distinctFaceIds.Length == 0)
        {
            return [];
        }

        var activeSuggesters = ActiveSuggesters();
        if (activeSuggesters.Count == 0)
        {
            return [];
        }

        var suggestionOptions = new FaceSuggestionOptions(IncludeReferenceMatches: includeReferenceMatches);
        var suggestionsByFaceId = new Dictionary<int, List<FaceSuggestionDto>>();
        foreach (var suggester in activeSuggesters)
        {
            var suggesterSw = Stopwatch.StartNew();
            var batch = await suggester.SuggestForBatchAsync(distinctFaceIds, maxResults, suggestionOptions, cancellationToken);
            logger.LogDebug("Suggester {Name}.SuggestForBatch: {Ms}ms (results={Count})", suggester.GetType().Name, suggesterSw.ElapsedMilliseconds, batch.Count);
            foreach (var (faceId, suggestions) in batch)
            {
                if (!suggestionsByFaceId.TryGetValue(faceId, out var faceSuggestions))
                {
                    faceSuggestions = [];
                    suggestionsByFaceId[faceId] = faceSuggestions;
                }

                faceSuggestions.AddRange(suggestions);
            }
        }

        return suggestionsByFaceId.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<FaceSuggestionDto>)pair.Value
                .Where(item => !blockedByFaceId.TryGetValue(pair.Key, out var blockedPerformerIds) || !blockedPerformerIds.Contains(item.PerformerId))
                .GroupBy(item => item.PerformerId)
                .Select(group => group
                    .OrderByDescending(item => item.Confidence)
                    .ThenByDescending(item => item.Evidence.Count)
                    .ThenBy(item => item.PerformerName)
                    .First())
                .OrderByDescending(item => item.Confidence)
                .ThenBy(item => item.PerformerName)
                .Take(maxResults)
                .ToList());
    }

    private async Task<IReadOnlyList<FaceSuggestionDto>> BuildRankedSuggestionsAsync(
        int faceId,
        int maxResults,
        CancellationToken cancellationToken,
        bool includeReferenceMatches = true)
    {
        var blockedByFaceId = await LoadBlockedSuggestionIdsAsync(new[] { faceId }, cancellationToken);
        blockedByFaceId.TryGetValue(faceId, out var blockedIds);
        return await BuildRankedSuggestionsAsync(faceId, blockedIds, maxResults, cancellationToken, includeReferenceMatches);
    }

    private async Task<IReadOnlyList<FaceSuggestionDto>> BuildRankedSuggestionsAsync(
        int faceId,
        IReadOnlySet<int>? blockedPerformerIds,
        int maxResults,
        CancellationToken cancellationToken,
        bool includeReferenceMatches = true)
    {
        maxResults = Math.Clamp(maxResults, 1, 20);

        var activeSuggesters = ActiveSuggesters();
        if (activeSuggesters.Count == 0)
        {
            return [];
        }

        var suggestionOptions = new FaceSuggestionOptions(IncludeReferenceMatches: includeReferenceMatches);
        var suggestions = await Task.WhenAll(activeSuggesters.Select(suggester => suggester.SuggestForAsync(faceId, maxResults, suggestionOptions, cancellationToken)));
        return suggestions
            .SelectMany(items => items)
            .Where(item => blockedPerformerIds is null || !blockedPerformerIds.Contains(item.PerformerId))
            .GroupBy(item => item.PerformerId)
            .Select(group => group
                .OrderByDescending(item => item.Confidence)
                .ThenByDescending(item => item.Evidence.Count)
                .ThenBy(item => item.PerformerName)
                .First())
            .OrderByDescending(item => item.Confidence)
            .ThenBy(item => item.PerformerName)
            .Take(maxResults)
            .ToList();
    }

    private async Task<Dictionary<int, HashSet<int>>> LoadBlockedSuggestionIdsAsync(IReadOnlyCollection<int> faceIds, CancellationToken cancellationToken)
    {
        if (faceIds.Count == 0 || principalAccessor?.Current?.UserId is not int userId)
        {
            return [];
        }

        var blockedRows = await db.FaceSuggestionDecisions
            .AsNoTracking()
            .Where(decision => faceIds.Contains(decision.FaceId) && decision.UserId == userId)
            .Select(decision => new { decision.FaceId, decision.PerformerId })
            .ToListAsync(cancellationToken);

        return blockedRows
            .GroupBy(item => item.FaceId)
            .ToDictionary(group => group.Key, group => group.Select(item => item.PerformerId).ToHashSet());
    }

    private static FaceTopSuggestionDto MapTopSuggestion(FaceSuggestionDto suggestion) => new(
        suggestion.PerformerId,
        suggestion.PerformerName,
        suggestion.CoverImageUrl,
        suggestion.Confidence,
        suggestion.LocalPerformerId ?? (suggestion.PerformerId > 0 ? suggestion.PerformerId : null),
        suggestion.ExternalUrl,
        suggestion.LocalPerformerHasImage,
        suggestion.LocalPerformerIsLocalOnly);

    private async Task TrySetLocalPerformerImageFromFaceAsync(
        Face face,
        Performer performer,
        bool setPerformerImage,
        CancellationToken cancellationToken)
    {
        if (!setPerformerImage
            || !string.IsNullOrWhiteSpace(performer.ImageBlobId)
            || !string.IsNullOrWhiteSpace(performer.ImageOverrideBlobId)
            || performer.RemoteIds.Count > 0)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(face.CoverBlobId))
        {
            var blob = await blobService.GetBlobAsync(face.CoverBlobId, cancellationToken);
            if (blob is null)
                return;

            await using var stream = blob.Value.Stream;
            performer.ImageBlobId = await blobService.StoreBlobAsync(stream, blob.Value.ContentType, cancellationToken);
            return;
        }

        if (thumbnailService is null)
            return;

        var faceId = (long)face.Id;
        var detections = await db.Detections
            .AsNoTracking()
            .Where(detection => detection.RefId == faceId
                && detection.RefKind != null
                && detection.RefKind.ToLower() == "face"
                && detection.W > 0
                && detection.H > 0)
            .ToListAsync(cancellationToken);
        var plausible = detections.Where(detection =>
        {
            var aspect = detection.H == 0 ? 0f : detection.W / detection.H;
            if (aspect < 0.45f || aspect > 1.8f)
                return false;
            if (detection.FrameWidth <= 0 || detection.FrameHeight <= 0)
                return true;
            return (detection.W * detection.H) / (float)(detection.FrameWidth * detection.FrameHeight) >= 0.005f;
        }).ToList();
        var candidates = plausible.Count > 0 ? plausible : detections;
        var orderedCandidates = candidates
            .OrderByDescending(detection => ReadDetectionRoleIsBest(detection.Extra) ? 1 : 0)
            .ThenByDescending(detection => ReadDetectionCoverQualityScore(detection.Extra))
            .ThenByDescending(detection => detection.Score)
            .ThenBy(detection => detection.Id)
            .ToList();
        // A video candidate may have to make its frame, which can take a while, so only the best few are tried
        // and a video whose frame could not be made (file offline, undecodable) is not tried again.
        const int MaxVideoFrameAttempts = 3;
        var videoFrameAttempts = 0;
        var videosWithoutFrames = new HashSet<int>();
        foreach (var candidate in orderedCandidates)
        {
            Stream? sourceStream = null;
            if (candidate.HostType == DetectionHostType.Image)
                sourceStream = (await thumbnailService.GetImageStreamAsync(candidate.HostId, cancellationToken))?.stream;
            else if (candidate.HostType == DetectionHostType.Video
                && videoFrameAttempts < MaxVideoFrameAttempts
                && !videosWithoutFrames.Contains(candidate.HostId))
            {
                videoFrameAttempts++;
                // Only the detection's own frame: the image is kept, so a stand-in from another moment would stay wrong.
                sourceStream = await DetectionFrame.OpenAsync(db, thumbnailService, candidate, cancellationToken);
                if (sourceStream is null)
                    videosWithoutFrames.Add(candidate.HostId);
            }
            if (sourceStream is null)
                continue;

            await using (sourceStream)
            await using (var crop = await DetectionCropRenderer.RenderAsync(candidate, sourceStream, cancellationToken: cancellationToken))
            {
                if (crop is null)
                    continue;
                performer.ImageBlobId = await blobService.StoreBlobAsync(crop, "image/jpeg", cancellationToken);
                return;
            }
        }
    }

    private FaceDto MapToDto(Face face, FaceComputedCounts? computedCounts = null, FaceTopSuggestionDto? topSuggestion = null, IReadOnlyList<FieldProvenanceDto>? fieldProvenance = null, (int Index, int Count)? performerFaceOrdinal = null, string? coverFallbackUrl = null) => new(
        face.Id,
        face.Label,
        face.PerformerId,
        face.Performer?.Name,
        face.CoverBlobId is null
            ? coverFallbackUrl
            : EntityImageUrls.Face(ControllerContext.HttpContext, face.Id, face.UpdatedAt),
        face.Ignored,
        face.MergedIntoFaceId,
        computedCounts?.DetectionCount ?? face.DetectionCount,
        computedCounts?.VideoCount ?? face.VideoCount,
        computedCounts?.ImageCount ?? face.ImageCount,
        face.PrimarySourceKey,
        face.CreatedAt,
        face.UpdatedAt,
        computedCounts?.AppearanceCount ?? face.AppearanceCount,
        computedCounts?.FrameSampleCount ?? face.FrameSampleCount,
        topSuggestion,
        fieldProvenance?.ToList(),
        performerFaceOrdinal?.Index ?? 0,
        performerFaceOrdinal?.Count ?? 0);

    /// <summary>
    /// For the linked faces in <paramref name="faces"/>, returns each face id's 1-based position among
    /// all non-merged faces of the same performer (ordered by face id) plus that performer's total face
    /// count. Used to disambiguate "&lt;performer&gt; 1/2/3…" in lists.
    /// </summary>
    private async Task<Dictionary<int, (int Index, int Count)>> LoadPerformerFaceOrdinalsAsync(IEnumerable<Face> faces, CancellationToken cancellationToken)
    {
        var performerIds = faces
            .Where(face => face.PerformerId.HasValue)
            .Select(face => face.PerformerId!.Value)
            .Distinct()
            .ToArray();
        if (performerIds.Length == 0)
            return [];

        var rows = await db.Faces
            .AsNoTracking()
            .Where(face => face.PerformerId != null && performerIds.Contains(face.PerformerId.Value) && face.MergedIntoFaceId == null)
            .Select(face => new { face.Id, PerformerId = face.PerformerId!.Value })
            .ToListAsync(cancellationToken);

        var ordinals = new Dictionary<int, (int Index, int Count)>();
        foreach (var group in rows.GroupBy(row => row.PerformerId))
        {
            var orderedIds = group.Select(row => row.Id).OrderBy(id => id).ToList();
            for (var index = 0; index < orderedIds.Count; index++)
                ordinals[orderedIds[index]] = (index + 1, orderedIds.Count);
        }

        return ordinals;
    }

    private async Task<IReadOnlyList<FieldProvenanceDto>?> LoadFaceFieldProvenanceAsync(int faceId, CancellationToken cancellationToken)
        => fieldProvenanceService == null
            ? null
            : await fieldProvenanceService.GetForHostAsync(AffinityHostType.Face, faceId, cancellationToken);

    /// <summary>
    /// Linking faces to a performer supersedes the current user's earlier "not this performer" decision for
    /// each of them: the reject becomes an accept, the row accepting that suggestion would have left. The face
    /// page's link and edit call it for the face they link; the similar faces batch calls it only for the faces
    /// its review deliberately overrode, so a reject another request saves meanwhile survives. Only an existing reject changes; a
    /// link never adds a decision, and other users' decisions and other performers stay as they are.
    /// </summary>
    private async Task SupersedeRejectsByLinkAsync(IReadOnlyCollection<int> faceIds, int performerId, CancellationToken cancellationToken)
    {
        // The explicit user check matters for a principal that bypasses the per-user decision filter.
        if (faceIds.Count == 0 || principalAccessor?.Current?.UserId is not int userId)
            return;

        var now = DateTime.UtcNow;
        var updated = await db.FaceSuggestionDecisions
            .Where(item => faceIds.Contains(item.FaceId)
                && item.PerformerId == performerId
                && item.UserId == userId
                && item.Decision == FaceSuggestionDecisionValues.Reject)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(item => item.Decision, FaceSuggestionDecisionValues.Accept)
                    .SetProperty(item => item.UpdatedAt, now),
                cancellationToken);
        // An accepted link is evidence for face review, and a bulk update does not signal the write itself.
        if (updated > 0)
            reviewPreviews?.SignalWrite();
    }

    private Task RecordManualFaceFieldProvenanceAsync(int faceId, IReadOnlyDictionary<string, object?> fields, CancellationToken cancellationToken)
        => fieldProvenanceService == null || fields.Count == 0
            ? Task.CompletedTask
            : fieldProvenanceService.RecordManyAsync(AffinityHostType.Face, faceId, fields, "user", cancellationToken: cancellationToken);

    private FaceSimilarDto MapToSimilarDto(Face face, FaceComputedCounts? computedCounts, float distance) => new(
        face.Id,
        face.Label,
        face.PerformerId,
        face.Performer?.Name,
        face.CoverBlobId is null ? null : EntityImageUrls.Face(ControllerContext.HttpContext, face.Id, face.UpdatedAt),
        face.Ignored,
        face.MergedIntoFaceId,
        computedCounts?.DetectionCount ?? face.DetectionCount,
        computedCounts?.VideoCount ?? face.VideoCount,
        computedCounts?.ImageCount ?? face.ImageCount,
        face.PrimarySourceKey,
        face.CreatedAt,
        face.UpdatedAt,
        computedCounts?.AppearanceCount ?? face.AppearanceCount,
        computedCounts?.FrameSampleCount ?? face.FrameSampleCount,
        distance);

    private async Task<Dictionary<int, FaceComputedCounts>> LoadComputedCountsAsync(
        IReadOnlyCollection<int> faceIds,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        if (faceIds.Count == 0)
            return [];

        var distinctFaceIds = faceIds.Distinct().ToArray();
        // Detections of a face merged into one of these still refer to the merged face, and count for its target.
        var mergedInto = await FaceMergedIds.LoadMergedIntoAsync(db, distinctFaceIds, cancellationToken);
        var faceIdLongs = distinctFaceIds.Concat(mergedInto.Keys).Select(static id => (long)id).ToArray();

        // Aggregate at the database tier so we don't materialize every detection row
        // for every face on the page (a face can have tens of thousands of detections).
        var detectionAggregates = await db.Detections
            .AsNoTracking()
            .Where(detection =>
                detection.RefId.HasValue &&
                faceIdLongs.Contains(detection.RefId.Value) &&
                detection.RefKind != null &&
                detection.RefKind.ToLower() == "face")
            .GroupBy(detection => new
            {
                FaceId = (int)detection.RefId!.Value,
                detection.HostType,
                detection.HostId,
            })
            .Select(group => new
            {
                group.Key.FaceId,
                group.Key.HostType,
                group.Key.HostId,
                Count = group.Count(),
            })
            .ToListAsync(cancellationToken);
        logger.LogDebug("LoadComputedCounts.Detections: {Ms}ms (faces={Count})", sw.ElapsedMilliseconds, distinctFaceIds.Length);
        sw.Restart();

        var detectionCounts = detectionAggregates
            .GroupBy(row => mergedInto.GetValueOrDefault(row.FaceId, row.FaceId))
            .ToDictionary(
                group => group.Key,
                group =>
                {
                    var rows = group.ToList();
                    var totalDetections = rows.Sum(row => row.Count);
                    var videoCount = rows.Where(row => row.HostType == DetectionHostType.Video).Select(row => row.HostId).Distinct().Count();
                    var imageCount = rows.Where(row => row.HostType == DetectionHostType.Image).Select(row => row.HostId).Distinct().Count();
                    var hostCount = rows.Select(row => (row.HostType, row.HostId)).Distinct().Count();
                    return new FaceComputedCounts(
                        totalDetections,
                        videoCount,
                        imageCount,
                        hostCount,
                        totalDetections);
                });

        var storedCounts = await db.FaceAppearances
            .AsNoTracking()
            .Where(appearance => distinctFaceIds.Contains(appearance.FaceId))
            .GroupBy(appearance => appearance.FaceId)
            .Select(group => new
            {
                FaceId = group.Key,
                AppearanceCount = group.Count(),
                FrameSampleCount = group.Sum(item => item.SampleCount),
                VideoCount = group.Where(item => item.HostType == FaceAppearanceHostType.Video).Select(item => item.HostId).Distinct().Count(),
                ImageCount = group.Where(item => item.HostType == FaceAppearanceHostType.Image).Select(item => item.HostId).Distinct().Count(),
            })
            .ToDictionaryAsync(
                item => item.FaceId,
                item => new FaceStoredCounts(item.AppearanceCount, item.FrameSampleCount, item.VideoCount, item.ImageCount),
                cancellationToken);
        logger.LogDebug("LoadComputedCounts.Appearances: {Ms}ms", sw.ElapsedMilliseconds);

        var computedCounts = new Dictionary<int, FaceComputedCounts>(distinctFaceIds.Length);
        foreach (var faceId in distinctFaceIds)
        {
            var detectionCount = detectionCounts.GetValueOrDefault(faceId);
            var storedCount = storedCounts.GetValueOrDefault(faceId);
            var videoCount = detectionCount.VideoCount > 0 ? detectionCount.VideoCount : storedCount.VideoCount;
            var imageCount = detectionCount.ImageCount > 0 ? detectionCount.ImageCount : storedCount.ImageCount;

            computedCounts[faceId] = new FaceComputedCounts(
                detectionCount.DetectionCount,
                videoCount,
                imageCount,
                // "Appearances" is the number of distinct hosts the face appears in (= videos + images),
                // matching the "Appears In" list which groups by host. A face can have multiple
                // appearance rows per host (one per track), so the raw row count would overstate it.
                videoCount + imageCount,
                storedCount.FrameSampleCount > 0 ? storedCount.FrameSampleCount : detectionCount.FrameSampleCount);
        }

        return computedCounts;
    }

    // A face with no stored CoverBlobId still shows an image on its detail page, because the detail hero
    // falls back to a crop of the face's best detection (see ui buildFaceHeroImageUrls). The faces LIST
    // only had the cover blob, so those same faces showed the fingerprint placeholder. Mirror the detail
    // fallback here: for each cover-less face, pick the representative detection (best role, then highest
    // cover-quality, then score) and expose its crop URL so the list and detail agree. One batched query.
    private async Task<Dictionary<int, string>> LoadFaceCoverFallbackUrlsAsync(IReadOnlyCollection<Face> faces, CancellationToken cancellationToken)
    {
        var coverlessFaceIds = faces
            .Where(face => string.IsNullOrEmpty(face.CoverBlobId))
            .Select(face => face.Id)
            .Distinct()
            .ToArray();
        if (coverlessFaceIds.Length == 0)
            return [];

        var coverlessFaceIdLongs = coverlessFaceIds.Select(static id => (long)id).ToArray();
        var detections = await db.Detections
            .AsNoTracking()
            .Where(detection =>
                detection.RefId.HasValue &&
                coverlessFaceIdLongs.Contains(detection.RefId.Value) &&
                detection.RefKind != null &&
                detection.RefKind.ToLower() == "face" &&
                detection.W > 0 &&
                detection.H > 0)
            .Select(detection => new
            {
                FaceId = (int)detection.RefId!.Value,
                detection.Id,
                detection.Score,
                detection.W,
                detection.H,
                detection.FrameWidth,
                detection.FrameHeight,
                detection.Extra,
            })
            .ToListAsync(cancellationToken);

        var result = new Dictionary<int, string>(coverlessFaceIds.Length);
        foreach (var group in detections.GroupBy(detection => detection.FaceId))
        {
            // Prefer detections that pass the quality/aspect gate (good, roughly-frontal crops).
            var plausible = group.Where(detection =>
            {
                var aspect = detection.H == 0 ? 0f : detection.W / detection.H;
                if (aspect < 0.45f || aspect > 1.8f)
                    return false;
                if (detection.FrameWidth <= 0 || detection.FrameHeight <= 0)
                    return true;
                var area = (detection.W * detection.H) / (float)(detection.FrameWidth * detection.FrameHeight);
                return area >= 0.005f;
            });

            // But if a face only ever appears in side-view/low-quality shots, still show its best available
            // detection rather than nothing — a face with no cover at all is useless. When a better, more
            // frontal image is later matched, AI.Extensions promotes it to a real CoverBlobId which
            // supersedes this fallback, so this never blocks a future upgrade.
            var candidates = plausible.Any() ? plausible : group;
            var best = candidates
                .OrderByDescending(detection => ReadDetectionRoleIsBest(detection.Extra) ? 1 : 0)
                .ThenByDescending(detection => ReadDetectionCoverQualityScore(detection.Extra))
                .ThenByDescending(detection => detection.Score)
                .ThenBy(detection => detection.Id)
                .FirstOrDefault();

            if (best is not null)
                result[group.Key] = EntityImageUrls.DetectionCrop(ControllerContext.HttpContext, best.Id);
        }

        return result;
    }

    private static bool ReadDetectionRoleIsBest(JsonDocument? extra)
        => extra is not null
            && extra.RootElement.ValueKind == JsonValueKind.Object
            && extra.RootElement.TryGetProperty("role", out var role)
            && role.ValueKind == JsonValueKind.String
            && string.Equals(role.GetString(), "best", StringComparison.OrdinalIgnoreCase);

    private static double ReadDetectionCoverQualityScore(JsonDocument? extra)
    {
        if (extra is null || extra.RootElement.ValueKind != JsonValueKind.Object || !extra.RootElement.TryGetProperty("coverQualityScore", out var value))
            return 0;

        return value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.String => double.TryParse(value.GetString(), out var parsed) ? parsed : 0,
            _ => 0,
        };
    }

    private async Task<List<FaceAppearanceDto>> BuildFallbackAppearanceItemsAsync(int faceId, CancellationToken cancellationToken)
    {
        var detections = await db.Detections
            .AsNoTracking()
            .Where(detection => detection.RefId == faceId && detection.RefKind != null && detection.RefKind.ToLower() == "face")
            .Select(detection => new
            {
                detection.HostType,
                detection.HostId,
                detection.ObservedAtSec,
                detection.Score,
            })
            .ToListAsync(cancellationToken);

        var groupedDetections = detections
            .GroupBy(detection => (detection.HostType, detection.HostId))
            .OrderBy(group => group.Key.HostType)
            .ThenByDescending(group => group.Max(item => item.ObservedAtSec ?? double.MinValue))
            .ThenBy(group => group.Key.HostId)
            .ToList();

        Dictionary<int, string?> videoTitles = [];
        var videoIds = groupedDetections
            .Where(group => group.Key.HostType == DetectionHostType.Video)
            .Select(group => group.Key.HostId)
            .ToArray();
        if (videoIds.Length > 0)
        {
            videoTitles = await LoadVideoDisplayTitlesAsync(videoIds, cancellationToken);
        }

        Dictionary<int, string?> imageTitles = [];
        var imageIds = groupedDetections
            .Where(group => group.Key.HostType == DetectionHostType.Image)
            .Select(group => group.Key.HostId)
            .ToArray();
        if (imageIds.Length > 0)
        {
            imageTitles = await LoadImageDisplayTitlesAsync(imageIds, cancellationToken);
        }

        var items = groupedDetections
            .Select((group, index) =>
            {
                var hostType = group.Key.HostType == DetectionHostType.Video
                    ? FaceAppearanceHostType.Video
                    : FaceAppearanceHostType.Image;

                return new FaceAppearanceDto(
                    -(index + 1),
                    hostType == FaceAppearanceHostType.Video ? "video" : "image",
                    group.Key.HostId,
                    ResolveAppearanceTitle(hostType, group.Key.HostId, videoTitles, imageTitles),
                    ResolveAppearanceThumbnailUrl(hostType, group.Key.HostId),
                    group.Count(),
                    group.Count(),
                    0,
                    group.Min(item => item.ObservedAtSec),
                    group.Max(item => item.ObservedAtSec),
                    group.Max(item => (float?)item.Score));
            })
            .ToList();

        return items;
    }

    private static double? MinOrNull(IEnumerable<double?> values)
    {
        var resolved = values.Where(static value => value.HasValue).Select(static value => value!.Value).ToArray();
        return resolved.Length == 0 ? null : resolved.Min();
    }

    private static double? MaxOrNull(IEnumerable<double?> values)
    {
        var resolved = values.Where(static value => value.HasValue).Select(static value => value!.Value).ToArray();
        return resolved.Length == 0 ? null : resolved.Max();
    }

    private static float? MaxFloatOrNull(IEnumerable<float?> values)
    {
        var resolved = values.Where(static value => value.HasValue).Select(static value => value!.Value).ToArray();
        return resolved.Length == 0 ? null : resolved.Max();
    }

    // Untitled media falls back to its file basename, as the media cards do; the caller's
    // "Video {id}" / "Image {id}" fallback is left for hosts with no file at all.
    private async Task<Dictionary<int, string?>> LoadVideoDisplayTitlesAsync(int[] videoIds, CancellationToken cancellationToken)
        => (await db.Videos
                .AsNoTracking()
                .Where(video => videoIds.Contains(video.Id))
                .Select(video => new
                {
                    video.Id,
                    video.Title,
                    Basename = video.PrimaryFile != null
                        ? video.PrimaryFile.Basename
                        : video.Files.OrderBy(file => file.Id).Select(file => file.Basename).FirstOrDefault(),
                })
                .ToListAsync(cancellationToken))
            .ToDictionary(video => video.Id, video => Clean(video.Title) ?? Clean(video.Basename));

    private async Task<Dictionary<int, string?>> LoadImageDisplayTitlesAsync(int[] imageIds, CancellationToken cancellationToken)
        => (await db.Images
                .AsNoTracking()
                .Where(image => imageIds.Contains(image.Id))
                .Select(image => new
                {
                    image.Id,
                    image.Title,
                    Basename = image.Files.OrderBy(file => file.Id).Select(file => file.Basename).FirstOrDefault(),
                })
                .ToListAsync(cancellationToken))
            .ToDictionary(image => image.Id, image => Clean(image.Title) ?? Clean(image.Basename));

    private static string ResolveAppearanceTitle(
        FaceAppearance appearance,
        IReadOnlyDictionary<int, string?> videoTitles,
        IReadOnlyDictionary<int, string?> imageTitles)
        => ResolveAppearanceTitle(appearance.HostType, appearance.HostId, videoTitles, imageTitles);

    private static string ResolveAppearanceTitle(
        FaceAppearanceHostType hostType,
        int hostId,
        IReadOnlyDictionary<int, string?> videoTitles,
        IReadOnlyDictionary<int, string?> imageTitles) => hostType switch
    {
        FaceAppearanceHostType.Video => Clean(videoTitles.GetValueOrDefault(hostId)) ?? $"Video {hostId}",
        FaceAppearanceHostType.Image => Clean(imageTitles.GetValueOrDefault(hostId)) ?? $"Image {hostId}",
        _ => $"Host {hostId}",
    };

    private static string ResolveAppearanceThumbnailUrl(FaceAppearanceHostType hostType, int hostId) => hostType switch
    {
        FaceAppearanceHostType.Video => EntityImageUrls.UnversionedVideoScreenshot(hostId),
        FaceAppearanceHostType.Image => EntityImageUrls.LibraryThumbnail(hostId, 320),
        _ => string.Empty,
    };

    private static DetectionDto MapDetectionToDto(Detection detection) => new(
        detection.Id,
        detection.HostType,
        detection.HostId,
        detection.ObservedAtSec,
        detection.FrameWidth,
        detection.FrameHeight,
        detection.Class,
        detection.Score,
        detection.X,
        detection.Y,
        detection.W,
        detection.H,
        detection.Extra?.RootElement.Clone(),
        detection.RefKind,
        detection.RefId,
        detection.GroupKey,
        detection.SourceKey,
        detection.SourceRunId,
        detection.CreatedAt.ToString("o"),
        detection.UpdatedAt.ToString("o"));

    private async Task<FaceDeleteImpactDto> BuildDeleteImpactAsync(int faceId, bool hasCoverImage, CancellationToken cancellationToken)
    {
        var detectionCount = await db.Detections.CountAsync(
            detection => detection.RefId == faceId && detection.RefKind != null && detection.RefKind.ToLower() == "face",
            cancellationToken);
        var embeddingCount = await db.Embeddings.CountAsync(
            embedding => embedding.HostType == EmbeddingHostType.Face && embedding.HostId == faceId,
            cancellationToken);
        var segmentCount = await db.Segments.CountAsync(
            segment => segment.RefId == faceId && segment.Kind != null && segment.Kind.ToLower() == "face",
            cancellationToken);
        var releasedMergedFaceCount = await db.Faces.CountAsync(
            face => face.MergedIntoFaceId == faceId,
            cancellationToken);

        return new FaceDeleteImpactDto(
            detectionCount,
            embeddingCount,
            segmentCount,
            hasCoverImage,
            releasedMergedFaceCount);
    }

    private readonly record struct FaceComputedCounts(
        int DetectionCount,
        int VideoCount,
        int ImageCount,
        int AppearanceCount,
        int FrameSampleCount);

    private readonly record struct FaceStoredCounts(
        int AppearanceCount,
        int FrameSampleCount,
        int VideoCount,
        int ImageCount);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
