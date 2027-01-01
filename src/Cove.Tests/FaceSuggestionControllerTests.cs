using System.Data.Common;
using Cove.Api.Controllers;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Cove.Core.Events;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Data.Services;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using PermissionKeys = Cove.Core.Auth.Permissions;

namespace Cove.Tests;

[RequiresPostgres]
public sealed class FaceSuggestionControllerTests
{
    [Fact]
    public async Task BatchLink_SavesSuggestionCleanupWithTheLink()
    {
        await using var scope = await CreateContextAsync();
        var db = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var target = new Performer { Name = "Reviewed" };
        db.Add(target);
        await db.SaveChangesAsync(ct);
        var face = new Face { TopSuggestionPerformerId = target.Id, TopSuggestionLocalPerformerId = target.Id,
            TopSuggestionPerformerName = target.Name, TopSuggestionConfidence = .8f };
        db.Add(face);
        await db.SaveChangesAsync(ct);
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(db, scope.PrincipalAccessor);
        await controller.BatchLink(new FaceBatchLinkDto(target.Id, [face.Id]), ct);
        var saved = await db.Faces.AsNoTracking().SingleAsync(ct);
        Assert.Equal(target.Id, saved.PerformerId);
        Assert.Null(saved.TopSuggestionPerformerId);
        Assert.Null(saved.TopSuggestionLocalPerformerId);
        Assert.Null(saved.TopSuggestionPerformerName);
        Assert.Null(saved.TopSuggestionConfidence);
    }

    private sealed class ReviewEvidence : IFaceReviewEvidenceProvider
    {
        public Dictionary<int, FaceReviewSupport> Matches { get; } = [];
        public int Calls { get; set; }
        public Task<IReadOnlyDictionary<int, FaceReviewSupport>> CompareAsync(
            int performerId, int reviewerId, IReadOnlyCollection<int> candidateIds, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult<IReadOnlyDictionary<int, FaceReviewSupport>>(Matches
                .Where(pair => candidateIds.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value));
        }
    }

    [Fact]
    public async Task PerformerReview_GroupsOnlyCurrentSuggestionsAndRechecksSupportBeforeSaving()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var target = new Performer { Name = "Target" };
        var other = new Performer { Name = "Other" };
        context.AddRange(target, other);
        await context.SaveChangesAsync(ct);
        Face Suggested(int performerId) => new()
        {
            TopSuggestionPerformerId = performerId, TopSuggestionLocalPerformerId = performerId,
            TopSuggestionComputedAt = DateTime.UtcNow, TopSuggestionConfidence = 80,
        };
        var first = Suggested(target.Id);
        var second = Suggested(target.Id);
        var shared = Suggested(target.Id);
        var rejected = Suggested(target.Id);
        var elsewhere = Suggested(other.Id);
        context.AddRange(first, second, shared, rejected, elsewhere);
        await context.SaveChangesAsync(ct);
        context.Add(new FaceSuggestionDecision { FaceId = rejected.Id, PerformerId = target.Id, UserId = 7 });
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var exchange = new Cove.Plugins.ExtensionServiceExchange();
        var evidence = new ReviewEvidence();
        foreach (var face in new[] { first, second, shared, rejected, elsewhere })
            evidence.Matches[face.Id] = new(face == second ? .75f : .65f, .3f, 4, face == shared, Strong: true);
        exchange.Publish<IFaceReviewEvidenceProvider>("test", evidence);
        var controller = CreateController(context, scope.PrincipalAccessor, null, exchange,
            new StubFaceSuggester([new FaceSuggestionDto(target.Id, target.Name, null, 90, "match", [])]));
        controller.ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() };

        async Task<PaginatedResponse<FaceReviewItemDto>> Page(string category)
            => Assert.IsType<PaginatedResponse<FaceReviewItemDto>>(Assert.IsType<OkObjectResult>(
                (await controller.GetPerformerReview(target.Id, category, perPage: 1, cancellationToken: ct)).Result).Value);
        // Ordinary face write permission alone must not disclose evidence from embeddings.
        Assert.Empty((await Page("supported")).Items);
        Assert.Empty((await Page("limited")).Items);
        // Without evidence nothing is ready, so every suggestion needs a look and none is hidden.
        Assert.Empty((await Page("ready")).Items);
        var noEvidence = await Page("review");
        Assert.Equal(3, noEvidence.TotalCount);
        Assert.Null(noEvidence.Items[0].Support);
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester", administrator: true);
        var group = await Page("supported");
        Assert.Equal(2, group.TotalCount);
        Assert.Equal(second.Id, Assert.Single(group.Items).Face.Id);
        Assert.Equal(4, group.Items[0].Support?.SupportingAssets);
        Assert.Equal(shared.Id, Assert.Single((await Page("shared")).Items).Face.Id);
        Assert.Equal(3, (await Page("suggested")).TotalCount);
        // Ready to link and Needs a look split the suggestions with nothing dropped or shown twice.
        var ready = await Page("ready");
        Assert.Equal(2, ready.TotalCount);
        Assert.Equal(second.Id, Assert.Single(ready.Items).Face.Id);
        var review = await Page("review");
        Assert.Equal(shared.Id, Assert.Single(review.Items).Face.Id);
        Assert.True(review.Items[0].Support?.SharesMedia);
        Assert.Equal(1, review.TotalCount);
        Assert.Empty(await context.Faces.Where(face => face.PerformerId != null).ToListAsync(ct));

        evidence.Matches[second.Id] = new(.58f, .32f, 1, true, Strong: false);
        Assert.Equal(second.Id, Assert.Single((await Page("limited")).Items).Face.Id);
        // Needs a look holds both the strong match held back for a shared file and the weaker one, from one comparison.
        evidence.Calls = 0;
        Assert.Equal(2, (await Page("review")).TotalCount);
        Assert.Equal(1, evidence.Calls);
        Assert.Single((await Page("shared")).Items);
        var result = await controller.BatchLink(new FaceBatchLinkDto(target.Id, [first.Id, second.Id, shared.Id, elsewhere.Id])
        { ReviewCategory = "supported" }, ct);
        var outcome = Assert.IsType<FaceBatchLinkResultDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal([first.Id], outcome.Linked);
        Assert.Equal([second.Id, shared.Id, elsewhere.Id], outcome.Skipped.Select(item => item.FaceId));
        var limited = await controller.BatchLink(new FaceBatchLinkDto(target.Id, [second.Id, shared.Id])
        { ReviewCategory = "limited" }, ct);
        var saved = Assert.IsType<FaceBatchLinkResultDto>(Assert.IsType<OkObjectResult>(limited.Result).Value);
        Assert.Equal([second.Id], saved.Linked);
        Assert.Equal(shared.Id, Assert.Single(saved.Skipped).FaceId);
    }

    [Fact]
    public async Task PerformerReview_ReusesOneComparisonForPreviewsButNotForSaving()
    {
        var writes = new LibraryWriteSignal();
        await using var scope = await CreateContextAsync(new LibraryWriteSignalInterceptor(writes));
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var target = new Performer { Name = "Target" };
        context.Add(target);
        await context.SaveChangesAsync(ct);
        var first = SuggestedFace("First", target);
        var second = SuggestedFace("Second", target);
        var weak = SuggestedFace("Weak", target);
        var unsupported = SuggestedFace("Unsupported", target);
        Face[] faces = [first, second, weak, unsupported];
        context.AddRange(faces);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var evidence = new ReviewEvidence();
        evidence.Matches[first.Id] = new(.65f, .3f, 4, false, Strong: true);
        evidence.Matches[second.Id] = new(.75f, .3f, 4, false, Strong: true);
        evidence.Matches[weak.Id] = new(.55f, .3f, 1, false, Strong: false);
        var exchange = new Cove.Plugins.ExtensionServiceExchange();
        exchange.Publish<IFaceReviewEvidenceProvider>("test", evidence);
        FacesController Controller(FaceReviewPreviewCache? previews) => new(context, new EmbeddingService(context, []), new StubBlobService(),
            new FacePerformerPropagationService(context), [], NullLogger<FacesController>.Instance, [],
            principalAccessor: scope.PrincipalAccessor, serviceExchange: exchange, reviewPreviews: previews)
        {
            ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() },
        };
        var controller = Controller(new FaceReviewPreviewCache(writes, TimeProvider.System));
        var uncached = Controller(null);

        async Task<(int Total, (int Id, FaceReviewSupport? Support)[] Faces)> Page(FacesController from, string category, int page = 1, string? q = null)
        {
            var result = Assert.IsType<PaginatedResponse<FaceReviewItemDto>>(Assert.IsType<OkObjectResult>(
                (await from.GetPerformerReview(target.Id, category, q: q, page: page, perPage: 1, cancellationToken: ct)).Result).Value);
            return (result.TotalCount, result.Items.Select(item => (item.Face.Id, item.Support)).ToArray());
        }

        SetCurrentUser(scope.PrincipalAccessor, 7, "tester", administrator: true);
        (string Category, int Page)[] requests = [("ready", 1), ("ready", 2), ("review", 1), ("review", 2), ("ready", 1)];
        foreach (var (category, page) in requests)
        {
            var cached = await Page(controller, category, page);
            var callsBefore = evidence.Calls;
            var fresh = await Page(uncached, category, page);
            evidence.Calls = callsBefore;
            Assert.Equal(2, cached.Total);
            Assert.Equal(fresh.Total, cached.Total);
            Assert.Equal(fresh.Faces, cached.Faces);
        }
        Assert.Equal(1, evidence.Calls);

        // A filter changes the candidates, and another reviewer has other confirmed links.
        Assert.Equal(second.Id, Assert.Single((await Page(controller, "ready", q: "second")).Faces).Id);
        Assert.Equal(2, evidence.Calls);
        SetCurrentUser(scope.PrincipalAccessor, 11, "linker", administrator: true);
        await Page(controller, "ready");
        Assert.Equal(3, evidence.Calls);
        // Losing access hides the scores at once.
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        Assert.Equal(0, (await Page(controller, "ready")).Total);
        Assert.All((await Page(controller, "review")).Faces, face => Assert.Null(face.Support));
        Assert.Equal(3, evidence.Calls);

        // The evidence changes in a way that Cove does not see. The preview still shows the earlier scores, but
        // saving exactly the previewed faces compares them again.
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester", administrator: true);
        evidence.Matches.Clear();
        Assert.Equal(2, (await Page(controller, "ready")).Total);
        Assert.Equal(3, evidence.Calls);
        var saved = Assert.IsType<FaceBatchLinkResultDto>(Assert.IsType<OkObjectResult>((await controller.BatchLink(
            new FaceBatchLinkDto(target.Id, faces.Select(face => face.Id).ToArray()) { ReviewCategory = "ready" }, ct)).Result).Value);
        Assert.Empty(saved.Linked);
        Assert.Equal(4, saved.Skipped.Count);
        Assert.Equal(4, evidence.Calls);

        // Any write through the context, here of an unrelated performer, ends the reuse.
        context.Add(new Performer { Name = "New competitor" });
        await context.SaveChangesAsync(ct);
        Assert.Equal(0, (await Page(controller, "ready")).Total);
        Assert.Equal(5, evidence.Calls);
    }

    // Linking a face turns an earlier reject into an accept with a bulk update, which runs after the save and which
    // the context's write signal does not see. The accept makes the face confirmed evidence.
    [Fact]
    public async Task LinkingARejectedFaceEndsReviewPreviewsStartedBeforeItsDecisionChanged()
    {
        var writes = new LibraryWriteSignal();
        await using var scope = await CreateContextAsync(new LibraryWriteSignalInterceptor(writes));
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var target = new Performer { Name = "Target" };
        var face = new Face { Label = "Rejected before" };
        context.AddRange(target, face);
        await context.SaveChangesAsync(ct);
        context.Add(new FaceSuggestionDecision { FaceId = face.Id, PerformerId = target.Id, UserId = 7, Decision = FaceSuggestionDecisionValues.Reject });
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        // The link is announced after it is saved and before the decision changes.
        var eventBus = new EventBus();
        Microsoft.Extensions.Primitives.IChangeToken? afterSave = null;
        using var subscription = eventBus.Subscribe<EntityEvent>(_ => afterSave = writes.GetChangeToken());
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = new FacesController(context, new EmbeddingService(context, []), new StubBlobService(),
            new FacePerformerPropagationService(context), [], NullLogger<FacesController>.Instance, [],
            principalAccessor: scope.PrincipalAccessor, eventBus: eventBus,
            reviewPreviews: new FaceReviewPreviewCache(writes, TimeProvider.System));

        Assert.IsType<OkObjectResult>((await controller.Update(face.Id, new FaceUpdateDto(face.Label, target.Id, false, null), ct)).Result);

        Assert.Equal(FaceSuggestionDecisionValues.Accept, (await context.FaceSuggestionDecisions.AsNoTracking().SingleAsync(ct)).Decision);
        Assert.NotNull(afterSave);
        Assert.True(afterSave.HasChanged);
    }

    // Clearing the stored suggestion of a face outside a filter can change the shared media of the faces inside it,
    // while their IDs stay the same. The clearing is a bulk update, which the context's write signal does not see.
    [Theory]
    [InlineData("faces")]
    [InlineData("all")]
    [InlineData("link")]
    public async Task ClearingStoredSuggestionsSignalsAWriteOnlyWhenRowsChange(string invalidation)
    {
        var writes = new LibraryWriteSignal();
        await using var scope = await CreateContextAsync(new LibraryWriteSignalInterceptor(writes));
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var service = new FaceTopSuggestionService(context, [], writes: writes);
        Task InvalidateAsync(int faceId) => invalidation switch
        {
            "faces" => service.InvalidateAsync([faceId], ct),
            "all" => service.InvalidateAllUnlinkedAsync(ct),
            _ => service.InvalidateForLinkChangeAsync(faceId, ct),
        };

        var unchanged = writes.GetChangeToken();
        await InvalidateAsync(int.MaxValue);
        Assert.False(unchanged.HasChanged);

        var performer = new Performer { Name = "Target" };
        context.Add(performer);
        await context.SaveChangesAsync(ct);
        var face = SuggestedFace("Outside the filter", performer);
        context.Add(face);
        await context.SaveChangesAsync(ct);

        var token = writes.GetChangeToken();
        await InvalidateAsync(face.Id);

        Assert.True(token.HasChanged);
        Assert.Null((await context.Faces.AsNoTracking().SingleAsync(ct)).TopSuggestionPerformerId);
    }

    [Fact]
    public async Task FaceSuggestionsController_ReturnsEmptyListWithoutSuggesters()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        var face = new Face { Label = "Lead", PrimarySourceKey = "ext:ai.faces" };
        context.Faces.Add(face);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var controller = CreateController(context, scope.PrincipalAccessor);

        var result = await controller.GetSuggestions(face.Id, 5, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var suggestions = Assert.IsAssignableFrom<IReadOnlyList<FaceSuggestionDto>>(ok.Value);

        Assert.Empty(suggestions);
    }

    [Fact]
    public async Task FaceSuggestionsAggregator_DedupesAcrossSuggesters()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        var face = new Face { Label = "Lead", PrimarySourceKey = "ext:ai.faces" };
        var performerA = new Performer { Name = "Performer A" };
        var performerB = new Performer { Name = "Performer B" };
        context.Faces.Add(face);
        context.Performers.AddRange(performerA, performerB);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var controller = CreateController(
            context,
            scope.PrincipalAccessor,
            new StubFaceSuggester([
                new FaceSuggestionDto(performerA.Id, performerA.Name, "/covers/a.jpg", 0.61f, "match-a1", [new FaceSuggestionEvidenceDto(11, "/thumbs/11.jpg", 0.61f)]),
                new FaceSuggestionDto(performerB.Id, performerB.Name, "/covers/b.jpg", 0.55f, "match-b1", [new FaceSuggestionEvidenceDto(12, "/thumbs/12.jpg", 0.55f)]),
            ]),
            new StubFaceSuggester([
                new FaceSuggestionDto(performerA.Id, performerA.Name, "/covers/a-2.jpg", 0.87f, "match-a2", [new FaceSuggestionEvidenceDto(13, "/thumbs/13.jpg", 0.87f), new FaceSuggestionEvidenceDto(14, "/thumbs/14.jpg", 0.83f)]),
            ]));

        var result = await controller.GetSuggestions(face.Id, 5, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var suggestions = Assert.IsAssignableFrom<IReadOnlyList<FaceSuggestionDto>>(ok.Value);

        Assert.Equal(2, suggestions.Count);
        Assert.Equal(performerA.Id, suggestions[0].PerformerId);
        Assert.Equal(0.87f, suggestions[0].Confidence);
        Assert.Equal("match-a2", suggestions[0].Why);
        Assert.Equal(performerB.Id, suggestions[1].PerformerId);
    }

    [Fact]
    public async Task FaceSuggestionsController_RejectionsAreHonored()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        var face = new Face { Label = "Lead", PrimarySourceKey = "ext:ai.faces" };
        var rejectedPerformer = new Performer { Name = "Rejected Performer" };
        var remainingPerformer = new Performer { Name = "Remaining Performer" };
        context.Faces.Add(face);
        context.Performers.AddRange(rejectedPerformer, remainingPerformer);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");

        var controller = CreateController(
            context,
            scope.PrincipalAccessor,
            new StubFaceSuggester([
                new FaceSuggestionDto(rejectedPerformer.Id, rejectedPerformer.Name, null, 0.82f, "reject-me", []),
                new FaceSuggestionDto(remainingPerformer.Id, remainingPerformer.Name, null, 0.58f, "keep-me", []),
            ]));

        var rejectResult = await controller.RecordSuggestionDecision(face.Id, new FaceSuggestionDecisionDto(rejectedPerformer.Id, FaceSuggestionDecisionValues.Reject), CancellationToken.None);
        Assert.IsType<OkObjectResult>(rejectResult.Result);

        var suggestionsResult = await controller.GetSuggestions(face.Id, 5, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(suggestionsResult.Result);
        var suggestions = Assert.IsAssignableFrom<IReadOnlyList<FaceSuggestionDto>>(ok.Value);

        var remaining = Assert.Single(suggestions);
        Assert.Equal(remainingPerformer.Id, remaining.PerformerId);

        var persistedDecision = await context.FaceSuggestionDecisions.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(face.Id, persistedDecision.FaceId);
        Assert.Equal(rejectedPerformer.Id, persistedDecision.PerformerId);
        Assert.Equal(7, persistedDecision.UserId);
        Assert.Equal(FaceSuggestionDecisionValues.Reject, persistedDecision.Decision);
    }

    [Fact]
    public async Task FaceSuggestionsController_AcceptLinksPerformerAndSuppressesFutureSuggestions()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        var face = new Face { Label = "Lead", PrimarySourceKey = "ext:ai.faces" };
        var performer = new Performer { Name = "Chosen Performer" };
        context.Faces.Add(face);
        context.Performers.Add(performer);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        SetCurrentUser(scope.PrincipalAccessor, 11, "linker");

        var controller = CreateController(
            context,
            scope.PrincipalAccessor,
            new StubFaceSuggester([
                new FaceSuggestionDto(performer.Id, performer.Name, null, 0.91f, "best-match", []),
            ]));

        var acceptResult = await controller.RecordSuggestionDecision(face.Id, new FaceSuggestionDecisionDto(performer.Id, FaceSuggestionDecisionValues.Accept), CancellationToken.None);
        Assert.IsType<OkObjectResult>(acceptResult.Result);

        var persistedFace = await context.Faces.SingleAsync(item => item.Id == face.Id, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(performer.Id, persistedFace.PerformerId);

        var suggestionsResult = await controller.GetSuggestions(face.Id, 5, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(suggestionsResult.Result);
        var suggestions = Assert.IsAssignableFrom<IReadOnlyList<FaceSuggestionDto>>(ok.Value);
        Assert.Empty(suggestions);
    }

    [Fact]
    public async Task BatchLink_SkipsUnrelatedOwnershipAndKeepsEveryFaceOnASharedImage()
    {
        var counter = new OwnershipReadCounter();
        await using var scope = await CreateContextAsync(counter);
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var performer = new Performer { Name = "Performer" };
        var image = new Image { Title = "Shared" };
        var faces = Enumerable.Range(0, 18).Select(i => new Face { Label = $"Face {i}" }).ToArray();
        context.AddRange(performer, image);
        context.AddRange(faces);
        // Existing assignments elsewhere in the library should never be returned for these links.
        for (var i = 0; i < 3; i++)
            context.ExtensionData.Add(new ExtensionData
            {
                ExtensionId = "cove.face-performer-propagation",
                Key = $"performer-assignment:{100001 + i}:1:image:{100001 + i}",
                Value = "1",
            });
        await context.SaveChangesAsync(ct);
        foreach (var face in faces)
            context.FaceAppearances.Add(new FaceAppearance { FaceId = face.Id, HostType = FaceAppearanceHostType.Image, HostId = image.Id, SourceKey = "test" });
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var controller = CreateController(context, scope.PrincipalAccessor);
        var ids = faces.Select(face => face.Id).ToArray();
        var result = await controller.BatchLink(new FaceBatchLinkDto(performer.Id, ids), ct);
        var outcome = Assert.IsType<FaceBatchLinkResultDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(ids, outcome.Linked);
        Assert.Equal(0, counter.Rows);
        Assert.Single(await context.Set<ImagePerformer>().AsNoTracking().ToListAsync(ct));
        var keys = await context.ExtensionData.Select(item => item.Key).ToListAsync(ct);
        foreach (var id in ids)
            Assert.Contains($"performer-assignment:{id}:{performer.Id}:image:{image.Id}", keys);
    }

    private sealed class OwnershipReadCounter : DbCommandInterceptor
    {
        public int Rows { get; private set; }

        public override ValueTask<InterceptionResult> DataReaderClosingAsync(
            DbCommand command, DataReaderClosingEventData eventData, InterceptionResult result)
        {
            // EF counts the final unsuccessful ReadAsync as well.
            if (command.CommandText.Contains("FROM extension_data", StringComparison.Ordinal))
                Rows += Math.Max(0, eventData.ReadCount - 1);
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task BatchLinkTopSuggestion_SavesLargeSelectionsInChunksWithinTheHostBudget()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        // Three faces on 1,000 images each: staging the third would pass the 2,500 host budget, so the batch
        // saves the first two before it.
        const int hostsPerFace = 1000;
        var performer = new Performer { Name = "Chosen Performer" };
        var faces = Enumerable.Range(0, 3).Select(index => new Face { Label = $"Face {index}" }).ToArray();
        var images = Enumerable.Range(0, faces.Length * hostsPerFace).Select(index => new Image { Title = $"Image {index}" }).ToArray();
        context.Add(performer);
        context.AddRange(faces);
        context.AddRange(images);
        await context.SaveChangesAsync(ct);
        for (var index = 0; index < images.Length; index++)
        {
            context.FaceAppearances.Add(new FaceAppearance
            {
                FaceId = faces[index / hostsPerFace].Id,
                HostType = FaceAppearanceHostType.Image,
                HostId = images[index].Id,
                SourceKey = "ext:ai.faces",
            });
        }
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var stagedLinksPerSave = new List<int>();
        context.SavingChanges += (_, _) =>
        {
            var staged = context.ChangeTracker.Entries<ImagePerformer>().Count(entry => entry.State == EntityState.Added);
            if (staged > 0)
                stagedLinksPerSave.Add(staged);
        };

        var controller = CreateController(
            context,
            scope.PrincipalAccessor,
            new StubFaceSuggester([new FaceSuggestionDto(performer.Id, performer.Name, null, 0.91f, "best-match", [])]));

        var result = await controller.BatchLinkTopSuggestion(new FaceBatchLinkTopSuggestionDto([.. faces.Select(face => face.Id)]), ct);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var outcome = Assert.IsType<FaceBatchOperationResultDto>(ok.Value);
        Assert.Equal(faces.Select(face => face.Id), outcome.Succeeded);
        Assert.Empty(outcome.Failed);
        Assert.Equal([2 * hostsPerFace, hostsPerFace], stagedLinksPerSave);

        // Only the last chunk's links remain tracked; the earlier chunk was saved and released.
        Assert.Equal(hostsPerFace, context.ChangeTracker.Entries<ImagePerformer>().Count());

        context.ChangeTracker.Clear();
        Assert.All(await context.Faces.AsNoTracking().ToListAsync(ct), face => Assert.Equal(performer.Id, face.PerformerId));
        Assert.Equal(images.Length, await context.Set<ImagePerformer>().CountAsync(item => item.PerformerId == performer.Id, ct));
        Assert.Equal(images.Length, await context.ExtensionData.CountAsync(item => item.Key.StartsWith("performer-assignment:"), ct));
    }

    [Fact]
    public async Task BatchLink_LinksReviewedFacesAndRemembersSkippedOnesAsRejected()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var performer = new Performer { Name = "Chosen Performer" };
        var otherPerformer = new Performer { Name = "Other Performer" };
        context.Performers.AddRange(performer, otherPerformer);
        var first = new Face { Label = "First" };
        var second = new Face { Label = "Second" };
        var skippedFace = new Face { Label = "Not them" };
        var linkedElsewhere = new Face { Label = "Linked elsewhere", Performer = otherPerformer };
        var ignoredFace = new Face { Label = "Ignored", Ignored = true };
        context.Faces.AddRange(first, second, skippedFace, linkedElsewhere, ignoredFace);
        await context.SaveChangesAsync(ct);
        // An earlier accept for the skipped face turns into the reject rather than sitting beside it.
        context.FaceSuggestionDecisions.Add(new FaceSuggestionDecision { FaceId = skippedFace.Id, PerformerId = performer.Id, UserId = 7, Decision = FaceSuggestionDecisionValues.Accept });
        await context.SaveChangesAsync(ct);
        var mergedFace = new Face { Label = "Merged", MergedIntoFaceId = first.Id };
        context.Faces.Add(mergedFace);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(context, scope.PrincipalAccessor);
        const int missingFaceId = 987_654;

        var result = await controller.BatchLink(
            new FaceBatchLinkDto(performer.Id, [first.Id, second.Id, linkedElsewhere.Id, mergedFace.Id, ignoredFace.Id, missingFaceId], [skippedFace.Id]),
            ct);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var outcome = Assert.IsType<FaceBatchLinkResultDto>(ok.Value);
        Assert.Equal([first.Id, second.Id], outcome.Linked);
        Assert.Equal([skippedFace.Id], outcome.Rejected);
        Assert.Equal([linkedElsewhere.Id, mergedFace.Id, ignoredFace.Id, missingFaceId], outcome.Skipped.Select(item => item.FaceId));
        Assert.Empty(outcome.Failed);

        context.ChangeTracker.Clear();
        var facesById = await context.Faces.AsNoTracking().ToDictionaryAsync(face => face.Id, ct);
        Assert.Equal(performer.Id, facesById[first.Id].PerformerId);
        Assert.Equal(performer.Id, facesById[second.Id].PerformerId);
        Assert.Null(facesById[skippedFace.Id].PerformerId);
        Assert.Equal(otherPerformer.Id, facesById[linkedElsewhere.Id].PerformerId);
        Assert.Null(facesById[mergedFace.Id].PerformerId);
        Assert.Null(facesById[ignoredFace.Id].PerformerId);

        var decision = await context.FaceSuggestionDecisions.AsNoTracking().SingleAsync(ct);
        Assert.Equal((skippedFace.Id, performer.Id, 7, FaceSuggestionDecisionValues.Reject), (decision.FaceId, decision.PerformerId, decision.UserId, decision.Decision));

        // Skipping the same face again keeps the single decision rather than adding a duplicate.
        var again = await controller.BatchLink(new FaceBatchLinkDto(performer.Id, [], [skippedFace.Id]), ct);
        Assert.IsType<OkObjectResult>(again.Result);
        Assert.Equal(1, await context.FaceSuggestionDecisions.CountAsync(ct));
    }

    // Every way of linking a face to a performer turns the linking user's earlier reject of that pair into an
    // accept, as accepting the suggestion does. An administrator bypasses the per-user decision filter, so the
    // endpoints' own user check is what keeps other users' rejects.
    [Theory]
    [InlineData("batch", false)]
    [InlineData("batch", true)]
    [InlineData("link", false)]
    [InlineData("link", true)]
    [InlineData("update", false)]
    [InlineData("update", true)]
    public async Task LinkingAFaceTheUserHadTurnedDownTurnsThatRejectIntoAnAccept(string route, bool administrator)
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var performer = new Performer { Name = "Chosen Performer" };
        var otherPerformer = new Performer { Name = "Other Performer" };
        var face = new Face { Label = "Turned down by mistake" };
        context.Performers.AddRange(performer, otherPerformer);
        context.Faces.Add(face);
        await context.SaveChangesAsync(ct);
        context.FaceSuggestionDecisions.AddRange(
            new FaceSuggestionDecision { FaceId = face.Id, PerformerId = performer.Id, UserId = 7, Decision = FaceSuggestionDecisionValues.Reject },
            // Only this user's reject for this performer changes.
            new FaceSuggestionDecision { FaceId = face.Id, PerformerId = otherPerformer.Id, UserId = 7, Decision = FaceSuggestionDecisionValues.Reject },
            new FaceSuggestionDecision { FaceId = face.Id, PerformerId = performer.Id, UserId = 11, Decision = FaceSuggestionDecisionValues.Reject });
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        SetCurrentUser(scope.PrincipalAccessor, 7, "tester", administrator);
        var controller = CreateController(context, scope.PrincipalAccessor);
        controller.ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() };

        switch (route)
        {
            case "batch":
                // The batch links a face marked as not this performer only when the request overrides that mark.
                var batch = await controller.BatchLink(new FaceBatchLinkDto(performer.Id, [], OverrideRejectFaceIds: [face.Id]), ct);
                Assert.Equal([face.Id], Assert.IsType<FaceBatchLinkResultDto>(Assert.IsType<OkObjectResult>(batch.Result).Value).Linked);
                break;
            case "link":
                Assert.IsType<OkObjectResult>((await controller.Link(face.Id, new FaceLinkDto(performer.Id), ct)).Result);
                break;
            default:
                Assert.IsType<OkObjectResult>((await controller.Update(face.Id, new FaceUpdateDto(face.Label, performer.Id, false, null), ct)).Result);
                break;
        }

        context.ChangeTracker.Clear();
        Assert.Equal(performer.Id, (await context.Faces.AsNoTracking().SingleAsync(ct)).PerformerId);
        // Decisions are filtered to the signed-in user, so read every user's rows without one.
        scope.PrincipalAccessor.Set(null);
        var decisions = await context.FaceSuggestionDecisions.AsNoTracking()
            .OrderBy(item => item.UserId).ThenBy(item => item.PerformerId)
            .Select(item => new { item.PerformerId, item.UserId, item.Decision })
            .ToListAsync(ct);
        Assert.Equal(
            [
                new { PerformerId = performer.Id, UserId = 7, Decision = FaceSuggestionDecisionValues.Accept },
                new { PerformerId = otherPerformer.Id, UserId = 7, Decision = FaceSuggestionDecisionValues.Reject },
                new { PerformerId = performer.Id, UserId = 11, Decision = FaceSuggestionDecisionValues.Reject },
            ],
            decisions);
    }

    // The batch reads the user's "not this performer" marks itself, so a client showing a list from before a
    // reject was saved cannot link that face by sending it as an ordinary candidate. An administrator bypasses the
    // per-user decision filter, so another user's reject must still not count as this user's.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BatchLink_LeavesAFaceMarkedAsNotThisPerformerUnlessTheRequestOverridesThatMark(bool administrator)
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var performer = new Performer { Name = "Chosen Performer" };
        var markedFace = new Face { Label = "Marked as someone else" };
        var markedByAnotherUser = new Face { Label = "Marked by another user" };
        context.Performers.Add(performer);
        context.Faces.AddRange(markedFace, markedByAnotherUser);
        await context.SaveChangesAsync(ct);
        context.FaceSuggestionDecisions.AddRange(
            new FaceSuggestionDecision { FaceId = markedFace.Id, PerformerId = performer.Id, UserId = 7, Decision = FaceSuggestionDecisionValues.Reject },
            new FaceSuggestionDecision { FaceId = markedByAnotherUser.Id, PerformerId = performer.Id, UserId = 11, Decision = FaceSuggestionDecisionValues.Reject });
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        SetCurrentUser(scope.PrincipalAccessor, 7, "tester", administrator);
        var controller = CreateController(context, scope.PrincipalAccessor);

        var stale = await controller.BatchLink(new FaceBatchLinkDto(performer.Id, [markedFace.Id, markedByAnotherUser.Id]), ct);

        var staleOutcome = Assert.IsType<FaceBatchLinkResultDto>(Assert.IsType<OkObjectResult>(stale.Result).Value);
        Assert.Equal([markedByAnotherUser.Id], staleOutcome.Linked);
        var skip = Assert.Single(staleOutcome.Skipped);
        Assert.Equal((markedFace.Id, "Face is marked as not this performer."), (skip.FaceId, skip.Reason));
        context.ChangeTracker.Clear();
        Assert.Null((await context.Faces.AsNoTracking().SingleAsync(face => face.Id == markedFace.Id, ct)).PerformerId);
        Assert.Equal(
            FaceSuggestionDecisionValues.Reject,
            (await context.FaceSuggestionDecisions.AsNoTracking().SingleAsync(item => item.FaceId == markedFace.Id && item.UserId == 7, ct)).Decision);

        var overridden = await controller.BatchLink(new FaceBatchLinkDto(performer.Id, [], OverrideRejectFaceIds: [markedFace.Id]), ct);

        Assert.Equal([markedFace.Id], Assert.IsType<FaceBatchLinkResultDto>(Assert.IsType<OkObjectResult>(overridden.Result).Value).Linked);
        context.ChangeTracker.Clear();
        Assert.Equal(performer.Id, (await context.Faces.AsNoTracking().SingleAsync(face => face.Id == markedFace.Id, ct)).PerformerId);
        Assert.Equal(
            FaceSuggestionDecisionValues.Accept,
            (await context.FaceSuggestionDecisions.AsNoTracking().SingleAsync(item => item.FaceId == markedFace.Id && item.UserId == 7, ct)).Decision);
    }

    // Two reviews can run at once, for example one face's review skipping X while another face's review links it. A
    // reject that another request writes while this batch links X was not there when the marks were read, so it
    // is not this batch's to turn into an accept: X ends up linked, but the other review's skip is kept.
    [Fact]
    public async Task BatchLink_KeepsARejectThatAnotherRequestWritesWhileItLinks()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var performer = new Performer { Name = "Chosen Performer" };
        var face = new Face { Label = "Skipped elsewhere meanwhile" };
        context.Performers.Add(performer);
        context.Faces.Add(face);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var written = false;
        context.SavingChanges += (_, _) =>
        {
            if (written || !context.ChangeTracker.Entries<Face>().Any(entry => entry.State == EntityState.Modified))
                return;
            written = true;
            using var other = new CoveContext(scope.Database.CreateOptions(), new CurrentPrincipalAccessor());
            other.FaceSuggestionDecisions.Add(new FaceSuggestionDecision { FaceId = face.Id, PerformerId = performer.Id, UserId = 7, Decision = FaceSuggestionDecisionValues.Reject });
            other.SaveChanges();
        };

        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(context, scope.PrincipalAccessor);

        var result = await controller.BatchLink(new FaceBatchLinkDto(performer.Id, [face.Id]), ct);

        Assert.True(written);
        Assert.Equal([face.Id], Assert.IsType<FaceBatchLinkResultDto>(Assert.IsType<OkObjectResult>(result.Result).Value).Linked);
        context.ChangeTracker.Clear();
        Assert.Equal(
            FaceSuggestionDecisionValues.Reject,
            (await context.FaceSuggestionDecisions.AsNoTracking().SingleAsync(item => item.FaceId == face.Id, ct)).Decision);
    }

    // The skips are saved on their own before anything is linked, so another review reading this user's marks
    // while this batch is still linking already sees them.
    [Fact]
    public async Task BatchLink_SavesTheSkipsBeforeLinkingAnyFace()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var performer = new Performer { Name = "Chosen Performer" };
        var toLink = new Face { Label = "To link" };
        var toSkip = new Face { Label = "To skip" };
        context.Performers.Add(performer);
        context.Faces.AddRange(toLink, toSkip);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var saves = new List<(int Decisions, int Links)>();
        context.SavingChanges += (_, _) =>
        {
            var decisions = context.ChangeTracker.Entries<FaceSuggestionDecision>().Count(entry => entry.State is EntityState.Added or EntityState.Modified);
            var links = context.ChangeTracker.Entries<Face>().Count(entry => entry.State == EntityState.Modified);
            if (decisions + links > 0)
                saves.Add((decisions, links));
        };

        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(context, scope.PrincipalAccessor);

        var result = await controller.BatchLink(new FaceBatchLinkDto(performer.Id, [toLink.Id], [toSkip.Id]), ct);

        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal([(1, 0), (0, 1)], saves);
    }

    [Fact]
    public async Task BatchLink_TakesAFaceBothListedAndOverriddenAsTheOverrideAndRefusesAnOverriddenSkip()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var performer = new Performer { Name = "Chosen Performer" };
        var face = new Face { Label = "Marked as someone else" };
        context.Performers.Add(performer);
        context.Faces.Add(face);
        await context.SaveChangesAsync(ct);
        context.FaceSuggestionDecisions.Add(new FaceSuggestionDecision { FaceId = face.Id, PerformerId = performer.Id, UserId = 7, Decision = FaceSuggestionDecisionValues.Reject });
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(context, scope.PrincipalAccessor);

        // Overriding and skipping the same face contradict each other, so nothing is done.
        var contradictory = await controller.BatchLink(
            new FaceBatchLinkDto(performer.Id, [], RejectFaceIds: [face.Id], OverrideRejectFaceIds: [face.Id]),
            ct);
        Assert.IsType<ValidationProblemDetails>(Assert.IsAssignableFrom<ObjectResult>(contradictory.Result).Value);
        context.ChangeTracker.Clear();
        Assert.Null((await context.Faces.AsNoTracking().SingleAsync(ct)).PerformerId);

        // Listed to link and to override, the face is linked once, as the override.
        var both = await controller.BatchLink(new FaceBatchLinkDto(performer.Id, [face.Id], OverrideRejectFaceIds: [face.Id]), ct);

        var outcome = Assert.IsType<FaceBatchLinkResultDto>(Assert.IsType<OkObjectResult>(both.Result).Value);
        Assert.Equal([face.Id], outcome.Linked);
        Assert.Empty(outcome.Skipped);
        context.ChangeTracker.Clear();
        Assert.Equal(FaceSuggestionDecisionValues.Accept, (await context.FaceSuggestionDecisions.AsNoTracking().SingleAsync(ct)).Decision);
    }

    [Fact]
    public async Task BatchLink_RejectsAnInvalidRequestWithoutChangingAnything()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var performer = new Performer { Name = "Chosen Performer" };
        var face = new Face { Label = "Face" };
        context.Performers.Add(performer);
        context.Faces.Add(face);
        await context.SaveChangesAsync(ct);

        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(context, scope.PrincipalAccessor);

        var overlapping = await controller.BatchLink(new FaceBatchLinkDto(performer.Id, [face.Id], [face.Id]), ct);
        Assert.IsType<ValidationProblemDetails>(Assert.IsAssignableFrom<ObjectResult>(overlapping.Result).Value);

        var unknownPerformer = await controller.BatchLink(new FaceBatchLinkDto(987_654, [face.Id]), ct);
        Assert.IsType<ValidationProblemDetails>(Assert.IsAssignableFrom<ObjectResult>(unknownPerformer.Result).Value);

        var empty = await controller.BatchLink(new FaceBatchLinkDto(performer.Id, []), ct);
        Assert.IsType<ValidationProblemDetails>(Assert.IsAssignableFrom<ObjectResult>(empty.Result).Value);

        scope.PrincipalAccessor.Set(null);
        var anonymousSkip = await controller.BatchLink(new FaceBatchLinkDto(performer.Id, [], [face.Id]), ct);
        Assert.IsType<UnauthorizedResult>(anonymousSkip.Result);

        context.ChangeTracker.Clear();
        Assert.Null((await context.Faces.AsNoTracking().SingleAsync(ct)).PerformerId);
        Assert.Empty(await context.FaceSuggestionDecisions.AsNoTracking().ToListAsync(ct));
    }

    [Fact]
    public async Task PerformerReview_PagesSuggestionsBeforeAnyFaceIsLinkedAndRechecksTheWinner()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var target = new Performer { Name = "Target" };
        var other = new Performer { Name = "Other" };
        context.AddRange(target, other);
        await context.SaveChangesAsync(ct);
        Face Suggested(string label, float confidence) => new()
        {
            Label = label, TopSuggestionLocalPerformerId = target.Id, TopSuggestionPerformerId = -5,
            TopSuggestionPerformerName = target.Name, TopSuggestionConfidence = confidence, TopSuggestionComputedAt = DateTime.UtcNow,
        };
        var first = Suggested("First", 84);
        var second = Suggested("Second", 62);
        var rejected = Suggested("Rejected", 99);
        var ignored = Suggested("Ignored", 90);
        ignored.Ignored = true;
        context.AddRange(first, second, rejected, ignored);
        await context.SaveChangesAsync(ct);
        context.AddRange(
            new FaceSuggestionDecision { FaceId = rejected.Id, PerformerId = target.Id, UserId = 7, Decision = FaceSuggestionDecisionValues.Reject },
            new FaceSuggestionDecision { FaceId = first.Id, PerformerId = target.Id, UserId = 11, Decision = FaceSuggestionDecisionValues.Reject });
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester", administrator: true);
        var controller = CreateController(context, scope.PrincipalAccessor,
            new StubFaceSuggester([new FaceSuggestionDto(other.Id, other.Name, null, 92, "best-match", [])]));
        controller.ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() };

        async Task<PaginatedResponse<FaceReviewItemDto>> Page(string category, int page = 1)
            => Assert.IsType<PaginatedResponse<FaceReviewItemDto>>(Assert.IsType<OkObjectResult>(
                (await controller.GetPerformerReview(target.Id, category, page: page, perPage: 1, cancellationToken: ct)).Result).Value);
        var suggestions = await Page("suggested");
        Assert.Equal(2, suggestions.TotalCount);
        Assert.Equal(first.Id, Assert.Single(suggestions.Items).Face.Id);
        Assert.Null(suggestions.Items[0].Distance);
        Assert.Equal(second.Id, Assert.Single((await Page("suggested", 2)).Items).Face.Id);
        Assert.Equal(rejected.Id, Assert.Single((await Page("rejected")).Items).Face.Id);
        Assert.Empty((await Page("visual")).Items);

        foreach (var category in new[] { "suggested", "review", "visual" })
        {
            var result = await controller.BatchLink(new FaceBatchLinkDto(target.Id, [first.Id]) { ReviewCategory = category }, ct);
            var outcome = Assert.IsType<FaceBatchLinkResultDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
            Assert.Equal(first.Id, Assert.Single(outcome.Skipped).FaceId);
            Assert.Empty(outcome.Linked);
        }
        Assert.Null((await context.Faces.AsNoTracking().SingleAsync(f => f.Id == first.Id, ct)).PerformerId);
    }

    [Fact]
    public async Task PerformerReview_ProtectsAgainstCompetingReferencesAndConflictsAfterThreeRejections()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var target = new Performer { Name = "Target" };
        var other = new Performer { Name = "Other" };
        var face = new Face { Label = "Candidate" };
        var dismissed = Enumerable.Range(1, 3).Select(i => new Performer { Name = $"Rejected {i}" }).ToArray();
        context.AddRange(target, other, face);
        context.Performers.AddRange(dismissed);
        await context.SaveChangesAsync(ct);
        context.FaceSuggestionDecisions.AddRange(dismissed.Select(p => new FaceSuggestionDecision
        {
            FaceId = face.Id, PerformerId = p.Id, UserId = 7, Decision = FaceSuggestionDecisionValues.Reject,
        }));
        await context.SaveChangesAsync(ct);
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        FaceSuggestionDto Match(Performer p) => new(p.Id, p.Name, null, 83, "reference", []);
        var candidates = dismissed.Append(other).Select(Match).ToArray();
        var controller = CreateController(context, scope.PrincipalAccessor, new StubFaceSuggester(candidates));
        var visual = await controller.BatchLink(new FaceBatchLinkDto(target.Id, [face.Id]) { ReviewCategory = "visual" }, ct);
        Assert.Single(Assert.IsType<FaceBatchLinkResultDto>(Assert.IsType<OkObjectResult>(visual.Result).Value).Skipped);

        controller = CreateController(context, scope.PrincipalAccessor, new StubFaceSuggester([
            Match(target) with { Confidence = 91, ConflictGroupId = "pair" },
            Match(other) with { ConflictGroupId = "pair" },
        ]));
        var suggested = await controller.BatchLink(new FaceBatchLinkDto(target.Id, [face.Id]) { ReviewCategory = "suggested" }, ct);
        var skipped = Assert.Single(Assert.IsType<FaceBatchLinkResultDto>(Assert.IsType<OkObjectResult>(suggested.Result).Value).Skipped);
        Assert.Contains("Competing reference", skipped.Reason);
        Assert.Null((await context.Faces.AsNoTracking().SingleAsync(f => f.Id == face.Id, ct)).PerformerId);
    }

    [Fact]
    public async Task PerformerReview_DividesNeighboursByLocalAndExternalSuggestionsBeforePaging()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var target = new Performer { Name = "Target" };
        var other = new Performer { Name = "Other" };
        context.AddRange(target, other);
        await context.SaveChangesAsync(ct);
        var role = new Role { Name = "Limited reviewer" };
        context.Roles.Add(role);
        await context.SaveChangesAsync(ct);
        context.RoleEntityOverrides.Add(new RoleEntityOverride
        {
            RoleId = role.Id, EntityKind = EntityKinds.Performer, EntityId = other.Id.ToString(),
            Effect = "deny", AppliesTo = "read",
        });
        var source = new Face { Performer = target };
        var same = new Face { TopSuggestionPerformerId = -1, TopSuggestionLocalPerformerId = target.Id };
        var unknown = new Face { Label = "Unknown" };
        var external = new Face { TopSuggestionPerformerId = -2, TopSuggestionPerformerName = "Reference" };
        var conflict = new Face { TopSuggestionPerformerId = other.Id, TopSuggestionLocalPerformerId = other.Id };
        var distant = new Face { TopSuggestionPerformerId = other.Id, TopSuggestionLocalPerformerId = other.Id };
        Face[] faces = [source, same, unknown, external, conflict, distant];
        context.Faces.AddRange(faces);
        await context.SaveChangesAsync(ct);
        context.Embeddings.AddRange(faces.Select((face, index) => new Embedding
        {
            HostType = EmbeddingHostType.Face, HostId = face.Id, Kind = "face.review", KindFamily = "face.review",
            Modality = EmbeddingModality.Face, IsSemantic = true, Dim = 3,
            Vector = new Pgvector.Vector(new[] { 1f, face == distant ? 2f : index * 0.05f, 0f }), SourceKey = "ext:ai.faces",
        }));
        await context.SaveChangesAsync(ct);
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(context, scope.PrincipalAccessor);
        controller.ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() };

        async Task<PaginatedResponse<FaceReviewItemDto>> Page(string category, int page = 1)
            => Assert.IsType<PaginatedResponse<FaceReviewItemDto>>(Assert.IsType<OkObjectResult>(
                (await controller.GetPerformerReview(target.Id, category, page: page, perPage: 1, cancellationToken: ct)).Result).Value);
        Assert.Equal(same.Id, Assert.Single((await Page("suggested")).Items).Face.Id);
        var visual = await Page("visual");
        Assert.Equal(1, visual.TotalCount);
        Assert.Equal(unknown.Id, Assert.Single(visual.Items).Face.Id);
        var conflicts = await Page("conflicts");
        Assert.Equal(2, conflicts.TotalCount);
        Assert.Equal("Reference", Assert.Single(conflicts.Items).Face.TopSuggestion?.PerformerName);
        Assert.Equal(conflict.Id, Assert.Single((await Page("conflicts", 2)).Items).Face.Id);

        // A conflict hidden by a performer rule must not become an ordinary bulk candidate.
        scope.PrincipalAccessor.Set(new CovePrincipal
        {
            UserId = 7, Username = "tester", Kind = PrincipalKind.User,
            Roles = new HashSet<string> { role.Name },
            Permissions = new HashSet<string> { PermissionKeys.FacesRead, PermissionKeys.FacesWrite, PermissionKeys.PerformersRead },
            ReadRestrictedEntityKinds = new HashSet<string> { EntityKinds.Performer },
        });
        var evidence = CreateController(context, scope.PrincipalAccessor, new StubFaceSuggester([
            new FaceSuggestionDto(other.Id, other.Name, null, 95, "hidden", []),
            new FaceSuggestionDto(target.Id, target.Name, null, 85, "visible", []),
        ]));
        var result = await evidence.GetSuggestions(conflict.Id, cancellationToken: ct);
        var visible = Assert.IsAssignableFrom<IReadOnlyList<FaceSuggestionDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(target.Id, Assert.Single(visible).PerformerId);
        Assert.Null(await ReadTopSuggestionNameAsync(controller, conflict.Id));
        Assert.Equal("Reference", await ReadTopSuggestionNameAsync(controller, external.Id));
        var limited = await Page("conflicts");
        Assert.Equal(1, limited.TotalCount);
        Assert.Equal(external.Id, Assert.Single(limited.Items).Face.Id);
        Assert.Equal(1, (await Page("visual")).TotalCount);
        Assert.IsType<NotFoundResult>((await controller.GetPerformerReview(other.Id, cancellationToken: ct)).Result);

        scope.PrincipalAccessor.Set(new CovePrincipal
        {
            UserId = 7, Username = "tester", Kind = PrincipalKind.User,
            Roles = new HashSet<string>(), Permissions = new HashSet<string> { PermissionKeys.FacesRead },
        });
        var noPerformerRead = await evidence.GetSuggestions(conflict.Id, cancellationToken: ct);
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<FaceSuggestionDto>>(Assert.IsType<OkObjectResult>(noPerformerRead.Result).Value));
    }

    // The faces list filter dialog can exclude performers and choose a match mode for both performer criteria.
    // The list used to read only the included ids and treat them as "includes", so a filter that only excluded
    // a performer was dropped and a match mode had no effect.
    [Fact]
    public async Task List_AppliesTheMatchModeAndExcludedPerformersOfBothPerformerCriteria()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var first = new Performer { Name = "First" };
        var second = new Performer { Name = "Second" };
        context.Performers.AddRange(first, second);
        await context.SaveChangesAsync(ct);
        var suggestsFirst = new Face { Label = "Suggests first", TopSuggestionPerformerId = first.Id, TopSuggestionLocalPerformerId = first.Id, TopSuggestionPerformerName = first.Name, TopSuggestionConfidence = 90, TopSuggestionComputedAt = DateTime.UtcNow };
        var suggestsSecond = new Face { Label = "Suggests second", TopSuggestionPerformerId = second.Id, TopSuggestionLocalPerformerId = second.Id, TopSuggestionPerformerName = second.Name, TopSuggestionConfidence = 80, TopSuggestionComputedAt = DateTime.UtcNow };
        var suggestsExternal = new Face { Label = "Suggests an external performer", TopSuggestionPerformerId = 900_000, TopSuggestionPerformerName = "External", TopSuggestionConfidence = 70, TopSuggestionComputedAt = DateTime.UtcNow };
        var linkedFirst = new Face { Label = "Linked first", PerformerId = first.Id };
        var linkedSecond = new Face { Label = "Linked second", PerformerId = second.Id };
        context.Faces.AddRange(suggestsFirst, suggestsSecond, suggestsExternal, linkedFirst, linkedSecond);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester", administrator: true);
        var controller = new FacesController(context, new EmbeddingService(context, []), new StubBlobService(),
            new FacePerformerPropagationService(context), [], NullLogger<FacesController>.Instance, [],
            principalAccessor: scope.PrincipalAccessor);

        async Task<string[]> ListLabelsAsync(
            string? performerIds = null, string? performersModifier = null, string? performerExcludes = null,
            string? topSuggestionPerformerIds = null, string? topSuggestionPerformersModifier = null, string? topSuggestionPerformerExcludes = null)
        {
            var result = await controller.List(
                performerIds: performerIds,
                performersModifier: performersModifier,
                performerExcludes: performerExcludes,
                topSuggestionPerformerIds: topSuggestionPerformerIds,
                topSuggestionPerformersModifier: topSuggestionPerformersModifier,
                topSuggestionPerformerExcludes: topSuggestionPerformerExcludes,
                sort: "label",
                cancellationToken: ct);
            var page = Assert.IsType<PaginatedResponse<FaceDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
            return page.Items.Select(face => face.Label!).ToArray();
        }

        Assert.Equal(["Suggests an external performer", "Suggests second"], await ListLabelsAsync(topSuggestionPerformerExcludes: $"{first.Id}"));
        Assert.Equal(["Suggests an external performer", "Suggests second"], await ListLabelsAsync(topSuggestionPerformerIds: $"{first.Id}", topSuggestionPerformersModifier: "EXCLUDES"));
        Assert.Equal(["Suggests first"], await ListLabelsAsync(topSuggestionPerformerIds: $"{first.Id}", topSuggestionPerformersModifier: "includes_all"));
        Assert.Equal(["Suggests second"], await ListLabelsAsync(topSuggestionPerformerIds: $"{first.Id},{second.Id}", topSuggestionPerformerExcludes: $"{first.Id}"));
        Assert.Equal(["Suggests an external performer"], await ListLabelsAsync(topSuggestionPerformersModifier: "IS_NULL"));
        Assert.Equal(["Suggests first", "Suggests second"], await ListLabelsAsync(topSuggestionPerformersModifier: "NOT_NULL"));

        Assert.Equal(["Linked second", "Suggests an external performer", "Suggests first", "Suggests second"], await ListLabelsAsync(performerExcludes: $"{first.Id}"));
        Assert.Equal(["Linked first", "Linked second"], await ListLabelsAsync(performersModifier: "NOT_NULL"));
        Assert.Equal(["Linked first"], await ListLabelsAsync(performerIds: $"{first.Id}"));
        Assert.Equal(["Suggests an external performer", "Suggests first", "Suggests second"], await ListLabelsAsync(performersModifier: "IS_NULL"));
        Assert.Equal(["Linked first"], await ListLabelsAsync(performerIds: $"{first.Id}", performersModifier: "SOMETHING_ELSE"));

        // A match mode with no performers is no filter at all; in particular it must not narrow the list to faces
        // that have a top suggestion.
        string[] everyFace = ["Linked first", "Linked second", "Suggests an external performer", "Suggests first", "Suggests second"];
        Assert.Equal(everyFace, await ListLabelsAsync(topSuggestionPerformersModifier: "EXCLUDES"));
        Assert.Equal(everyFace, await ListLabelsAsync(performersModifier: "INCLUDES"));
    }

    [Fact]
    public async Task SearchFindsUnlinkedFacesByTheirTopSuggestion()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var performer = new Performer { Name = "Sample Person", Aliases = [new PerformerAlias { Alias = "Other Alias" }] };
        context.Performers.Add(performer);
        await context.SaveChangesAsync(ct);
        Face Suggested(string label, int performerId, int? localPerformerId, string name) => new()
        {
            Label = label,
            TopSuggestionPerformerId = performerId,
            TopSuggestionLocalPerformerId = localPerformerId,
            TopSuggestionPerformerName = name,
            TopSuggestionConfidence = 90,
            TopSuggestionComputedAt = DateTime.UtcNow,
        };
        var suggested = Suggested("face-1", performer.Id, performer.Id, performer.Name);
        var rejected = Suggested("face-2", performer.Id, performer.Id, performer.Name);
        var external = Suggested("face-3", -5, null, "External Person");
        var linked = new Face { Label = "face-4", PerformerId = performer.Id };
        var unrelated = new Face { Label = "Unrelated" };
        context.Faces.AddRange(suggested, rejected, external, linked, unrelated);
        await context.SaveChangesAsync(ct);
        context.FaceSuggestionDecisions.Add(new FaceSuggestionDecision
        {
            FaceId = rejected.Id,
            PerformerId = performer.Id,
            UserId = 7,
            Decision = FaceSuggestionDecisionValues.Reject,
        });
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester", administrator: true);

        async Task<string[]> SearchAsync(string search)
        {
            var (items, total) = await new FaceRepository(context).FindAsync(null, new FindFilter { Q = search, Sort = "label" }, ct);
            Assert.Equal(items.Count, total);
            return items.Select(face => face.Label!).ToArray();
        }

        Assert.Equal(["face-1", "face-4"], await SearchAsync("sample person"));
        Assert.Equal(["face-1", "face-4"], await SearchAsync("other alias"));
        Assert.Equal(["face-3"], await SearchAsync("external"));
        Assert.Equal(["face-1", "face-3", "face-4"], await SearchAsync("person"));
        Assert.Equal(["Unrelated"], await SearchAsync("unrelated"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectingALocalPerformerKeepsTheStoredSuggestionForOtherUsers(bool batch)
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var performer = new Performer { Name = "Sample Person" };
        context.Performers.Add(performer);
        await context.SaveChangesAsync(ct);
        var face = SuggestedFace("Suggested", performer);
        context.Faces.Add(face);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = new FacesController(context, new EmbeddingService(context, []), new StubBlobService(),
            new FacePerformerPropagationService(context), [], NullLogger<FacesController>.Instance, [],
            principalAccessor: scope.PrincipalAccessor, suggestionMaintenance: new FaceTopSuggestionService(context, []));

        if (batch)
            await controller.BatchLink(new FaceBatchLinkDto(performer.Id, [], [face.Id]), ct);
        else
            await controller.RecordSuggestionDecision(face.Id, new FaceSuggestionDecisionDto(performer.Id, FaceSuggestionDecisionValues.Reject), ct);

        Assert.Equal(1, await context.FaceSuggestionDecisions.CountAsync(ct));
        Assert.Null(await ReadTopSuggestionNameAsync(controller, face.Id));
        SetCurrentUser(scope.PrincipalAccessor, 11, "other");
        Assert.Equal("Sample Person", await ReadTopSuggestionNameAsync(controller, face.Id));
    }

    [Fact]
    public async Task ListAndSearchHideSuggestedPerformersTheUserCannotRead()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var performer = new Performer { Name = "Sample Person" };
        context.Performers.Add(performer);
        await context.SaveChangesAsync(ct);
        var local = SuggestedFace("Local", performer);
        var external = SuggestedFace("External", performer);
        external.TopSuggestionPerformerId = -5;
        external.TopSuggestionLocalPerformerId = null;
        external.TopSuggestionPerformerName = "External Person";
        external.TopSuggestionConfidence = 80;
        // Saved first, so that it comes before the hidden suggestion only when both sort as having none.
        context.Faces.Add(new Face { Label = "None" });
        await context.SaveChangesAsync(ct);
        context.Faces.AddRange(local, external);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        var controller = CreateController(context, scope.PrincipalAccessor);

        async Task<(string, string?)[]> SearchAsync(string? search)
        {
            var result = await controller.FindPost(new FilteredQueryRequest<FaceFilter> { FindFilter = new FindFilter { Q = search, Sort = "label" } }, ct);
            var page = Assert.IsType<PaginatedResponse<FaceDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
            return page.Items.Select(item => (item.Label!, item.TopSuggestion?.PerformerName)).ToArray();
        }

        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        Assert.Equal([("External", "External Person"), ("Local", "Sample Person")], await SearchAsync("person"));

        scope.PrincipalAccessor.Set(new CovePrincipal
        {
            UserId = 7,
            Username = "tester",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            Permissions = new HashSet<string>([PermissionKeys.FacesRead, PermissionKeys.ImagesRead, PermissionKeys.VideosRead], StringComparer.OrdinalIgnoreCase),
        });
        Assert.Equal([("External", "External Person"), ("Local", null), ("None", null)], await SearchAsync(null));
        Assert.Equal([("External", "External Person")], await SearchAsync("person"));
        Assert.Null(await ReadTopSuggestionNameAsync(controller, local.Id));
        Assert.Equal("External Person", await ReadTopSuggestionNameAsync(controller, external.Id));

        // Neither the filters nor the order of the default sort may tell which face has the hidden suggestion.
        async Task<string[]> ListAsync(FaceFilter filter)
            => (await new FaceRepository(context).FindAsync(filter, new FindFilter { Sort = "suggestion_confidence" }, ct)).Items.Select(face => face.Label!).ToArray();
        Assert.Equal(["External"], await ListAsync(new FaceFilter { HasSuggestionCriterion = new BoolCriterion { Value = true } }));
        Assert.Equal(["None", "Local"], await ListAsync(new FaceFilter { HasSuggestionCriterion = new BoolCriterion { Value = false } }));
        Assert.Equal(["External"], await ListAsync(new FaceFilter { MinSuggestionConfidence = 50 }));
        Assert.Equal(["External", "None", "Local"], await ListAsync(new FaceFilter()));

        // The order with the check is the order without it when nothing is hidden, and it keeps the linked performer.
        scope.PrincipalAccessor.Set(new CovePrincipal
        {
            UserId = 7,
            Username = "tester",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            Permissions = new HashSet<string>([PermissionKeys.All], StringComparer.OrdinalIgnoreCase),
            ReadRestrictedEntityKinds = new HashSet<string> { EntityKinds.Performer },
        });
        context.Faces.Add(new Face { Label = "Linked", PerformerId = performer.Id });
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        Assert.Equal(["Local", "External", "None", "Linked"], await ListAsync(new FaceFilter()));
        var (faces, _) = await new FaceRepository(context).FindAsync(null, new FindFilter { Sort = "suggestion_confidence" }, ct);
        Assert.Equal("Sample Person", faces[^1].Performer?.Name);
    }

    [Fact]
    public async Task BatchLinkTopSuggestion_SkipsAPerformerTheUserCannotRead()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var performer = new Performer { Name = "Sample Person" };
        context.Performers.Add(performer);
        await context.SaveChangesAsync(ct);
        var face = SuggestedFace("Suggested", performer);
        context.Faces.Add(face);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        scope.PrincipalAccessor.Set(new CovePrincipal
        {
            UserId = 7,
            Username = "tester",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            Permissions = new HashSet<string>([PermissionKeys.FacesRead, PermissionKeys.FacesWrite], StringComparer.OrdinalIgnoreCase),
        });
        var controller = CreateController(context, scope.PrincipalAccessor,
            new StubFaceSuggester([new FaceSuggestionDto(performer.Id, performer.Name, null, 90, "match", [])]));

        var result = await controller.BatchLinkTopSuggestion(new FaceBatchLinkTopSuggestionDto([face.Id]), ct);

        var outcome = Assert.IsType<FaceBatchOperationResultDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Empty(outcome.Succeeded);
        Assert.Equal("No linkable top suggestion was available.", Assert.Single(outcome.Skipped).Reason);

        // A visible reference match that competes with the hidden performer is linked, not merged with the hidden one.
        var handler = new StubDecisionHandler(context) { LinkTo = performer.Id };
        context.ChangeTracker.Clear();
        await context.Faces.ExecuteUpdateAsync(setters => setters
            .SetProperty(item => item.TopSuggestionPerformerId, -5)
            .SetProperty(item => item.TopSuggestionLocalPerformerId, (int?)null), ct);
        controller = new FacesController(context, new EmbeddingService(context, []), new StubBlobService(),
            new FacePerformerPropagationService(context), [], NullLogger<FacesController>.Instance,
            [new StubFaceSuggester([
                new FaceSuggestionDto(-5, "Reference", null, 95, "match", [], ConflictGroupId: "group"),
                new FaceSuggestionDto(performer.Id, performer.Name, null, 90, "match", [], ConflictGroupId: "group"),
            ])],
            principalAccessor: scope.PrincipalAccessor, faceSuggestionDecisionHandlers: [handler]);
        await controller.BatchLinkTopSuggestion(new FaceBatchLinkTopSuggestionDto([face.Id], LinkConflicting: true, MergeConflicting: true), ct);
        var request = Assert.Single(handler.Requests);
        Assert.Equal((-5, FaceSuggestionDecisionValues.Accept), (request.PerformerId, request.Decision));
    }

    private static Face SuggestedFace(string label, Performer performer) => new()
    {
        Label = label,
        TopSuggestionPerformerId = performer.Id,
        TopSuggestionLocalPerformerId = performer.Id,
        TopSuggestionPerformerName = performer.Name,
        TopSuggestionConfidence = 90,
        TopSuggestionComputedAt = DateTime.UtcNow,
    };

    private static async Task<string?> ReadTopSuggestionNameAsync(FacesController controller, int faceId)
    {
        var result = await controller.GetById(faceId, TestContext.Current.CancellationToken);
        return Assert.IsType<FaceDto>(Assert.IsType<OkObjectResult>(result.Result).Value).TopSuggestion?.PerformerName;
    }

    [Fact]
    public async Task SearchByRelevancePutsLinkedFacesBeforeNewerSuggestedOnes()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var performer = new Performer { Name = "Sample Person" };
        context.Performers.Add(performer);
        await context.SaveChangesAsync(ct);
        context.Faces.Add(new Face { Label = "Linked", PerformerId = performer.Id });
        await context.SaveChangesAsync(ct);
        context.Faces.AddRange(Enumerable.Range(1, 7).Select(index => new Face
        {
            Label = $"Suggested {index}",
            TopSuggestionPerformerId = performer.Id,
            TopSuggestionLocalPerformerId = performer.Id,
            TopSuggestionPerformerName = performer.Name,
            TopSuggestionConfidence = 90,
            TopSuggestionComputedAt = DateTime.UtcNow,
        }));
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester", administrator: true);

        var (items, total) = await new FaceRepository(context).FindAsync(null, new FindFilter { Q = "sample person", PerPage = 6 }, ct);

        Assert.Equal(8, total);
        Assert.Equal("Linked", items[0].Label);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SuggestionConfidenceSortGroupsByShownPercentThenPerformerAndFaceId(bool filtered)
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        static Face Suggested(int id, string name, int performerId, float confidence) => new()
        {
            Id = id,
            TopSuggestionPerformerId = performerId,
            TopSuggestionPerformerName = name,
            TopSuggestionConfidence = confidence,
            UpdatedAt = DateTime.UtcNow.AddMinutes(id),
        };
        context.Faces.AddRange(
            Suggested(1, "Beth", 1, 99.4f),
            Suggested(2, "Alice", 2, 98.5f),
            Suggested(3, "Alice", 3, 99f),
            Suggested(4, "Alice", 2, 99f),
            Suggested(5, "Alice", 2, 99f),
            Suggested(6, "Alice", 2, 98.4f));
        await context.SaveChangesAsync(ct);

        var filter = filtered ? new FaceFilter { MinSuggestionConfidence = 90 } : null;
        var (items, _) = await new FaceRepository(context).FindAsync(filter, new FindFilter { Sort = "suggestion_confidence" }, ct);
        Assert.Equal([2, 4, 5, 3, 1, 6], items.Select(face => face.Id));
    }

    [Fact]
    public async Task List_FiltersSuggestionConfidenceAsTheWholePercentTheCardsShow()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var performer = new Performer { Name = "Suggested" };
        context.Performers.Add(performer);
        await context.SaveChangesAsync(ct);
        Face Suggested(string label, float confidence) => new()
        {
            Label = label,
            TopSuggestionPerformerId = performer.Id,
            TopSuggestionLocalPerformerId = performer.Id,
            TopSuggestionPerformerName = performer.Name,
            TopSuggestionConfidence = confidence,
            TopSuggestionComputedAt = DateTime.UtcNow,
        };
        context.Faces.AddRange(
            Suggested("a 0.4", 0.4f),
            Suggested("b 1", 1f),
            Suggested("c 40", 40f),
            Suggested("d 90", 90f),
            Suggested("e 90.4", 90.4f),
            Suggested("f 92.4", 92.4f),
            Suggested("g 92.5", 92.5f));
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester", administrator: true);
        var controller = new FacesController(context, new EmbeddingService(context, []), new StubBlobService(),
            new FacePerformerPropagationService(context), [], NullLogger<FacesController>.Instance, [],
            principalAccessor: scope.PrincipalAccessor);

        async Task<string[]> ListLabelsAsync(string? modifier, float value, float? value2 = null, float? minSuggestionConfidence = null)
        {
            var result = await controller.List(
                suggestionConfidence: value,
                suggestionConfidence2: value2,
                suggestionConfidenceModifier: modifier,
                minSuggestionConfidence: minSuggestionConfidence,
                sort: "label",
                cancellationToken: ct);
            var page = Assert.IsType<PaginatedResponse<FaceDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
            return page.Items.Select(face => face.Label!).ToArray();
        }

        // The criterion is entered in percent, so 1 means one percent rather than a 0..1 fraction of a hundred.
        // (Stored suggestions start at 30%, so no card shows the rows below 1; they pin down the API's reading.)
        Assert.Equal(["b 1", "c 40", "d 90", "e 90.4", "f 92.4", "g 92.5"], await ListLabelsAsync("GREATER_THAN", 0.8f));
        Assert.Equal(["a 0.4"], await ListLabelsAsync("LESS_THAN", 1));
        Assert.Equal(["b 1", "c 40", "d 90", "e 90.4", "f 92.4", "g 92.5"], await ListLabelsAsync("GREATER_THAN", 0.5f));
        // Greater than is strict, like less than.
        Assert.Equal(["c 40", "d 90", "e 90.4", "f 92.4", "g 92.5"], await ListLabelsAsync("GREATER_THAN", 1));
        // Every mode compares the whole percent a card shows: 90.4 shows as 90%, 92.4 as 92% and 92.5 as 93%.
        Assert.Equal(["f 92.4", "g 92.5"], await ListLabelsAsync("GREATER_THAN", 90));
        Assert.Equal(["f 92.4"], await ListLabelsAsync("EQUALS", 92));
        Assert.Equal(["d 90", "e 90.4"], await ListLabelsAsync("EQUALS", 90));
        Assert.Empty(await ListLabelsAsync("EQUALS", 92.5f));
        Assert.Equal(["a 0.4", "b 1", "c 40", "f 92.4", "g 92.5"], await ListLabelsAsync("NOT_EQUALS", 90));
        Assert.Equal(["a 0.4", "b 1", "c 40", "d 90", "e 90.4", "f 92.4"], await ListLabelsAsync("LESS_THAN", 93));
        Assert.Equal(["a 0.4", "b 1", "c 40"], await ListLabelsAsync("LESS_THAN", 90));
        Assert.Equal(["d 90", "e 90.4", "f 92.4"], await ListLabelsAsync("BETWEEN", 92, 90));
        Assert.Equal(["a 0.4", "b 1", "c 40", "g 92.5"], await ListLabelsAsync("NOT_BETWEEN", 90, 92));
        Assert.Equal(["a 0.4", "b 1", "c 40", "d 90", "e 90.4", "f 92.4", "g 92.5"], await ListLabelsAsync("NOT_EQUALS", 92.5f));
        Assert.Equal(["d 90", "e 90.4"], await ListLabelsAsync("BETWEEN", 89.5f, 91.5f));
        Assert.Equal(["a 0.4", "b 1", "c 40", "d 90", "e 90.4"], await ListLabelsAsync("LESS_THAN", 91.5f));
        // Equality compares its value alone, even when a second value is sent.
        Assert.Equal(["d 90", "e 90.4"], await ListLabelsAsync("EQUALS", 90, 95));
        Assert.Equal(["a 0.4", "b 1", "c 40", "f 92.4", "g 92.5"], await ListLabelsAsync("NOT_EQUALS", 90, 95));
        // Without a modifier the value is a strict lower bound, and a between without its second value filters nothing.
        Assert.Equal(["f 92.4", "g 92.5"], await ListLabelsAsync(null, 90));
        Assert.Equal(["a 0.4", "b 1", "c 40", "d 90", "e 90.4", "f 92.4", "g 92.5"], await ListLabelsAsync("BETWEEN", 90));
        // The older minSuggestionConfidence parameter still reads a value of at most 1 as a fraction.
        Assert.Equal(["d 90", "e 90.4", "f 92.4", "g 92.5"], await ListLabelsAsync("GREATER_THAN", 0, minSuggestionConfidence: 0.9f));
    }

    [Fact]
    public async Task GetSimilar_MarksFacesTheUserRejectedForTheSourcePerformer()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var performer = new Performer { Name = "Chosen Performer" };
        var otherPerformer = new Performer { Name = "Other Performer" };
        context.Performers.AddRange(performer, otherPerformer);
        var source = new Face { Label = "Source", Performer = performer };
        var rejected = new Face { Label = "Rejected" };
        var rejectedForOther = new Face { Label = "Rejected for another performer" };
        var rejectedByOtherUser = new Face { Label = "Rejected by another user" };
        var candidate = new Face { Label = "Candidate" };
        Face[] faces = [source, rejected, rejectedForOther, rejectedByOtherUser, candidate];
        context.Faces.AddRange(faces);
        await context.SaveChangesAsync(ct);
        for (var index = 0; index < faces.Length; index++)
        {
            context.Embeddings.Add(new Embedding
            {
                HostType = EmbeddingHostType.Face,
                HostId = faces[index].Id,
                Kind = "face.arcface",
                KindFamily = "face.arcface",
                Modality = EmbeddingModality.Face,
                IsSemantic = true,
                Dim = 3,
                Vector = new Pgvector.Vector(new[] { 1f, index * 0.05f, 0f }),
                SourceKey = "ext:ai.faces",
            });
        }
        context.FaceSuggestionDecisions.AddRange(
            new FaceSuggestionDecision { FaceId = rejected.Id, PerformerId = performer.Id, UserId = 7, Decision = FaceSuggestionDecisionValues.Reject },
            new FaceSuggestionDecision { FaceId = rejectedForOther.Id, PerformerId = otherPerformer.Id, UserId = 7, Decision = FaceSuggestionDecisionValues.Reject },
            new FaceSuggestionDecision { FaceId = rejectedByOtherUser.Id, PerformerId = performer.Id, UserId = 11, Decision = FaceSuggestionDecisionValues.Reject });
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(context, scope.PrincipalAccessor);
        controller.ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() };

        var result = await controller.GetSimilar(source.Id, "face.arcface", null, null, null, null, null, null, null, null, 1, 10, 10, cancellationToken: ct);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var page = Assert.IsType<PaginatedResponse<FaceSimilarDto>>(ok.Value);
        Assert.Equal(4, page.Items.Count);
        Assert.Equal([rejected.Id], page.Items.Where(item => item.RejectedForSourcePerformer).Select(item => item.Id));

        // The filter applies before paging, so hiding the marked face moves the next candidate onto the first page.
        var hidden = Assert.IsType<PaginatedResponse<FaceSimilarDto>>(Assert.IsType<OkObjectResult>(
            (await controller.GetSimilar(source.Id, "face.arcface", null, "distance", "asc", null, markedNotPerformer: false, perPage: 1, k: 10, cancellationToken: ct)).Result).Value);
        Assert.Equal(3, hidden.TotalCount);
        Assert.Equal([rejectedForOther.Id], hidden.Items.Select(item => item.Id));
        Assert.DoesNotContain(hidden.Items, item => item.RejectedForSourcePerformer);

        var onlyMarked = Assert.IsType<PaginatedResponse<FaceSimilarDto>>(Assert.IsType<OkObjectResult>(
            (await controller.GetSimilar(source.Id, "face.arcface", null, null, null, null, markedNotPerformer: true, k: 10, cancellationToken: ct)).Result).Value);
        Assert.Equal([rejected.Id], onlyMarked.Items.Select(item => item.Id));
        Assert.True(onlyMarked.Items.Single().RejectedForSourcePerformer);

        // An administrator bypasses the per-user decision filter, and still sees only their own marks.
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester", administrator: true);
        var adminMarked = Assert.IsType<PaginatedResponse<FaceSimilarDto>>(Assert.IsType<OkObjectResult>(
            (await controller.GetSimilar(source.Id, "face.arcface", null, null, null, null, markedNotPerformer: true, k: 10, cancellationToken: ct)).Result).Value);
        Assert.Equal([rejected.Id], adminMarked.Items.Select(item => item.Id));

        // An unlinked source face has no performer to be marked against, so nothing is marked.
        var fromUnlinked = Assert.IsType<PaginatedResponse<FaceSimilarDto>>(Assert.IsType<OkObjectResult>(
            (await controller.GetSimilar(candidate.Id, "face.arcface", null, null, null, null, markedNotPerformer: false, k: 10, cancellationToken: ct)).Result).Value);
        Assert.Equal(4, fromUnlinked.TotalCount);
        Assert.DoesNotContain(fromUnlinked.Items, item => item.RejectedForSourcePerformer);
    }

    private static FacesController CreateController(CoveContext context, CurrentPrincipalAccessor principalAccessor, params IFaceSuggester[] suggesters)
        => CreateController(context, principalAccessor, eventBus: null, suggesters);

    private static FacesController CreateController(CoveContext context, CurrentPrincipalAccessor principalAccessor, IEventBus? eventBus, params IFaceSuggester[] suggesters)
        => CreateController(context, principalAccessor, eventBus, serviceExchange: null, suggesters);

    private static FacesController CreateController(CoveContext context, CurrentPrincipalAccessor principalAccessor, IEventBus? eventBus, Cove.Plugins.IExtensionServiceExchange? serviceExchange, params IFaceSuggester[] suggesters)
    {
        var embeddingService = new EmbeddingService(context, []);
        return new FacesController(
            context,
            embeddingService,
            new StubBlobService(),
            new FacePerformerPropagationService(context),
            [],
            NullLogger<FacesController>.Instance,
            suggesters,
            principalAccessor,
            serviceExchange: serviceExchange,
            eventBus: eventBus);
    }

    // #1090: a face's card showed the suggestion stored when it was first analysed while its page, ranking afresh,
    // showed the right performer. Opening the page brings the stored one up to date, except where the difference
    // is only this user's own rejection of the stored match.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetSuggestions_RecomputesAStoredTopSuggestionThePageNoLongerAgreesWith(bool storedMatchRejected)
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var stale = new Performer { Name = "Stale" };
        var current = new Performer { Name = "Current" };
        context.AddRange(stale, current);
        await context.SaveChangesAsync(ct);
        var face = new Face
        {
            TopSuggestionPerformerId = stale.Id, TopSuggestionLocalPerformerId = stale.Id, TopSuggestionPerformerName = stale.Name,
            TopSuggestionConfidence = 41, TopSuggestionComputedAt = DateTime.UtcNow.AddDays(-30),
        };
        context.Add(face);
        await context.SaveChangesAsync(ct);
        if (storedMatchRejected)
        {
            context.Add(new FaceSuggestionDecision { FaceId = face.Id, PerformerId = stale.Id, UserId = 7, Decision = FaceSuggestionDecisionValues.Reject });
            await context.SaveChangesAsync(ct);
        }
        context.ChangeTracker.Clear();
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester", administrator: true);
        // The shared computation ignores rejections, so it still ranks the stale performer first when rejected.
        var suggester = new StubFaceSuggester(storedMatchRejected
            ? [new FaceSuggestionDto(stale.Id, stale.Name, null, 41, "match", []), new FaceSuggestionDto(current.Id, current.Name, null, 30, "match", [])]
            : [new FaceSuggestionDto(current.Id, current.Name, null, 90, "match", [])]);
        var controller = new FacesController(context, new EmbeddingService(context, []), new StubBlobService(),
            new FacePerformerPropagationService(context), [], NullLogger<FacesController>.Instance, [suggester],
            principalAccessor: scope.PrincipalAccessor, suggestionMaintenance: new FaceTopSuggestionService(context, [suggester]));

        var page = Assert.IsAssignableFrom<IReadOnlyList<FaceSuggestionDto>>(
            Assert.IsType<OkObjectResult>((await controller.GetSuggestions(face.Id, cancellationToken: ct)).Result).Value);

        Assert.Equal(current.Id, page[0].PerformerId);
        var stored = await context.Faces.AsNoTracking().SingleAsync(f => f.Id == face.Id, ct);
        Assert.Equal(storedMatchRejected ? stale.Id : current.Id, stored.TopSuggestionPerformerId);
        Assert.Equal(storedMatchRejected ? 41 : 90, stored.TopSuggestionConfidence);
    }

    // A link change is recorded when it is applied and the affected faces are re-scored afterwards, together. Only
    // the faces the provider names are re-scored, in place, and only those whose suggestion was computed before:
    // the materializer computes the rest, and linked faces carry no suggestion.
    [Fact]
    public async Task LinkChangesReScoreOnlyTheComputedUnlinkedFacesTheProviderNames()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var stale = new Performer { Name = "Stale" };
        var current = new Performer { Name = "Current" };
        context.AddRange(stale, current);
        await context.SaveChangesAsync(ct);
        var computedAt = DateTime.UtcNow.AddDays(-1);
        Face Stored() => new()
        {
            TopSuggestionPerformerId = stale.Id, TopSuggestionLocalPerformerId = stale.Id, TopSuggestionPerformerName = stale.Name,
            TopSuggestionConfidence = 40, TopSuggestionComputedAt = computedAt,
        };
        var changed = new Face();
        var named = Stored();
        var notNamed = Stored();
        var uncomputed = new Face();
        var linked = new Face { PerformerId = stale.Id };
        context.AddRange(changed, named, notNamed, uncomputed, linked);
        await context.SaveChangesAsync(ct);

        var log = new FaceLinkChangeLog();
        await new FacePerformerPropagationService(context, linkChanges: log).ApplyLinkChangeAsync(changed.Id, null, current.Id, ct);
        changed.PerformerId = current.Id;
        await context.SaveChangesAsync(ct);
        var exchange = new Cove.Plugins.ExtensionServiceExchange();
        var impact = new StubLinkImpact([changed.Id, named.Id, uncomputed.Id, linked.Id]);
        exchange.Publish<IFaceLinkImpactProvider>("test", impact);
        var suggester = new StubFaceSuggester([new FaceSuggestionDto(current.Id, current.Name, null, 90, "match", [])]);

        var refreshed = await new FaceTopSuggestionService(context, [suggester], exchange).RefreshAfterLinkChangesAsync(log.TakeAll(), ct);

        Assert.Equal(1, refreshed);
        Assert.Equal([new FaceLinkChange(changed.Id, null, current.Id)], impact.Changes);
        Assert.Empty(log.TakeAll());
        var faces = await context.Faces.AsNoTracking().ToDictionaryAsync(f => f.Id, ct);
        Assert.Equal(current.Id, faces[named.Id].TopSuggestionPerformerId);
        Assert.Equal(90, faces[named.Id].TopSuggestionConfidence);
        Assert.Equal(stale.Id, faces[notNamed.Id].TopSuggestionPerformerId);
        Assert.Null(faces[uncomputed.Id].TopSuggestionComputedAt);
        Assert.Null(faces[linked.Id].TopSuggestionComputedAt);
    }

    private sealed class StubLinkImpact(IReadOnlyCollection<int> faceIds) : IFaceLinkImpactProvider
    {
        public List<FaceLinkChange> Changes { get; } = [];

        public Task<IReadOnlyCollection<int>> FindFacesToRescoreAsync(IReadOnlyCollection<FaceLinkChange> changes, CancellationToken cancellationToken = default)
        {
            Changes.AddRange(changes);
            return Task.FromResult(faceIds);
        }
    }

    // The faces list shows the stored top match. When ranking afresh puts another performer first, bulk linking
    // must not link that other performer behind the user's back.
    [Fact]
    public async Task BatchLinkTopSuggestion_SkipsFacesWhoseTopMatchIsNoLongerTheOneTheListShowed()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var shown = new Performer { Name = "Shown Performer" };
        var current = new Performer { Name = "Current Performer" };
        context.AddRange(shown, current);
        await context.SaveChangesAsync(ct);
        var changed = new Face { Label = "Changed", TopSuggestionPerformerId = shown.Id, TopSuggestionLocalPerformerId = shown.Id, TopSuggestionPerformerName = shown.Name, TopSuggestionComputedAt = DateTime.UtcNow };
        var unchanged = new Face { Label = "Unchanged", TopSuggestionPerformerId = current.Id, TopSuggestionLocalPerformerId = current.Id, TopSuggestionPerformerName = current.Name, TopSuggestionComputedAt = DateTime.UtcNow };
        // A reference match shown under its reference id, now resolved to the same local performer, is the same match.
        var resolved = new Face { Label = "Resolved", TopSuggestionPerformerId = -5, TopSuggestionLocalPerformerId = current.Id, TopSuggestionPerformerName = current.Name, TopSuggestionComputedAt = DateTime.UtcNow };
        var notComputed = new Face { Label = "Not computed" };
        // The user rejected the stored match, so their list already showed something else for this face.
        var rejectedShown = new Face { Label = "Rejected shown", TopSuggestionPerformerId = shown.Id, TopSuggestionLocalPerformerId = shown.Id, TopSuggestionPerformerName = shown.Name, TopSuggestionComputedAt = DateTime.UtcNow };
        context.AddRange(changed, unchanged, resolved, notComputed, rejectedShown);
        await context.SaveChangesAsync(ct);
        context.FaceSuggestionDecisions.Add(new FaceSuggestionDecision { FaceId = rejectedShown.Id, PerformerId = shown.Id, UserId = 7, Decision = FaceSuggestionDecisionValues.Reject });
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(
            context,
            scope.PrincipalAccessor,
            new StubFaceSuggester([new FaceSuggestionDto(current.Id, current.Name, null, 0.91f, "best-match", [])]));

        var result = await controller.BatchLinkTopSuggestion(
            new FaceBatchLinkTopSuggestionDto([changed.Id, unchanged.Id, resolved.Id, notComputed.Id, rejectedShown.Id]), ct);

        var outcome = Assert.IsType<FaceBatchOperationResultDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal([unchanged.Id, resolved.Id, notComputed.Id, rejectedShown.Id], outcome.Succeeded);
        var skipped = Assert.Single(outcome.Skipped);
        Assert.Equal(changed.Id, skipped.FaceId);
        Assert.Equal("The top match changed. Review this face again.", skipped.Reason);
        Assert.Null((await context.Faces.AsNoTracking().SingleAsync(face => face.Id == changed.Id, ct)).PerformerId);
    }

    // A face provider learns which performer gained linked faces, so it can fold them into the performer's
    // existing faces instead of leaving one face per link.
    [Fact]
    public async Task LinkingFacesTellsFaceProvidersWhichPerformerGainedThem()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var performer = new Performer { Name = "Chosen Performer" };
        var otherPerformer = new Performer { Name = "Other Performer" };
        context.Performers.AddRange(performer, otherPerformer);
        var first = new Face { Label = "First" };
        var second = new Face { Label = "Second" };
        var skipped = new Face { Label = "Skipped" };
        var linkedElsewhere = new Face { Label = "Linked elsewhere", Performer = otherPerformer };
        var single = new Face { Label = "Single" };
        context.Faces.AddRange(first, second, skipped, linkedElsewhere, single);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var eventBus = new EventBus();
        var published = new List<EntityEvent>();
        using var subscription = eventBus.Subscribe<EntityEvent>(published.Add);
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(context, scope.PrincipalAccessor, eventBus);

        Assert.IsType<OkObjectResult>((await controller.BatchLink(new FaceBatchLinkDto(performer.Id, [], [skipped.Id]), ct)).Result);
        Assert.Empty(published);

        Assert.IsType<OkObjectResult>((await controller.BatchLink(new FaceBatchLinkDto(performer.Id, [first.Id, second.Id, linkedElsewhere.Id]), ct)).Result);
        var batchEvent = Assert.Single(published);
        Assert.Equal((EventType.PerformerFacesLinked, "performer", performer.Id), (batchEvent.Type, batchEvent.EntityType, batchEvent.EntityId));
        var payload = Assert.IsType<Dictionary<string, object?>>(batchEvent.Entity);
        Assert.Equal([first.Id, second.Id], Assert.IsType<int[]>(payload["faceIds"]).Order());

        published.Clear();
        Assert.IsType<OkObjectResult>((await controller.Link(single.Id, new FaceLinkDto(otherPerformer.Id), ct)).Result);
        var linkEvent = Assert.Single(published);
        Assert.Equal((EventType.PerformerFacesLinked, otherPerformer.Id), (linkEvent.Type, linkEvent.EntityId));

        // Linking a face to the performer it is already linked to changes nothing, so nothing is published.
        published.Clear();
        Assert.IsType<OkObjectResult>((await controller.Link(single.Id, new FaceLinkDto(otherPerformer.Id), ct)).Result);
        Assert.Empty(published);

        Assert.IsType<OkObjectResult>((await controller.Link(single.Id, new FaceLinkDto(null), ct)).Result);
        Assert.Empty(published);

        // Editing a face's performer is a link too.
        Assert.IsType<OkObjectResult>((await controller.Update(single.Id, new FaceUpdateDto("Single", performer.Id, false, null), ct)).Result);
        var updateEvent = Assert.Single(published);
        Assert.Equal((EventType.PerformerFacesLinked, performer.Id), (updateEvent.Type, updateEvent.EntityId));

        // Merging a linked face into an unlinked one passes the link on to the target.
        var unlinkedTarget = new Face { Label = "Unlinked target" };
        context.Faces.Add(unlinkedTarget);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();
        published.Clear();
        Assert.IsType<OkObjectResult>((await controller.MergeInto(single.Id, new FaceMergeDto(unlinkedTarget.Id), ct)).Result);
        var mergeEvent = Assert.Single(published);
        Assert.Equal(performer.Id, mergeEvent.EntityId);
        Assert.Equal([unlinkedTarget.Id], Assert.IsType<int[]>(Assert.IsType<Dictionary<string, object?>>(mergeEvent.Entity)["faceIds"]));

        // The merged face is now a hidden tombstone. Unlinking or relinking it would change nothing the user can
        // see, so it is refused and its link is left as it was.
        published.Clear();
        var refused = Assert.IsType<ObjectResult>((await controller.Link(single.Id, new FaceLinkDto(null), ct)).Result);
        Assert.Contains($"was merged into face {unlinkedTarget.Id}", Assert.IsType<ValidationProblemDetails>(refused.Value).Detail);
        Assert.IsType<ValidationProblemDetails>(Assert.IsType<ObjectResult>((await controller.Update(single.Id, new FaceUpdateDto("Single", null, false, null), ct)).Result).Value);
        Assert.IsType<ValidationProblemDetails>(Assert.IsType<ObjectResult>((await controller.RecordSuggestionDecision(single.Id, new FaceSuggestionDecisionDto(otherPerformer.Id, "accept"), ct)).Result).Value);
        Assert.Empty(published);
        Assert.Equal(performer.Id, (await context.Faces.AsNoTracking().SingleAsync(face => face.Id == single.Id, ct)).PerformerId);

        Assert.IsType<OkObjectResult>((await controller.MergeInto(skipped.Id, new FaceMergeDto(unlinkedTarget.Id), ct)).Result);
        Assert.IsType<ValidationProblemDetails>(Assert.IsType<ObjectResult>((await controller.CreatePerformerFromFace(skipped.Id, new FaceCreatePerformerDto("New"), ct)).Result).Value);
        var bulk = await controller.BatchLinkTopSuggestion(new FaceBatchLinkTopSuggestionDto([skipped.Id]), ct);
        var result = Assert.IsType<FaceBatchOperationResultDto>(Assert.IsType<OkObjectResult>(bulk.Result).Value);
        Assert.Contains("merged", Assert.Single(result.Skipped).Reason);

        Assert.IsType<CreatedAtActionResult>((await controller.Create(new FaceCreateDto("New", performer.Id, false, null), ct)).Result);
        Assert.Equal(performer.Id, Assert.Single(published).EntityId);
    }

    // Moving appearances and naming who they are is one request, so the link is announced only when the new faces
    // are already combined: a provider that merges a performer's faces on that announcement never meets them half done.
    [Fact]
    public async Task MoveAppearances_LinksAndCombinesTheNewFacesBeforeAnnouncingTheLink()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var performer = new Performer { Name = "Named Performer" };
        var source = new Face { Label = "Mixed" };
        var existing = new Face { Label = "Someone's own face" };
        context.AddRange(performer, source, existing);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var editor = new StubOccurrenceEditor(context, existingFaceIdByHostId: new() { [30] = existing.Id }, alreadyMovedHostIds: [40], failingHostIds: [50]);
        var exchange = new Cove.Plugins.ExtensionServiceExchange();
        exchange.Publish<IFaceOccurrenceEditor>("test", editor);
        var eventBus = new EventBus();
        using var subscription = eventBus.Subscribe<EntityEvent>(editor.Record);
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(context, scope.PrincipalAccessor, eventBus, exchange);

        var request = new FaceMoveAppearancesDto(
            [
                new FaceMoveAppearancesHostDto("video", 10),
                new FaceMoveAppearancesHostDto("video", 20, ["track-a"]),
                new FaceMoveAppearancesHostDto("video", 30, ["track-b"]),
                new FaceMoveAppearancesHostDto("video", 40),
                new FaceMoveAppearancesHostDto("image", 50),
            ],
            performer.Id);
        var ok = Assert.IsType<OkObjectResult>((await controller.MoveAppearances(source.Id, request, ct)).Result);
        var outcomes = Assert.IsType<FaceMoveAppearancesResultDto>(ok.Value).Outcomes;

        Assert.Equal(5, outcomes.Count);
        var keptFaceId = Assert.IsType<int>(outcomes[0].TargetFaceId);
        Assert.Equal((keptFaceId, true, performer.Name, null), (outcomes[1].TargetFaceId, outcomes[1].CreatedNewFace, outcomes[1].LinkedPerformerName, outcomes[1].Error));
        Assert.Equal(performer.Name, outcomes[0].LinkedPerformerName);
        // A face that already existed is someone's own cluster: it takes the appearances and is left as it was.
        Assert.Equal((existing.Id, false, (string?)null), (outcomes[2].TargetFaceId, outcomes[2].CreatedNewFace, outcomes[2].LinkedPerformerName));
        Assert.True(outcomes[3].AlreadyMoved);
        Assert.Equal("The provider failed.", outcomes[4].Error);
        Assert.Equal(["not-present:video:10", "split:video:20", "split:video:30", "not-present:video:40", "not-present:image:50"], editor.Calls);

        var faces = await context.Faces.AsNoTracking().IgnoreQueryFilters().ToDictionaryAsync(face => face.Id, ct);
        Assert.Equal(performer.Id, faces[keptFaceId].PerformerId);
        Assert.Null(faces[keptFaceId].MergedIntoFaceId);
        var mergedFace = Assert.Single(faces.Values, face => face.MergedIntoFaceId == keptFaceId);
        Assert.Equal(performer.Id, mergedFace.PerformerId);
        Assert.Null(faces[existing.Id].PerformerId);

        var announced = Assert.Single(editor.Announcements);
        Assert.Equal((EventType.PerformerFacesLinked, performer.Id), (announced.Event.Type, announced.Event.EntityId));
        Assert.Equal([keptFaceId], Assert.IsType<int[]>(Assert.IsType<Dictionary<string, object?>>(announced.Event.Entity)["faceIds"]));
        Assert.Equal(1, announced.MergedFaceCount);
    }

    // A long move is sent in parts, which must still leave one person on one face. A face that is no longer the
    // performer's, for example because someone linked it elsewhere in the meantime, is not joined.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MoveAppearances_CombinesALaterPartIntoTheFaceOfAnEarlierOne(bool stillLinkedToThePerformer)
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var performer = new Performer { Name = "Named Performer" };
        var someoneElse = new Performer { Name = "Someone Else" };
        var source = new Face { Label = "Mixed" };
        var kept = new Face { Label = "Kept", Performer = stillLinkedToThePerformer ? performer : someoneElse };
        var earlier = new Face { Label = "Created by the first part", Performer = kept.Performer, MergedIntoFace = kept };
        context.AddRange(performer, someoneElse, source, kept, earlier);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        // The second file matches the face that the first part created.
        var editor = new StubOccurrenceEditor(context, existingFaceIdByHostId: new() { [20] = kept.Id }, alreadyMovedHostIds: [], failingHostIds: []);
        var exchange = new Cove.Plugins.ExtensionServiceExchange();
        exchange.Publish<IFaceOccurrenceEditor>("test", editor);
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(context, scope.PrincipalAccessor, new EventBus(), exchange);

        var request = new FaceMoveAppearancesDto(
            [new FaceMoveAppearancesHostDto("video", 10, ["track-a"]), new FaceMoveAppearancesHostDto("video", 20, ["track-b"])],
            performer.Id)
        { CombineWithFaceId = earlier.Id };
        var ok = Assert.IsType<OkObjectResult>((await controller.MoveAppearances(source.Id, request, ct)).Result);
        var outcomes = Assert.IsType<FaceMoveAppearancesResultDto>(ok.Value).Outcomes;

        Assert.All(outcomes, outcome => Assert.Null(outcome.Error));
        Assert.Equal(performer.Name, outcomes[0].LinkedPerformerName);
        Assert.Equal(stillLinkedToThePerformer ? performer.Name : null, outcomes[1].LinkedPerformerName);
        var created = await context.Faces.AsNoTracking().IgnoreQueryFilters().SingleAsync(face => face.Label == "New from 10", ct);
        Assert.Equal(performer.Id, created.PerformerId);
        Assert.Equal(stillLinkedToThePerformer ? kept.Id : null, created.MergedIntoFaceId);
        Assert.Equal(stillLinkedToThePerformer ? kept.Id : created.Id, outcomes[0].TargetFaceId);
    }

    // Naming a person tells the provider where to put the appearances. Later files, and later parts of a long move,
    // are offered the new face the move already made, so there is nothing to combine afterwards.
    [Fact]
    public async Task MoveAppearances_TellsTheProviderWhoItIsAndReusesTheNewFace()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var performer = new Performer { Name = "Named Performer" };
        var current = new Performer { Name = "Current Performer" };
        var source = new Face { Label = "Mixed", Performer = current };
        var own = new Face { Label = "The performer's own face", Performer = performer };
        context.AddRange(performer, current, source, own);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var editor = new StubTargetingEditor(context);
        var exchange = new Cove.Plugins.ExtensionServiceExchange();
        exchange.Publish<IFaceOccurrenceEditor>("test", editor);
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(context, scope.PrincipalAccessor, new EventBus(), exchange);
        async Task<IReadOnlyList<FaceMoveAppearancesOutcomeDto>> MoveAsync(int performerId, int? combineWith, params FaceMoveAppearancesHostDto[] moves)
        {
            var response = await controller.MoveAppearances(source.Id, new FaceMoveAppearancesDto(moves, performerId) { CombineWithFaceId = combineWith }, ct);
            return Assert.IsType<FaceMoveAppearancesResultDto>(Assert.IsType<OkObjectResult>(response.Result).Value).Outcomes;
        }

        var first = await MoveAsync(performer.Id, null, new("video", 10, ["track-a"]), new("video", 20, ["track-b"]), new("image", 30));
        var newFaceId = Assert.IsType<int>(first[0].TargetFaceId);
        Assert.All(first, outcome => Assert.Equal((newFaceId, true, performer.Name, null), (outcome.TargetFaceId, outcome.CreatedNewFace, outcome.LinkedPerformerName, outcome.Error)));
        Assert.Equal([(performer.Id, null), (performer.Id, newFaceId), (performer.Id, (int?)newFaceId)], editor.Targets);

        editor.Targets.Clear();
        var second = await MoveAsync(performer.Id, newFaceId, new FaceMoveAppearancesHostDto("video", 40, ["track-a"]));
        Assert.Equal([(performer.Id, (int?)newFaceId)], editor.Targets);
        Assert.Equal((newFaceId, performer.Name), (second[0].TargetFaceId, second[0].LinkedPerformerName));

        var faces = await context.Faces.AsNoTracking().IgnoreQueryFilters().ToListAsync(ct);
        Assert.Equal(3, faces.Count);
        Assert.Equal(performer.Id, faces.Single(face => face.Id == newFaceId).PerformerId);

        // A face the performer already had takes them: the result says whose face that is, and that it is not new.
        editor.MatchingFaceId = own.Id;
        var joined = Assert.Single(await MoveAsync(performer.Id, null, new FaceMoveAppearancesHostDto("video", 45, ["track-a"])));
        Assert.Equal((own.Id, false, performer.Name), (joined.TargetFaceId, joined.CreatedNewFace, joined.LinkedPerformerName));
        editor.MatchingFaceId = null;

        // Naming the performer the face already has must not hand the appearances to someone else either.
        editor.Targets.Clear();
        await MoveAsync(current.Id, null, new FaceMoveAppearancesHostDto("video", 50, ["track-a"]));
        Assert.Equal([(current.Id, (int?)null)], editor.Targets);
    }

    // A group key is only a number within a file. After another analysis it can stand for someone else, and two
    // analyses can both have used it, so a move that names appearances takes nothing when the keys do not match them.
    [Fact]
    public async Task MoveAppearances_MovesNothingWhenTheKeysNoLongerNameTheChosenAppearances()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var source = new Face { Label = "Mixed" };
        context.Faces.Add(source);
        await context.SaveChangesAsync(ct);
        FaceAppearance Appearance(int hostId, string key, string run = "first")
            => new() { FaceId = source.Id, HostType = FaceAppearanceHostType.Video, HostId = hostId, SourceKey = "test", SourceRunId = run, GroupKey = key };
        var current = Appearance(10, "face-1");
        var beside = Appearance(10, "face-2");
        var twice = Appearance(20, "face-1");
        context.AddRange(current, beside, twice, Appearance(20, "FACE-1", "second"), Appearance(30, "face-1", "second"));
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var editor = new StubOccurrenceEditor(context, existingFaceIdByHostId: [], alreadyMovedHostIds: [], failingHostIds: []);
        var exchange = new Cove.Plugins.ExtensionServiceExchange();
        exchange.Publish<IFaceOccurrenceEditor>("test", editor);
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(context, scope.PrincipalAccessor, new EventBus(), exchange);
        static FaceMoveAppearancesHostDto Move(int hostId, params int[] ids) => new("video", hostId, ["face-1"]) { AppearanceIds = ids };

        var request = new FaceMoveAppearancesDto([Move(10, current.Id), Move(20, twice.Id), Move(30, 999999), Move(10, current.Id, beside.Id)]);
        var ok = Assert.IsType<OkObjectResult>((await controller.MoveAppearances(source.Id, request, ct)).Result);
        var outcomes = Assert.IsType<FaceMoveAppearancesResultDto>(ok.Value).Outcomes;

        Assert.Equal(["split:video:10"], editor.Calls);
        Assert.Null(outcomes[0].Error);
        Assert.All(outcomes.Skip(1), outcome => Assert.Contains("changed after you selected them", outcome.Error));

        var unnamed = new FaceMoveAppearancesDto([new FaceMoveAppearancesHostDto("video", 10) { AppearanceIds = [current.Id] }]);
        Assert.IsType<BadRequestObjectResult>((await controller.MoveAppearances(source.Id, unnamed, ct)).Result);
    }

    // A provider that follows the target: nothing matches, so it uses the offered new face or makes one.
    private sealed class StubTargetingEditor(CoveContext context) : IFaceOccurrenceEditor
    {
        public List<(int PerformerId, int? NewFaceId)> Targets { get; } = [];
        public int? MatchingFaceId { get; set; }

        public Task<IReadOnlyList<FaceHostTrackDto>> GetHostTracksAsync(int faceId, string hostType, int hostId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<FaceHostTrackDto>>([]);

        public Task<FaceOccurrenceSplitResultDto> SplitAsync(int faceId, string hostType, int hostId, IReadOnlyList<string> groupKeys, CancellationToken cancellationToken = default)
            => SplitCoreAsync(null, cancellationToken);

        public Task<FaceOccurrenceSplitResultDto> SplitAsync(int faceId, string hostType, int hostId, IReadOnlyList<string> groupKeys, FaceOccurrenceTarget target, CancellationToken cancellationToken = default)
            => SplitCoreAsync(target, cancellationToken);

        public Task<FaceNotPresentResultDto> MarkNotPresentAsync(int faceId, string hostType, int hostId, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("The target was not passed on.");

        public async Task<FaceNotPresentResultDto> MarkNotPresentAsync(int faceId, string hostType, int hostId, FaceOccurrenceTarget target, CancellationToken cancellationToken = default)
        {
            var (id, created) = await ResolveAsync(target, cancellationToken);
            return new FaceNotPresentResultDto(true, true, 1, id, created, !created, false);
        }

        private async Task<FaceOccurrenceSplitResultDto> SplitCoreAsync(FaceOccurrenceTarget? target, CancellationToken cancellationToken)
        {
            var (id, created) = await ResolveAsync(target, cancellationToken);
            return new FaceOccurrenceSplitResultDto(true, true, true, false, 1, 0, 0, 0, id, created, !created);
        }

        private async Task<(int FaceId, bool Created)> ResolveAsync(FaceOccurrenceTarget? target, CancellationToken cancellationToken)
        {
            if (target is not null)
                Targets.Add((target.PerformerId, target.NewFaceId));
            if ((MatchingFaceId ?? target?.NewFaceId) is int existing)
                return (existing, false);
            var face = new Face { Label = "New" };
            context.Faces.Add(face);
            await context.SaveChangesAsync(cancellationToken);
            return (face.Id, true);
        }
    }

    // Stands in for the extension that owns face occurrences: every move lands on a new face unless the host is
    // set up to answer otherwise.
    private sealed class StubOccurrenceEditor(CoveContext context, Dictionary<int, int> existingFaceIdByHostId, int[] alreadyMovedHostIds, int[] failingHostIds) : IFaceOccurrenceEditor
    {
        public List<string> Calls { get; } = [];
        public List<(EntityEvent Event, int MergedFaceCount)> Announcements { get; } = [];

        public Task<IReadOnlyList<FaceHostTrackDto>> GetHostTracksAsync(int faceId, string hostType, int hostId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<FaceHostTrackDto>>([]);

        public async Task<FaceOccurrenceSplitResultDto> SplitAsync(int faceId, string hostType, int hostId, IReadOnlyList<string> groupKeys, CancellationToken cancellationToken = default)
        {
            Calls.Add($"split:{hostType}:{hostId}");
            var (targetFaceId, created) = await TargetAsync(hostId, cancellationToken);
            return new FaceOccurrenceSplitResultDto(true, true, true, false, 1, 0, 0, 0, targetFaceId, created, !created);
        }

        public async Task<FaceNotPresentResultDto> MarkNotPresentAsync(int faceId, string hostType, int hostId, CancellationToken cancellationToken = default)
        {
            Calls.Add($"not-present:{hostType}:{hostId}");
            if (failingHostIds.Contains(hostId))
                throw new InvalidOperationException("The provider failed.");
            if (alreadyMovedHostIds.Contains(hostId))
                return new FaceNotPresentResultDto(true, false, 0, null, false, false, false);
            var (targetFaceId, created) = await TargetAsync(hostId, cancellationToken);
            return new FaceNotPresentResultDto(true, true, 1, targetFaceId, created, !created, false);
        }

        public void Record(EntityEvent published)
            => Announcements.Add((published, context.Faces.AsNoTracking().IgnoreQueryFilters().Count(face => face.MergedIntoFaceId != null)));

        private async Task<(int FaceId, bool Created)> TargetAsync(int hostId, CancellationToken cancellationToken)
        {
            if (existingFaceIdByHostId.TryGetValue(hostId, out var existingFaceId))
                return (existingFaceId, false);
            var face = new Face { Label = $"New from {hostId}" };
            context.Faces.Add(face);
            await context.SaveChangesAsync(cancellationToken);
            return (face.Id, true);
        }
    }

    // A provider handles decisions about its own reference matches and may link the face itself. Only a decision
    // that left the face linked to someone new is a link to announce.
    [Fact]
    public async Task ProviderHandledDecisionsAnnounceALinkOnlyWhenTheLinkChanged()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var performer = new Performer { Name = "Reference Performer" };
        var face = new Face { Label = "Decided" };
        context.AddRange(performer, face);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var handler = new StubDecisionHandler(context);
        var eventBus = new EventBus();
        var published = new List<EntityEvent>();
        using var subscription = eventBus.Subscribe<EntityEvent>(published.Add);
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = new FacesController(
            context,
            new EmbeddingService(context, []),
            new StubBlobService(),
            new FacePerformerPropagationService(context),
            [],
            NullLogger<FacesController>.Instance,
            principalAccessor: scope.PrincipalAccessor,
            faceSuggestionDecisionHandlers: [handler],
            eventBus: eventBus);

        // -5 is a reference id no local performer has, so the decision goes to the provider.
        handler.LinkTo = performer.Id;
        Assert.IsType<OkObjectResult>((await controller.RecordSuggestionDecision(face.Id, new FaceSuggestionDecisionDto(-5, FaceSuggestionDecisionValues.Accept), ct)).Result);
        var linked = Assert.Single(published);
        Assert.Equal((EventType.PerformerFacesLinked, performer.Id), (linked.Type, linked.EntityId));

        published.Clear();
        context.ChangeTracker.Clear();
        Assert.IsType<OkObjectResult>((await controller.RecordSuggestionDecision(face.Id, new FaceSuggestionDecisionDto(-5, FaceSuggestionDecisionValues.Accept), ct)).Result);
        context.ChangeTracker.Clear();
        Assert.IsType<OkObjectResult>((await controller.RecordSuggestionDecision(face.Id, new FaceSuggestionDecisionDto(-5, FaceSuggestionDecisionValues.Merge, SecondaryPerformerIds: [-6]), ct)).Result);
        Assert.Empty(published);
    }

    private sealed class StubDecisionHandler(CoveContext context) : IFaceSuggestionDecisionHandler
    {
        public int? LinkTo { get; set; }

        public List<FaceSuggestionDecisionRequest> Requests { get; } = [];

        public async Task<FaceSuggestionDecisionOutcome> TryHandleAsync(FaceSuggestionDecisionRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            await context.Faces
                .Where(face => face.Id == request.FaceId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(face => face.PerformerId, LinkTo), cancellationToken);
            return FaceSuggestionDecisionOutcome.Success;
        }
    }

    // A merge made on a face's page can be taken back: the merged face is a face of its own again with what it
    // brought, the face it was merged into keeps only its own, and the performer tags on their videos follow.
    [Fact]
    public async Task UndoMerge_GivesAMergedFaceBackWhatItBroughtAndTheTargetItsOwn()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var performer = new Performer { Name = "Linked Performer" };
        var mergedVideo = new Video { Title = "The merged face's video" };
        var targetVideo = new Video { Title = "The target's video" };
        var merged = new Face { Label = "Merged", Performer = performer, PrimarySourceKey = "fragment" };
        var target = new Face { Label = "Target", PrimarySourceKey = "main" };
        var unrecorded = new Face { Label = "Merged before records were kept" };
        context.AddRange(performer, mergedVideo, targetVideo, merged, target, unrecorded);
        await context.SaveChangesAsync(ct);
        unrecorded.MergedIntoFaceId = target.Id;
        context.FaceAppearances.AddRange(
            new FaceAppearance { FaceId = merged.Id, HostType = FaceAppearanceHostType.Video, HostId = mergedVideo.Id, SourceKey = "test" },
            new FaceAppearance { FaceId = target.Id, HostType = FaceAppearanceHostType.Video, HostId = targetVideo.Id, SourceKey = "test" });
        await context.SaveChangesAsync(ct);
        await new FacePerformerPropagationService(context).ApplyLinkChangeAsync(merged.Id, null, performer.Id, ct);
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        var undoer = new StubMergeUndoer(unrecorded.Id);
        var exchange = new Cove.Plugins.ExtensionServiceExchange();
        exchange.Publish<IFaceMergeUndoer>("test", undoer);
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(context, scope.PrincipalAccessor, eventBus: null, exchange);

        Task<int[]> TaggedVideosAsync() => context.Set<VideoPerformer>().AsNoTracking()
            .Where(link => link.PerformerId == performer.Id).Select(link => link.VideoId).OrderBy(id => id).ToArrayAsync(ct);
        async Task<IReadOnlyList<FaceMergedFaceDto>> MergedFacesAsync()
            => Assert.IsAssignableFrom<IReadOnlyList<FaceMergedFaceDto>>(Assert.IsType<OkObjectResult>((await controller.GetMergedFaces(target.Id, ct)).Result).Value);

        Assert.IsType<OkObjectResult>((await controller.MergeInto(merged.Id, new FaceMergeDto(target.Id), ct)).Result);
        Assert.Equal(new[] { mergedVideo.Id, targetVideo.Id }.Order(), await TaggedVideosAsync());
        Assert.Equal(
            new[] { (merged.Id, (string?)"Merged by a user", true), (unrecorded.Id, "Merged by the stub", true) }.Order(),
            (await MergedFacesAsync()).Select(face => (face.Id, face.Cause, face.CanUndo)).ToArray());

        Assert.IsType<OkObjectResult>((await controller.UndoMerge(merged.Id, ct)).Result);
        Assert.Equal([("fragment", "main")], undoer.Separated);
        context.ChangeTracker.Clear();
        var faces = await context.Faces.AsNoTracking().IgnoreQueryFilters().ToDictionaryAsync(face => face.Id, ct);
        Assert.Null(faces[merged.Id].MergedIntoFaceId);
        Assert.Equal(performer.Id, faces[merged.Id].PerformerId);
        // The target had no link of its own; it gives back the one it took over.
        Assert.Null(faces[target.Id].PerformerId);
        Assert.Equal(
            new[] { (merged.Id, mergedVideo.Id), (target.Id, targetVideo.Id) }.Order(),
            (await context.FaceAppearances.AsNoTracking().ToListAsync(ct)).Select(appearance => (appearance.FaceId, appearance.HostId)).Order().ToArray());
        Assert.Equal([mergedVideo.Id], await TaggedVideosAsync());

        // Nothing is left to undo for that face, and a face that is not merged is refused.
        Assert.Equal([unrecorded.Id], (await MergedFacesAsync()).Select(face => face.Id).ToArray());
        Assert.IsType<ValidationProblemDetails>(Assert.IsType<ObjectResult>((await controller.UndoMerge(merged.Id, ct)).Result).Value);

        // A merge the host has no record of is the provider's to undo.
        Assert.IsType<OkObjectResult>((await controller.UndoMerge(unrecorded.Id, ct)).Result);
        Assert.Equal([(unrecorded.Id, target.Id)], undoer.Undone);
    }

    // After a merge, an appearance the merged face brought may be moved off the target to a third face. Undoing
    // the merge then leaves it there, and the merged face does not get its own row for it back: the same
    // appearance would otherwise be on two faces.
    [Fact]
    public async Task UndoMerge_LeavesAnAppearanceMovedSinceTheMergeWhereItIsNow()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var keptVideo = new Video { Title = "Stays with the merged face" };
        var movedVideo = new Video { Title = "Moved to someone else since" };
        var merged = new Face { Label = "Merged" };
        var target = new Face { Label = "Target" };
        var someoneElse = new Face { Label = "Someone else" };
        context.AddRange(keptVideo, movedVideo, merged, target, someoneElse);
        await context.SaveChangesAsync(ct);
        context.FaceAppearances.AddRange(
            new FaceAppearance { FaceId = merged.Id, HostType = FaceAppearanceHostType.Video, HostId = keptVideo.Id, SourceKey = "test" },
            new FaceAppearance { FaceId = merged.Id, HostType = FaceAppearanceHostType.Video, HostId = movedVideo.Id, SourceKey = "test" });
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var controller = CreateController(context, scope.PrincipalAccessor);
        Assert.IsType<OkObjectResult>((await controller.MergeInto(merged.Id, new FaceMergeDto(target.Id), ct)).Result);
        context.ChangeTracker.Clear();

        // What a provider does for "not this person": the copy on the target is replaced by a row on another face.
        var copy = await context.FaceAppearances.SingleAsync(appearance => appearance.FaceId == target.Id && appearance.HostId == movedVideo.Id, ct);
        context.FaceAppearances.Remove(copy);
        context.FaceAppearances.Add(new FaceAppearance { FaceId = someoneElse.Id, HostType = FaceAppearanceHostType.Video, HostId = movedVideo.Id, SourceKey = "test" });
        await context.SaveChangesAsync(ct);
        context.ChangeTracker.Clear();

        Assert.IsType<OkObjectResult>((await controller.UndoMerge(merged.Id, ct)).Result);
        context.ChangeTracker.Clear();

        Assert.Equal(
            new[] { (merged.Id, keptVideo.Id), (someoneElse.Id, movedVideo.Id) }.Order(),
            (await context.FaceAppearances.AsNoTracking().IgnoreQueryFilters().ToListAsync(ct)).Select(appearance => (appearance.FaceId, appearance.HostId)).Order().ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UndoMerge_RefreshesSuggestionsOnProviderFailureOnlyAfterSeparation(bool separated)
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var target = new Face { TopSuggestionComputedAt = DateTime.UtcNow };
        context.Add(target);
        await context.SaveChangesAsync(ct);
        var source = new Face { MergedIntoFaceId = target.Id, TopSuggestionComputedAt = DateTime.UtcNow };
        context.Add(source);
        await context.SaveChangesAsync(ct);
        SetCurrentUser(scope.PrincipalAccessor, 7, "tester");
        var exchange = new Cove.Plugins.ExtensionServiceExchange();
        exchange.Publish<IFaceMergeUndoer>("test", new StubMergeUndoer(source.Id, async () =>
        {
            if (separated)
            {
                source.MergedIntoFaceId = null;
                await context.SaveChangesAsync(ct);
            }
            return FaceMergeUndoOutcome.Failure("Provider reported an error.");
        }));
        var controller = new FacesController(context, new EmbeddingService(context, []), new StubBlobService(),
            new FacePerformerPropagationService(context), [], NullLogger<FacesController>.Instance,
            principalAccessor: scope.PrincipalAccessor, serviceExchange: exchange,
            suggestionMaintenance: new FaceTopSuggestionService(context, []));

        var result = Assert.IsType<ObjectResult>((await controller.UndoMerge(source.Id, ct)).Result);
        Assert.Equal("Provider reported an error.", Assert.IsType<ValidationProblemDetails>(result.Value).Detail);
        var stamps = await context.Faces.IgnoreQueryFilters().Select(f => f.TopSuggestionComputedAt).ToListAsync(ct);
        Assert.Equal(2, stamps.Count);
        Assert.All(stamps, stamp => Assert.Equal(separated, stamp is null));
    }

    private sealed class StubMergeUndoer(int knownMergedFaceId, Func<Task<FaceMergeUndoOutcome>>? undo = null) : IFaceMergeUndoer
    {
        public List<(string Source, string Target)> Separated { get; } = [];

        public Task KeepApartAsync(string sourceKey, string targetKey, CancellationToken cancellationToken = default)
        {
            Separated.Add((sourceKey, targetKey));
            return Task.CompletedTask;
        }

        public List<(int MergedFaceId, int TargetFaceId)> Undone { get; } = [];

        public Task<IReadOnlyList<FaceMergeDescription>> DescribeAsync(IReadOnlyCollection<int> mergedFaceIds, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<FaceMergeDescription>>(mergedFaceIds.Contains(knownMergedFaceId)
                ? [new FaceMergeDescription(knownMergedFaceId, null, "Merged by the stub")]
                : []);

        public Task<FaceMergeUndoOutcome> TryUndoAsync(int mergedFaceId, int targetFaceId, CancellationToken cancellationToken = default)
        {
            if (mergedFaceId != knownMergedFaceId)
                return Task.FromResult(FaceMergeUndoOutcome.NotHandled);
            Undone.Add((mergedFaceId, targetFaceId));
            return undo?.Invoke() ?? Task.FromResult(FaceMergeUndoOutcome.Success);
        }
    }

    private static void SetCurrentUser(CurrentPrincipalAccessor principalAccessor, int userId, string username, bool administrator = false)
    {
        // The endpoints require faces.read and faces.write, and the authorization filters hide faces and
        // performers from a user who cannot read them.
        principalAccessor.Set(new CovePrincipal
        {
            UserId = userId,
            Username = username,
            Kind = PrincipalKind.User,
            Roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            Permissions = new HashSet<string>(
                administrator
                    ? [PermissionKeys.All]
                    : [PermissionKeys.FacesRead, PermissionKeys.FacesWrite, PermissionKeys.PerformersRead, PermissionKeys.ImagesRead, PermissionKeys.VideosRead],
                StringComparer.OrdinalIgnoreCase),
        });
    }

    private static async Task<TestContextScope> CreateContextAsync(IInterceptor? interceptor = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var database = await CovePostgresDatabase.CreateAsync(ct);
        var principalAccessor = new CurrentPrincipalAccessor();
        var context = new CoveContext(database.CreateOptions(builder =>
        {
            if (interceptor is not null)
                builder.AddInterceptors(interceptor);
        }), principalAccessor);
        var scope = new TestContextScope(context, database, principalAccessor);
        try
        {
            context.Users.AddRange(
                new User { Id = 7, Username = "tester", PasswordHash = "test" },
                new User { Id = 11, Username = "linker", PasswordHash = "test" });
            await context.SaveChangesAsync(ct);
            await database.SyncIdentitySequencesAsync(ct);
            return scope;
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }

    private sealed class TestContextScope(CoveContext context, CovePostgresDatabase database, CurrentPrincipalAccessor principalAccessor) : IAsyncDisposable
    {
        public CoveContext Context { get; } = context;
        public CovePostgresDatabase Database { get; } = database;
        public CurrentPrincipalAccessor PrincipalAccessor { get; } = principalAccessor;

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await Database.DisposeAsync();
        }
    }

    private sealed class StubFaceSuggester(IReadOnlyList<FaceSuggestionDto> suggestions) : IFaceSuggester
    {
        public Task<IReadOnlyList<FaceSuggestionDto>> SuggestForAsync(int faceId, int maxResults, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<FaceSuggestionDto>>(suggestions.Take(maxResults).ToList());
    }

    private sealed class StubBlobService : IBlobService
    {
        public Task<string> StoreBlobAsync(Stream data, string contentType, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<(Stream Stream, string ContentType)?> GetBlobAsync(string blobId, CancellationToken ct = default)
            => Task.FromResult<(Stream, string)?>(null);

        public Task DeleteBlobAsync(string blobId, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
