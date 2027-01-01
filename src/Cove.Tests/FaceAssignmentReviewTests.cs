using System.Data.Common;
using System.Text.Json;
using Cove.Api.Controllers;
using Cove.Api.Middleware;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Cove.Core.Enums;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Services;
using Cove.Plugins;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PermissionKeys = Cove.Core.Auth.Permissions;

namespace Cove.Tests;

/// <summary>
/// The review of appearances that may not show the performer their face is linked to. Each axis of the vectors
/// stands for one person: <see cref="Jane"/> is the assigned performer, the others are people mixed in.
/// </summary>
[RequiresPostgres]
public sealed class FaceAssignmentReviewTests
{
    private static readonly float[] Jane = [1, 0, 0, 0];
    private static readonly float[] Alex = [0, 1, 0, 0];
    private static readonly float[] Sam = [0, 0, 1, 0];
    // A poor picture of someone else: too close to Jane to be suspicious, too far to count as her.
    private static readonly float[] Unclear = [.2f, 0, 0, .98f];

    [Fact]
    public async Task MixedFace_IsOneEntryWithEveryWeakAppearance()
    {
        await using var world = await World.CreateAsync();
        var face = await world.AddFaceAsync("Jane Example");
        await world.AddAsync(face, 101, 30, Jane);
        var wrong = await world.AddAsync(face, 11, 8, Alex);
        var unclear = await world.AddAsync(face, 20, 1, Unclear);
        var bare = new FaceAppearance { FaceId = face.Id, HostType = FaceAppearanceHostType.Video, HostId = 21, SourceKey = "test", SourceRunId = "run", GroupKey = "no-vector" };
        world.Db.Add(bare);
        await world.SaveAsync();

        var entry = Assert.Single((await world.ListAsync()).Items);
        Assert.Equal((face.Id, "Jane Example", "mixed"), (entry.FaceId, entry.PerformerName, entry.Concern));
        Assert.Equal((8, 39, 3), (entry.SuspiciousCount, entry.ComparedCount, entry.Preview.Count));
        Assert.NotNull(entry.AssignmentVersion);

        var page = await world.PageAsync(face, perPage: 5);
        Assert.Equal((8, 5, 8, 1, 39, 1, true), (page.TotalCount, page.Items.Count, page.SuspiciousCount, page.LessSuspiciousCount,
            page.ComparedCount, page.NotComparedCount, page.HasReference));
        var rest = await world.PageAsync(face, page: 2, perPage: 5);
        Assert.Equal(wrong.Select(a => a.Id), page.Items.Concat(rest.Items).Select(i => i.AppearanceId).Order());
        Assert.All(page.Items, item => Assert.False(string.IsNullOrEmpty(item.GroupKey)));
        Assert.Equal("Video 11", page.Items[0].Title);

        var more = await world.PageAsync(face, includeLess: true);
        Assert.Equal(9, more.TotalCount);
        Assert.Equal(unclear[0].Id, more.Items[^1].AppearanceId);
        Assert.InRange(more.Items[^1].Similarity, FaceAssignmentLimits.Suspicious, FaceAssignmentLimits.Stored);
    }

    [Fact]
    public async Task TrustedSampleThatExplainsAWeakAppearance_ClearsOnlyThatOne()
    {
        await using var world = await World.CreateAsync();
        var face = await world.AddFaceAsync("Jane Example");
        await world.AddAsync(face, 101, 30, Jane);
        // Jane from the side, between her usual picture and a view that looks nothing like it.
        await world.AddAsync(face, 15, 1, [.6f, .8f, 0, 0]);
        var side = Assert.Single(await world.AddAsync(face, 16, 1, Alex));
        var wrong = await world.AddAsync(face, 17, 2, Sam);
        await world.SaveAsync();

        var page = await world.PageAsync(face, includeLess: true);
        Assert.Equal(wrong.Select(a => a.Id), page.Items.Select(i => i.AppearanceId).Order());
        Assert.DoesNotContain(page.Items, i => i.AppearanceId == side.Id);
        Assert.Equal("mixed", page.Concern);
    }

    [Fact]
    public async Task WeakLink_DoubtsEveryAppearanceAndGuardsTheWholeFaceChange()
    {
        await using var world = await World.CreateAsync();
        var main = await world.AddFaceAsync("Jane Example");
        await world.AddAsync(main, 101, 30, Jane);
        var weak = await world.AddFaceAsync(main.PerformerId!.Value);
        await world.AddAsync(weak, 7, 2, Alex);
        await world.AddAsync(weak, 9, 1, [.2f, .98f, 0, 0]);
        var mixed = await world.AddFaceAsync(main.PerformerId!.Value);
        await world.AddAsync(mixed, 10, 2, Jane);
        await world.AddAsync(mixed, 12, 1, Sam);
        // Two appearances in one video are no independent evidence.
        var sparse = await world.AddFaceAsync(main.PerformerId!.Value);
        await world.AddAsync(sparse, 13, 1, Alex);
        await world.AddAsync(sparse, 13, 1, Alex);
        await world.SaveAsync();

        // The mixed face comes first, although it has fewer suspicious appearances.
        var entries = (await world.ListAsync(main.PerformerId)).Items;
        Assert.Equal([(mixed.Id, "mixed", 1), (weak.Id, "weakLink", 3)], entries.Select(e => (e.FaceId, e.Concern!, e.SuspiciousCount)));
        Assert.Equal((3, 0), await CountsAsync(weak));
        Assert.Equal((0, 0), await CountsAsync(sparse));

        var entry = entries[1];
        var stale = await world.Controller.Link(weak.Id, new FaceLinkDto(null) { AssignmentFindingId = entry.Id, AssignmentVersion = "older" }, world.Ct);
        Assert.IsType<ConflictObjectResult>(stale.Result);
        await world.AddAsync(weak, 14, 1, Jane);
        await world.SaveAsync(review: false);
        var changed = await world.Controller.Link(weak.Id, new FaceLinkDto(null) { AssignmentFindingId = entry.Id, AssignmentVersion = entry.AssignmentVersion }, world.Ct);
        Assert.IsType<ConflictObjectResult>(changed.Result);

        async Task<(int, int)> CountsAsync(Face face)
        {
            var page = await world.PageAsync(face);
            return (page.SuspiciousCount, page.LessSuspiciousCount);
        }
    }

    [Fact]
    public async Task WithoutATrustedReference_SaysSoInsteadOfNothingSuspicious()
    {
        await using var world = await World.CreateAsync();
        var unsure = await world.AddFaceAsync("Jane Example");
        await world.AddAsync(unsure, 1, 2, Jane);
        await world.AddAsync(unsure, 2, 1, Sam);
        var clear = await world.AddFaceAsync("Alex Sample");
        await world.AddAsync(clear, 5, 4, Alex);
        // Two samples are too few to be a reference, but they can be compared.
        var few = await world.AddFaceAsync("Lee Few");
        var pair = await world.AddAsync(few, 9, 2, Sam);
        var empty = await world.AddFaceAsync("Sam Test");
        await world.SaveAsync();

        var page = await world.PageAsync(unsure);
        Assert.Equal((false, 0, 3), (page.HasReference, page.SuspiciousCount, page.ComparedCount));
        page = await world.PageAsync(clear);
        Assert.Equal((true, 0, 4), (page.HasReference, page.SuspiciousCount, page.ComparedCount));
        page = await world.PageAsync(few);
        Assert.Equal((false, 0, 2, 0), (page.HasReference, page.SuspiciousCount, page.ComparedCount, page.NotComparedCount));
        Assert.Equal(1, (await world.SimilarAsync(few, pair[0].Id)).SelectionCompared);
        page = await world.PageAsync(empty);
        Assert.Equal((false, 0, 0), (page.HasReference, page.SuspiciousCount, page.ComparedCount));
        Assert.Empty((await world.ListAsync()).Items);
    }

    [Fact]
    public async Task Decisions_AreTheUsersOwnAndSurviveOtherMoves()
    {
        await using var world = await World.CreateAsync();
        var face = await world.AddFaceAsync("Jane Example");
        await world.AddAsync(face, 101, 30, Jane);
        var elsewhere = await world.AddFaceAsync("Alex Sample");
        var wrong = await world.AddAsync(face, 7, 3, Alex);
        var unclear = Assert.Single(await world.AddAsync(face, 10, 1, Unclear));
        await world.SaveAsync();

        Assert.IsType<BadRequestObjectResult>((await world.Controller.KeepSuspiciousAppearances(face.Id, new(), world.Ct)).Result);
        Assert.Equal(2, await world.KeepAsync(face, wrong[0].Id, unclear.Id, 999999));
        Assert.Equal(0, await world.KeepAsync(face, wrong[0].Id));
        Assert.Equal(2, Assert.Single((await world.ListAsync()).Items).SuspiciousCount);
        world.SignIn(11);
        Assert.Equal(3, Assert.Single((await world.ListAsync()).Items).SuspiciousCount);
        world.SignIn(7);

        // With the others gone nothing about the face is in doubt any more, and the decisions still hold afterwards.
        await world.MoveAsync(elsewhere, wrong[1], wrong[2]);
        await world.ReviewAsync();
        Assert.Empty((await world.ListAsync()).Items);
        await world.Db.FaceAppearances.Where(a => a.Id == wrong[0].Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.SourceRunId, "hidden"), world.Ct);
        await world.ReviewAsync();
        await world.Db.FaceAppearances.Where(a => a.Id == wrong[0].Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.SourceRunId, "run-7"), world.Ct);
        var arrival = Assert.Single(await world.AddAsync(face, 12, 1, Sam));
        await world.SaveAsync();
        var page = await world.PageAsync(face, includeLess: true);
        Assert.Equal(arrival.Id, Assert.Single(page.Items).AppearanceId);

        // Keeping the whole face covers what it has now, so only the next arrival brings it back.
        Assert.Equal(1, await world.KeepAllAsync(face));
        Assert.Empty((await world.ListAsync()).Items);
        await world.AddAsync(face, 13, 1, Alex);
        await world.SaveAsync();
        Assert.Equal(1, Assert.Single((await world.ListAsync()).Items).SuspiciousCount);
    }

    // A move deletes and re-creates samples while a review that has read the old ones is about to save.
    [Theory]
    [InlineData(1)]
    [InlineData(int.MaxValue)]
    public async Task Review_OutlivesSamplesThatDisappearBeforeItSaves(int failures)
    {
        var race = new BeforeFindingsAreInserted();
        await using var world = await World.CreateAsync(race);
        var face = await world.AddFaceAsync("Jane Example");
        await world.AddAsync(face, 101, 30, Jane);
        await world.AddAsync(face, 7, 3, Alex);
        await world.SaveAsync();
        Assert.Equal(3, Assert.Single((await world.ListAsync()).Items).SuspiciousCount);

        var arrivals = await world.AddAsync(face, 20, 6, Sam);
        await world.SaveAsync(review: false);
        var lost = 0;
        race.Act = async () =>
        {
            if (lost >= Math.Min(failures, 5))
                return;
            await using var other = world.CreateContext();
            var run = arrivals[lost++].SourceRunId;
            await other.Embeddings.Where(e => e.SourceRunId == run).ExecuteDeleteAsync(world.Ct);
        };
        await world.ReviewAsync(succeeds: failures == 1);
        race.Act = null;
        if (failures == 1)
        {
            Assert.Equal(1, lost);
            Assert.Equal(3 + 5, Assert.Single((await world.ListAsync()).Items).SuspiciousCount);
            return;
        }

        // It gave up after a few attempts and still shows what it knew. The next read makes up for it.
        Assert.Equal(3, lost);
        Assert.Equal(3, await world.Db.Set<FaceAssignmentFinding>().CountAsync(world.Ct));
        Assert.Equal(3 + 3, Assert.Single((await world.ListAsync()).Items).SuspiciousCount);
    }

    [Fact]
    public async Task OnlyRequestsThatChangeFaces_AskForAnotherReview()
    {
        string[] unchanged = [nameof(FacesController.FindPost), nameof(FacesController.FindSimilarAppearances), nameof(FacesController.KeepSuspiciousAppearances)];
        var filter = new FaceLinkSuggestionRefreshFilter(NullLogger<FaceLinkSuggestionRefreshFilter>.Instance);
        foreach (var action in unchanged.Append(nameof(FacesController.MoveAppearances)))
        {
            var runner = new FaceAssignmentReviewRunner(NullLogger<FaceAssignmentReviewRunner>.Instance);
            var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddSingleton(runner).BuildServiceProvider() };
            http.Request.Method = "POST";
            var route = new RouteData();
            route.Values["controller"] = "Faces";
            var changes = runner.ChangeCount;
            var descriptor = new ActionDescriptor { EndpointMetadata = [.. typeof(FacesController).GetMethod(action)!.GetCustomAttributes(true)] };
            var context = new ActionContext(http, route, descriptor);
            await filter.OnActionExecutionAsync(new ActionExecutingContext(context, [], new Dictionary<string, object?>(), this),
                () => Task.FromResult(new ActionExecutedContext(context, [], this)));
            Assert.Equal(unchanged.Contains(action) ? changes : changes + 1, runner.ChangeCount);
        }
    }

    [Fact]
    public async Task FacesList_FiltersAndSortsBySuspiciousAppearancesOfTheUser()
    {
        await using var world = await World.CreateAsync();
        var jane = await world.AddFaceAsync("Jane Example");
        await world.AddAsync(jane, 101, 30, Jane);
        await world.AddAsync(jane, 7, 4, Alex);
        var alex = await world.AddFaceAsync("Alex Sample");
        await world.AddAsync(alex, 101, 30, Alex);
        var wrong = await world.AddAsync(alex, 1, 6, Jane);
        var unlinked = new Face { Label = "Unlinked" };
        world.Db.Add(unlinked);
        await world.SaveAsync();

        Assert.Equal([alex.Id, jane.Id], await world.FacesAsync(true));
        Assert.Equal([unlinked.Id], await world.FacesAsync(false));
        Assert.Equal([alex.Id, jane.Id, unlinked.Id], await world.FacesAsync(null));
        Assert.Equal([unlinked.Id, jane.Id, alex.Id], await world.FacesAsync(null, SortDirection.Asc));

        var listed = Assert.IsType<OkObjectResult>((await world.Controller.List(sort: "suspicious_count", direction: SortDirection.Desc, cancellationToken: world.Ct)).Result);
        Assert.Equal("Alex Sample", Assert.IsType<PaginatedResponse<FaceDto>>(listed.Value).Items[0].PerformerName);

        // It leaves out what this user marked correct, and only for this user.
        Assert.IsType<ConflictObjectResult>((await world.Controller.KeepSuspiciousAppearances(jane.Id, new(All: true, ExpectedCount: 3), world.Ct)).Result);
        Assert.Equal([alex.Id, jane.Id], await world.FacesAsync(true));
        Assert.IsType<OkObjectResult>((await world.Controller.KeepSuspiciousAppearances(jane.Id, new(All: true, ExpectedCount: 4), world.Ct)).Result);
        await world.KeepAsync(alex, [.. wrong.Take(3).Select(a => a.Id)]);
        Assert.Equal([alex.Id], await world.FacesAsync(true));
        await world.KeepAllAsync(alex);
        Assert.Empty(await world.FacesAsync(true));
        world.SignIn(11);
        Assert.Equal([alex.Id, jane.Id], await world.FacesAsync(true));

        // Neither the filter nor the order may tell a user without the review which faces are in doubt.
        world.SignIn(11, EntityKinds.Video);
        Assert.IsType<ForbidResult>((await world.Controller.List(suspicious: true, cancellationToken: world.Ct)).Result);
        Assert.IsType<ForbidResult>((await world.Controller.List(sort: "Suspicious_Count_desc", cancellationToken: world.Ct)).Result);
        Assert.IsType<ForbidResult>((await world.Controller.FindPost(new() { ObjectFilter = new() { SuspiciousCriterion = new() { Value = false } } }, world.Ct)).Result);
        Assert.IsType<OkObjectResult>((await world.Controller.List(cancellationToken: world.Ct)).Result);
    }

    [Fact]
    public async Task FacesListAndCount_ShowSavedFindingsWhileTheReviewRunsInTheBackground()
    {
        await using var world = await World.CreateAsync();
        var face = await world.AddFaceAsync("Jane Example");
        await world.AddAsync(face, 101, 30, Jane);
        await world.AddAsync(face, 7, 4, Alex);
        await world.SaveAsync(review: false);
        world.HoldBackgroundWork();

        // Nothing is saved yet, and neither read waits for it.
        Assert.Empty(await world.FacesAsync(true));
        Assert.Equal(0, await world.CountAsync());
        Assert.Empty(await world.Db.Set<FaceAssignmentFinding>().ToListAsync(world.Ct));

        world.StartBackgroundWork();
        await world.UntilAsync(async () => await world.CountAsync() == 1);
        Assert.Equal([face.Id], await world.FacesAsync(true));
    }

    [Fact]
    public async Task ChangedEvidence_RemovesOnlyTheRowsItTouches()
    {
        await using var world = await World.CreateAsync();
        var face = await world.AddFaceAsync("Jane Example");
        await world.AddAsync(face, 101, 30, Jane);
        var other = await world.AddFaceAsync("Alex Sample");
        var wrong = await world.AddAsync(face, 7, 4, Alex);
        await world.SaveAsync();
        var ids = await world.Db.Set<FaceAssignmentFinding>().ToDictionaryAsync(x => x.AppearanceId, x => x.Id, world.Ct);
        Assert.Equal(4, ids.Count);

        // Before the next review, a moved appearance and one with another vector are left out at once.
        await world.MoveAsync(other, wrong[0]);
        await world.Db.Embeddings.Where(e => e.SourceRunId == "run-8").ExecuteUpdateAsync(s => s.SetProperty(e => e.UpdatedAt, DateTime.UtcNow.AddDays(1)), world.Ct);
        Assert.Equal([wrong[2].Id, wrong[3].Id], (await world.PageAsync(face)).Items.Select(i => i.AppearanceId).Order());

        await world.ReviewAsync();
        var after = await world.Db.Set<FaceAssignmentFinding>().AsNoTracking().ToDictionaryAsync(x => x.AppearanceId, x => x.Id, world.Ct);
        Assert.Equal([wrong[1].Id, wrong[2].Id, wrong[3].Id], after.Keys.Order());
        Assert.Equal(ids[wrong[2].Id], after[wrong[2].Id]);
        Assert.NotEqual(ids[wrong[1].Id], after[wrong[1].Id]);

        // Unlinking and merging take the whole face out.
        await world.Db.Faces.Where(f => f.Id == face.Id).ExecuteUpdateAsync(s => s.SetProperty(f => f.MergedIntoFaceId, other.Id), world.Ct);
        Assert.Empty((await world.ListAsync()).Items);
        Assert.IsType<NotFoundResult>((await world.Controller.GetSuspiciousAppearances(face.Id, ct: world.Ct)).Result);
        await world.ReviewAsync();
        Assert.Empty(await world.Db.Set<FaceAssignmentFinding>().ToListAsync(world.Ct));
    }

    [Fact]
    public async Task SingleAppearance_NeedsIndependentSupportForAnotherPerformer()
    {
        await using var world = await World.CreateAsync();
        var source = await world.AddFaceAsync("Jane Example");
        // One video only, so there is no trusted reference and only the comparison with other performers is left.
        for (var i = 0; i < 3; i++)
            await world.AddAsync(source, 1, 1, Jane);
        var flagged = Assert.Single(await world.AddAsync(source, 1, 1, Alex));
        var other = await world.AddFaceAsync("Alex Sample");
        await world.AddAsync(other, 1, 3, Alex);
        await world.AddAsync(other, 4, 1, Alex, kind: "different");
        await world.SaveAsync();
        Assert.Empty((await world.ListAsync()).Items);

        // Two performers that match equally well explain nothing.
        await world.AddAsync(other, 4, 1, Alex);
        var rival = await world.AddFaceAsync("Sam Test");
        await world.AddAsync(rival, 2, 3, Alex);
        await world.SaveAsync();
        Assert.Empty((await world.ListAsync()).Items);

        await world.IgnoreAsync(rival);
        await world.ReviewAsync();
        var entry = Assert.Single((await world.ListAsync()).Items);
        Assert.Equal((source.Id, null, 1), (entry.FaceId, entry.Concern, entry.SuspiciousCount));
        var item = Assert.Single(entry.Preview);
        Assert.Equal((flagged.Id, other.PerformerId, "Alex Sample", 3), (item.AppearanceId, item.OtherPerformerId, item.OtherName, item.SupportingFiles));
        Assert.False((await world.PageAsync(source)).HasReference);

        // The finding rests on the alternative, so it goes when the alternative does, and its name with it.
        await world.IgnoreAsync(other);
        Assert.Equal(0, (await world.ListAsync()).TotalCount);
        Assert.Equal(0, (await world.PageAsync(source)).TotalCount);
    }

    [Fact]
    public async Task DeletedAlternative_LeavesTheSuspiciousAppearance()
    {
        await using var world = await World.CreateAsync();
        var face = await world.AddFaceAsync("Jane Example");
        await world.AddAsync(face, 101, 30, Jane);
        await world.AddAsync(face, 7, 1, Alex);
        var other = await world.AddFaceAsync("Alex Sample");
        await world.AddAsync(other, 9, 4, Alex);
        await world.SaveAsync();
        Assert.All((await world.PageAsync(face)).Items, item => Assert.Equal("Alex Sample", item.OtherName));

        await world.Db.Performers.Where(p => p.Id == other.PerformerId).ExecuteDeleteAsync(world.Ct);
        var page = await world.PageAsync(face);
        Assert.Equal(1, page.SuspiciousCount);
        Assert.All(page.Items, item => Assert.Equal((null, null, null), (item.OtherPerformerId, item.OtherName, item.OtherDetectionId)));
    }

    [Fact]
    public async Task SelectSimilar_ComparesWithEachSelectedAppearance()
    {
        await using var world = await World.CreateAsync();
        var face = await world.AddFaceAsync("Jane Example");
        await world.AddAsync(face, 101, 30, Jane);
        var alex = await world.AddAsync(face, 7, 4, Alex);
        // Similar to Alex, but closer to Jane.
        var between = Assert.Single(await world.AddAsync(face, 11, 1, [.8f, .6f, 0, 0]));
        var sam = await world.AddAsync(face, 12, 3, Sam);
        var bare = new FaceAppearance { FaceId = face.Id, HostType = FaceAppearanceHostType.Video, HostId = 15, SourceKey = "test", SourceRunId = "run", GroupKey = "no-vector" };
        world.Db.Add(bare);
        await world.SaveAsync();
        var before = await world.Db.FaceAppearances.AsNoTracking().Where(a => a.FaceId == face.Id).CountAsync(world.Ct);

        var one = await world.SimilarAsync(face, alex[0].Id);
        Assert.Equal(alex[1..].Select(a => a.Id), one.Items.Select(i => i.AppearanceId).Order());
        Assert.All(one.Items, i => Assert.Equal(1f, i.Match!.Value, 3));
        Assert.DoesNotContain(one.Items, i => i.AppearanceId == between.Id);

        // The average of two people looks like neither.
        var two = await world.SimilarAsync(face, alex[0].Id, sam[0].Id);
        Assert.Equal(alex[1..].Concat(sam[1..]).Select(a => a.Id), two.Items.Select(i => i.AppearanceId).Order());

        var none = await world.SimilarAsync(face, bare.Id);
        Assert.Equal((0, 0, 0), (none.Items.Count, none.TotalCount, none.SelectionCompared));
        Assert.Equal(1, (await world.SimilarAsync(face, bare.Id, sam[0].Id)).SelectionCompared);

        // What the user marked correct is not offered again.
        Assert.Equal(1, await world.KeepAsync(face, alex[1].Id));
        Assert.Equal(alex[2..].Select(a => a.Id), (await world.SimilarAsync(face, alex[0].Id)).Items.Select(i => i.AppearanceId).Order());
        Assert.Equal(before, await world.Db.FaceAppearances.CountAsync(a => a.FaceId == face.Id, world.Ct));
        Assert.IsType<BadRequestObjectResult>((await world.Controller.FindSimilarAppearances(face.Id, new([]), world.Ct)).Result);
    }

    [Fact]
    public async Task AppearancesThatAMoveCannotTellApart_HaveNoGroupKey()
    {
        await using var world = await World.CreateAsync();
        var face = await world.AddFaceAsync("Jane Example");
        await world.AddAsync(face, 101, 30, Jane);
        var wrong = await world.AddAsync(face, 7, 3, Alex);
        world.Db.Add(new FaceAppearance { FaceId = face.Id, HostType = FaceAppearanceHostType.Video, HostId = 8, SourceKey = "test",
            SourceRunId = "older", GroupKey = wrong[1].GroupKey!.ToUpperInvariant() });
        await world.SaveAsync();

        var keys = (await world.PageAsync(face)).Items.ToDictionary(i => i.AppearanceId, i => i.GroupKey);
        Assert.Null(keys[wrong[1].Id]);
        Assert.Equal(wrong[0].GroupKey, keys[wrong[0].Id]);
        Assert.Equal([wrong[2].Id], (await world.SimilarAsync(face, wrong[0].Id)).Items.Select(i => i.AppearanceId));
    }

    [Fact]
    public async Task UsersWhoCannotSeeEverythingCompared_AreRefused()
    {
        await using var world = await World.CreateAsync();
        var face = await world.AddFaceAsync("Jane Example");
        await world.AddAsync(face, 101, 30, Jane);
        var wrong = await world.AddAsync(face, 7, 2, Alex);
        await world.SaveAsync();

        await world.Db.Videos.Where(v => v.Id == 7).ExecuteDeleteAsync(world.Ct);
        Assert.Equal(1, Assert.Single((await world.ListAsync()).Items).SuspiciousCount);

        foreach (var kind in new[] { EntityKinds.Video, EntityKinds.Image, EntityKinds.Performer })
        {
            world.SignIn(7, restricted: kind);
            await AssertRefusedAsync();
        }
        world.SignIn(7, permissions: [PermissionKeys.FacesRead, PermissionKeys.FacesWrite, PermissionKeys.PerformersRead, PermissionKeys.VideosRead, PermissionKeys.ImagesRead]);
        await AssertRefusedAsync();

        async Task AssertRefusedAsync()
        {
            Assert.IsType<ForbidResult>((await world.Controller.GetAssignments(null, ct: world.Ct)).Result);
            Assert.IsType<ForbidResult>((await world.Controller.GetSuspiciousAppearances(face.Id, ct: world.Ct)).Result);
            Assert.IsType<ForbidResult>((await world.Controller.FindSimilarAppearances(face.Id, new([wrong[1].Id]), world.Ct)).Result);
            Assert.IsType<ForbidResult>((await world.Controller.KeepSuspiciousAppearances(face.Id, new(All: true), world.Ct)).Result);
        }
    }

    [Fact]
    public async Task Reads_TakeTheSameQueriesForFewAndManyRows()
    {
        var commands = new CommandTextRecorder();
        await using var world = await World.CreateAsync(commands);
        var first = await world.AddFaceAsync("Jane Example");
        await world.AddAsync(first, 101, 30, Jane);
        await world.AddAsync(first, 7, 2, Alex);
        await world.SaveAsync();
        var few = await CountAsync();

        await world.AddAsync(first, 9, 12, Alex);
        foreach (var name in new[] { "Sam Test", "Robin Demo", "Kim Trial" })
        {
            var face = await world.AddFaceAsync(name);
            await world.AddAsync(face, 101, 30, Jane);
            await world.AddAsync(face, 7, 5, Sam);
        }
        await world.SaveAsync();
        Assert.Equal(4, (await world.ListAsync()).TotalCount);
        Assert.Equal(few, await CountAsync());

        async Task<int> CountAsync()
        {
            commands.Texts.Clear();
            await world.ListAsync();
            await world.PageAsync(first);
            return commands.Texts.Count;
        }
    }

    // Joining the two tables on keys inside the JSON made PostgreSQL read every appearance of a face again for each
    // of its samples, so a face with thousands of appearances took longer to review than a request may last.
    [Fact]
    public async Task Review_NeverPairsAppearancesWithSamplesInOneQuery()
    {
        var commands = new CommandTextRecorder();
        await using var world = await World.CreateAsync(commands);
        commands.Texts.Clear();

        await FaceAssignmentReview.LoadTracksAsync(world.Db, null, world.Ct);
        await FaceAssignmentReview.LoadTracksAsync(world.Db, 1, world.Ct);

        Assert.Contains(commands.Texts, text => text.Contains("face_appearances"));
        Assert.Contains(commands.Texts, text => text.Contains("embeddings"));
        Assert.DoesNotContain(commands.Texts, text => text.Contains("face_appearances") && text.Contains("embeddings"));
    }

    [Fact]
    public async Task Migration_TurnsFindingsAndDecisionsIntoRowsPerAppearance()
    {
        await using var world = await World.CreateAsync();
        var mixed = await world.AddFaceAsync("Jane Example");
        await world.AddAsync(mixed, 101, 30, Jane);
        var wrong = await world.AddAsync(mixed, 7, 5, Alex);
        var single = await world.AddFaceAsync("Sam Test");
        var lone = Assert.Single(await world.AddAsync(single, 12, 1, Alex));
        await world.SaveAsync(review: false);
        var strong = await world.Db.FaceAppearances.FirstAsync(a => a.FaceId == mixed.Id && a.HostId == 101, world.Ct);
        var migrator = world.Db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261225090200_AddVideoFileProbeMetadata", world.Ct);

        async Task<int> EmbeddingOf(FaceAppearance a) => await world.Db.Embeddings.Where(e => e.SourceRunId == a.SourceRunId && e.HostId == a.FaceId).Select(e => e.Id).SingleAsync(world.Ct);
        async Task<int> InsertAsync(FaceAppearance a, Face face, string? concern, int? otherPerformer)
            => (await world.Db.Database.SqlQueryRaw<int>("""
                INSERT INTO face_assignment_findings ("PerformerId", "FaceId", "AppearanceId", "EmbeddingId", "EmbeddingUpdatedAt", "HostType", "HostId",
                    "ComparisonId", "OtherPerformerId", "OtherAppearanceId", "SupportingFiles", "Margin", "Concern", "FileCount", "SampleCount")
                SELECT {0}, {1}, {2}, e."Id", e."UpdatedAt", (SELECT "HostType" FROM face_appearances WHERE "Id" = {2}), {3}, {4}, {5}, CASE WHEN {5} IS NULL THEN NULL ELSE {4} END, 0, 1, {6}, 11, 11
                FROM embeddings e WHERE e."Id" = {7} RETURNING "Id" AS "Value"
                """, face.PerformerId!, face.Id, a.Id, a.HostId, strong.Id, new Npgsql.NpgsqlParameter { Value = (object?)otherPerformer ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Integer },
                new Npgsql.NpgsqlParameter { Value = (object?)concern ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text }, await EmbeddingOf(a)).ToListAsync(world.Ct)).Single();
        var kept = await InsertAsync(wrong[0], mixed, "mixed", null);
        var keptSingle = await InsertAsync(lone, single, null, mixed.PerformerId);
        foreach (var (sample, similarity) in new[] { (wrong[0], 0f), (wrong[1], .05f), (wrong[2], .2f), (strong, .99f) })
            await world.Db.Database.ExecuteSqlRawAsync("""
                INSERT INTO face_assignment_samples SELECT {0}, {1}, e."Id", e."UpdatedAt", {2} FROM embeddings e WHERE e."Id" = {3}
                """, [kept, sample.Id, similarity, await EmbeddingOf(sample)], world.Ct);
        foreach (var finding in new[] { kept, keptSingle })
            await world.Db.Database.ExecuteSqlRawAsync("INSERT INTO face_assignment_confirmations VALUES ({0}, 7)", [finding], world.Ct);

        await migrator.MigrateAsync(cancellationToken: world.Ct);
        world.Db.ChangeTracker.Clear();
        var rows = await world.Db.Set<FaceAssignmentFinding>().AsNoTracking().Include(x => x.KeptBy).ToListAsync(world.Ct);
        Assert.Equal(new[] { wrong[0].Id, wrong[1].Id, wrong[2].Id, lone.Id }.Order(), rows.Select(r => r.AppearanceId).Order());
        Assert.All(rows, row => Assert.Equal([7], row.KeptBy.Select(u => u.Id)));
        Assert.Equal("mixed", (await world.Db.Set<FaceAssignmentSummary>().SingleAsync(s => s.FaceId == mixed.Id, world.Ct)).Concern);

        // The two that were never stored come up once; the decisions on the others hold.
        await world.ReviewAsync();
        Assert.Equal([wrong[3].Id, wrong[4].Id], (await world.PageAsync(mixed)).Items.Select(i => i.AppearanceId).Order());

        await migrator.MigrateAsync("20261225090200_AddVideoFileProbeMetadata", world.Ct);
        await migrator.MigrateAsync(cancellationToken: world.Ct);
    }

    private sealed class CommandTextRecorder : DbCommandInterceptor
    {
        public List<string> Texts { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Texts.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    /// <summary>Lets something else happen at the last moment before a review adds its findings.</summary>
    private sealed class BeforeFindingsAreInserted : DbCommandInterceptor
    {
        public Func<Task>? Act { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Act is { } act && command.CommandText.Contains("INSERT INTO face_assignment_findings", StringComparison.Ordinal))
                await act();
            return result;
        }
    }

    private sealed class ReviewEvidence : IFaceReviewEvidenceProvider
    {
        public Task<IReadOnlyDictionary<int, FaceReviewSupport>> CompareAsync(
            int performerId, int reviewerId, IReadOnlyCollection<int> candidateIds, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyDictionary<int, FaceReviewSupport>>(new Dictionary<int, FaceReviewSupport>());
    }

    private sealed class NoBlobs : IBlobService
    {
        public Task<string> StoreBlobAsync(Stream data, string contentType, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<(Stream Stream, string ContentType)?> GetBlobAsync(string blobId, CancellationToken ct = default) => Task.FromResult<(Stream, string)?>(null);
        public Task DeleteBlobAsync(string blobId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FailureLog : ILogger<FaceAssignmentReviewRunner>
    {
        public Exception? Failure { get; private set; }
        public void Clear() => Failure = null;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Failure ??= exception;
    }

    private sealed class BackgroundScopes(ServiceProvider services) : IServiceScopeFactory
    {
        public ManualResetEventSlim Start { get; } = new(true);

        public IServiceScope CreateScope()
        {
            Assert.True(Start.Wait(TimeSpan.FromSeconds(30)));
            return services.CreateScope();
        }
    }

    /// <summary>A library of 70 videos with a controller for it, signed in as an administrator.</summary>
    private sealed class World : IAsyncDisposable
    {
        private readonly CovePostgresDatabase _database;
        private readonly CurrentPrincipalAccessor _principal = new();
        private readonly FailureLog _log = new();
        private readonly BackgroundScopes _scopes;
        private readonly FaceAssignmentReviewRunner _runner;
        private readonly FacesController _controller;
        private CovePrincipal _signedIn = null!;
        private int _sequence;

        private World(CovePostgresDatabase database, DbCommandInterceptor? interceptor)
        {
            _database = database;
            _scopes = new BackgroundScopes(new ServiceCollection().AddScoped(_ => CreateContext()).BuildServiceProvider());
            _runner = new FaceAssignmentReviewRunner(_log, _scopes);
            Db = new CoveContext(database.CreateOptions(builder =>
            {
                if (interceptor is not null)
                    builder.AddInterceptors(interceptor);
            }), _principal);
            var exchange = new ExtensionServiceExchange();
            exchange.Publish<IFaceReviewEvidenceProvider>("test", new ReviewEvidence());
            _controller = new FacesController(Db, new EmbeddingService(Db, []), new NoBlobs(), new FacePerformerPropagationService(Db), [],
                NullLogger<FacesController>.Instance, principalAccessor: _principal, serviceExchange: exchange)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext { RequestServices = new ServiceCollection().AddSingleton(_runner).BuildServiceProvider() },
                },
            };
        }

        public CoveContext Db { get; }

        /// <summary>A second connection, as another request has.</summary>
        public CoveContext CreateContext() => new(_database.CreateOptions(), _principal);

        /// <summary>The controller, signed in. The principal belongs to the async flow, so each caller's flow needs it set.</summary>
        public FacesController Controller
        {
            get
            {
                _principal.Set(_signedIn);
                return _controller;
            }
        }

        public CancellationToken Ct => TestContext.Current.CancellationToken;

        public static async Task<World> CreateAsync(DbCommandInterceptor? interceptor = null)
        {
            var world = new World(await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken), interceptor);
            world.Db.AddRange(new User { Id = 7, Username = "tester", PasswordHash = "test" }, new User { Id = 11, Username = "other", PasswordHash = "test" });
            world.Db.AddRange(Enumerable.Range(1, 40).Concat(Enumerable.Range(101, 30)).Select(id => new Video { Id = id, Title = $"Video {id}" }));
            await world.Db.SaveChangesAsync(world.Ct);
            await world._database.SyncIdentitySequencesAsync(world.Ct);
            world.SignIn(7);
            return world;
        }

        public void SignIn(int userId, string? restricted = null, string[]? permissions = null) => _signedIn = new CovePrincipal
        {
            UserId = userId, Username = "tester", Kind = PrincipalKind.User, Roles = new HashSet<string>(),
            Permissions = new HashSet<string>(permissions ?? [PermissionKeys.All], StringComparer.OrdinalIgnoreCase),
            ReadRestrictedEntityKinds = restricted is null ? new HashSet<string>() : new HashSet<string> { restricted },
        };

        public async Task<Face> AddFaceAsync(string performer)
        {
            var added = new Performer { Name = performer };
            Db.Add(added);
            await Db.SaveChangesAsync(Ct);
            return await AddFaceAsync(added.Id);
        }

        public async Task<Face> AddFaceAsync(int performerId)
        {
            var face = new Face { PerformerId = performerId };
            Db.Add(face);
            await Db.SaveChangesAsync(Ct);
            return face;
        }

        /// <summary>Adds one appearance with this vector in each of the videos from <paramref name="firstHost"/> on.</summary>
        public async Task<FaceAppearance[]> AddAsync(Face face, int firstHost, int hosts, float[] vector, string kind = "face")
        {
            var added = new List<FaceAppearance>();
            for (var host = firstHost; host < firstHost + hosts; host++)
            {
                var key = $"track-{++_sequence}";
                var meta = JsonSerializer.SerializeToDocument(new { assetId = $"{host}", trackKey = key });
                var appearance = new FaceAppearance { FaceId = face.Id, HostType = FaceAppearanceHostType.Video, HostId = host,
                    SourceRunId = $"run-{host}", SourceKey = "test", GroupKey = key, Payload = meta };
                Db.Add(appearance);
                Db.Add(new Embedding { HostId = face.Id, HostType = EmbeddingHostType.Face, Modality = EmbeddingModality.Face, Kind = kind,
                    Dim = vector.Length, Vector = new(vector), SourceKey = "test", SourceRunId = appearance.SourceRunId, Meta = meta });
                added.Add(appearance);
            }
            await Db.SaveChangesAsync(Ct);
            return [.. added];
        }

        public async Task SaveAsync(bool review = true)
        {
            await Db.SaveChangesAsync(Ct);
            if (review)
                await ReviewAsync();
        }

        public Task IgnoreAsync(Face face)
            => Db.Faces.Where(f => f.Id == face.Id).ExecuteUpdateAsync(s => s.SetProperty(f => f.Ignored, true), Ct);

        public async Task ReviewAsync(bool succeeds = true)
        {
            Db.ChangeTracker.Clear();
            _runner.LinkedFacesChanged();
            _principal.Set(_signedIn);
            await _runner.EnsureCurrentAsync(Db);
            // The runner keeps the last findings when a review fails, which would hide the failure from a test.
            Assert.Equal(succeeds, _log.Failure is null);
            _log.Clear();
            Db.ChangeTracker.Clear();
        }

        /// <summary>Moves appearances with their vectors, as a provider does.</summary>
        public async Task MoveAsync(Face target, params FaceAppearance[] appearances)
        {
            foreach (var appearance in appearances)
            {
                await Db.Embeddings.Where(e => e.HostId == appearance.FaceId && e.SourceRunId == appearance.SourceRunId)
                    .ExecuteUpdateAsync(s => s.SetProperty(e => e.HostId, target.Id), Ct);
                await Db.FaceAppearances.Where(a => a.Id == appearance.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.FaceId, target.Id), Ct);
            }
        }

        public async Task<PaginatedResponse<FacesController.SuspiciousFace>> ListAsync(int? performerId = null)
            => Ok(await Controller.GetAssignments(performerId, ct: Ct));

        public async Task<int> CountAsync() => Ok(await Controller.GetAssignments(null, perPage: 0, ct: Ct)).TotalCount;

        /// <summary>The ids on the faces list, with the most suspicious faces first unless asked otherwise.</summary>
        public async Task<int[]> FacesAsync(bool? suspicious, SortDirection direction = SortDirection.Desc)
            => [.. Ok(await Controller.List(suspicious: suspicious, sort: "suspicious_count", direction: direction, cancellationToken: Ct)).Items.Select(f => f.Id)];

        /// <summary>Makes a review in the background wait until the test lets it start.</summary>
        public void HoldBackgroundWork() => _scopes.Start.Reset();
        public void StartBackgroundWork() => _scopes.Start.Set();

        public async Task UntilAsync(Func<Task<bool>> done)
        {
            for (var i = 0; !await done(); i++)
            {
                Assert.True(i < 200, "The background review did not finish in time.");
                await Task.Delay(50, Ct);
            }
        }

        public async Task<FacesController.SuspiciousAppearancePage> PageAsync(Face face, bool includeLess = false, int page = 1, int perPage = 60)
            => Ok(await Controller.GetSuspiciousAppearances(face.Id, includeLess, page, perPage, Ct));

        public async Task<FacesController.SimilarAppearances> SimilarAsync(Face face, params int[] ids)
            => Ok(await Controller.FindSimilarAppearances(face.Id, new(ids), Ct));

        public async Task<int> KeepAsync(Face face, params int[] ids)
            => Ok(await Controller.KeepSuspiciousAppearances(face.Id, new(ids), Ct)).KeptCount;

        public async Task<int> KeepAllAsync(Face face)
            => Ok(await Controller.KeepSuspiciousAppearances(face.Id, new(All: true), Ct)).KeptCount;

        private static T Ok<T>(ActionResult<T> result)
            => Assert.IsType<T>(Assert.IsType<OkObjectResult>(result.Result).Value);

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _database.DisposeAsync();
        }
    }
}
