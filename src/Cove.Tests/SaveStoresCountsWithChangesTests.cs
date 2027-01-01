using System.Data;
using System.Data.Common;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Data;
using Cove.Data.Services;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Cove.Tests;

/// <summary>
/// A save stores the changed rows first, and then the values that it computes from those rows. A video
/// that is stored without its main file cannot be played, and no scan repairs it.
/// </summary>
[RequiresPostgres]
public sealed class SaveStoresCountsWithChangesTests(CovePostgresDatabase database) : IClassFixture<CovePostgresDatabase>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewVideo_IsCompleteAsSoonAsItIsCommitted(bool isAsync)
    {
        var name = $"complete-{isAsync}.mp4";
        await using (var db = Create(new AtCommit(committed: () => throw new InvalidOperationException("stopped"))))
        {
            db.Videos.Add(new Video { Title = name, Files = [File(name, size: 7), File("b-" + name, size: 9)] });
            await Assert.ThrowsAsync<InvalidOperationException>(() => SaveAsync(db, isAsync, Ct));
        }

        await using var check = database.CreateContext();
        var stored = await check.Videos.Include(video => video.Files).SingleAsync(video => video.Title == name, Ct);
        Assert.Equal(stored.Files.Min(file => file.Id), stored.PrimaryFileId);
        Assert.Equal(2, stored.FileCount);
        Assert.Equal(5, stored.MaxDuration);
        Assert.Equal(640, stored.MaxResolution);
        Assert.Equal(9, stored.MaxFileSize);
        Assert.Equal(stored.Files.Min(file => file.Path), stored.MinPath);
        Assert.Contains("complete", stored.FileSearchText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NewVideoThatItsUserCannotRead_GetsItsMainFile()
    {
        var principal = new CurrentPrincipalAccessor();
        principal.Set(new CovePrincipal
        {
            UserId = 1,
            Username = "no-read",
            Kind = PrincipalKind.User,
            Permissions = new HashSet<string>(),
            Roles = new HashSet<string>(),
        });
        await using (var db = new CoveContext(Options(new AtCommit(committed: () => throw new InvalidOperationException("stopped"))), principal))
        {
            db.Videos.Add(new Video { Title = "no-read", Files = [File("no-read.mp4")] });
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct));
        }

        await using var check = database.CreateContext();
        Assert.NotNull((await check.Videos.SingleAsync(video => video.Title == "no-read", Ct)).PrimaryFileId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewVideo_IsStoredWithoutAConflictWithItsOwnMainFile(bool isAsync)
    {
        var conflicts = new CountConflicts();
        await using var db = Create(conflicts);
        var video = new Video { Title = "own", Files = [File($"own-{isAsync}.mp4")] };
        db.Videos.Add(video);

        await SaveAsync(db, isAsync, Ct);

        Assert.Equal(0, conflicts.Count);
        Assert.Equal(video.Files.Single().Id, video.PrimaryFileId);
    }

    [Fact]
    public async Task SaveThatIsCancelledAfterItsCommit_StillStoresTheCounts()
    {
        var taggedId = await SeedAsync("cancelled-tagged", "cancelled-tagged.mp4");
        using var stop = new CancellationTokenSource();
        await using var db = Create(new AtCommit(committed: () =>
        {
            stop.Cancel();
            return Task.CompletedTask;
        }));
        var tag = new Tag { Name = "cancelled" };
        var video = new Video { Title = "cancelled", Files = [File("cancelled.mp4")], VideoTags = [new VideoTag { Tag = tag }] };
        db.Videos.Add(video);
        db.Set<TagApplication>().Add(new TagApplication { HostType = AffinityHostType.Video, HostId = taggedId, Tag = tag });

        await db.SaveChangesAsync(stop.Token);

        await using var check = database.CreateContext();
        Assert.Equal(2, (await check.Tags.SingleAsync(row => row.Id == tag.Id, Ct)).VideoCount);
        Assert.Equal(video.Files.Single().Id, (await check.Videos.SingleAsync(row => row.Id == video.Id, Ct)).PrimaryFileId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveThatIsRetriedAfterTheMainFileWasSet_StoresOneCompleteVideo(bool isAsync)
    {
        var name = $"retried-{isAsync}.mp4";
        var failure = new AfterMainFileUpdate(new PostgresException("deadlock", "ERROR", "ERROR", PostgresErrorCodes.DeadlockDetected));
        await using var db = Create(failure);
        var file = File(name);
        file.ProbeMetadata = null!; // EF cannot insert an owned JSON value a second time.
        var video = new Video { Title = name, Files = [file] };
        db.Videos.Add(video);

        await SaveAsync(db, isAsync, Ct);

        Assert.True(failure.HasFailed);
        Assert.Equal(video.Files.Single().Id, video.PrimaryFileId);
        Assert.Equal(EntityState.Unchanged, db.Entry(video).State);
        video.Title = name + " again";
        await SaveAsync(db, isAsync, Ct);

        await using var check = database.CreateContext();
        var stored = await check.Videos.Include(row => row.Files).SingleAsync(row => row.Title!.StartsWith(name), Ct);
        Assert.Equal(name + " again", stored.Title);
        Assert.Equal(stored.Files.Single().Id, stored.PrimaryFileId);
    }

    [Fact]
    public async Task SaveThatFailsAfterTheMainFileWasSet_LeavesAVideoThatCanBeAddedAgain()
    {
        await using var db = Create(new AfterMainFileUpdate(new InvalidOperationException("failed")));
        var video = new Video { Title = "again", Files = [File("again.mp4")] };
        db.Videos.Add(video);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(Ct));
        Assert.Equal(0, video.Id);
        Assert.Null(video.PrimaryFileId);

        await db.SaveChangesAsync(Ct);

        await using var check = database.CreateContext();
        var stored = await check.Videos.Include(row => row.Files).SingleAsync(row => row.Title == "again", Ct);
        Assert.Equal(stored.Files.Single().Id, stored.PrimaryFileId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MainFileThatAnotherSessionChanged_IsKeptAndDoesNotFailTheSave(bool isAsync)
    {
        var name = $"renamed-{isAsync}";
        var videoId = await SeedAsync(name, name + "-a.mp4", name + "-b.mp4");
        await using (var seed = database.CreateContext())
        {
            for (var i = 0; i < 10; i++)
                seed.Videos.Add(new Video { Title = name, Files = [File($"{name}-{i}.mp4")] });
            await seed.SaveChangesAsync(Ct);
        }

        var conflicts = new CountConflicts();
        var reads = new RetryReads(conflicts);
        await using var db = Create(conflicts, reads);
        var siblings = await db.Videos.Include(video => video.Files)
            .Where(video => video.Title == name && video.Id != videoId).ToListAsync(Ct);
        foreach (var sibling in siblings)
            sibling.Files.Single().Size = 99;
        var tracked = await db.Videos.Include(video => video.Files).SingleAsync(video => video.Id == videoId, Ct);
        var otherId = tracked.Files.Single(file => file.Id != tracked.PrimaryFileId).Id;
        await using (var other = database.CreateContext())
        {
            await other.Videos.Where(video => video.Id == videoId)
                .ExecuteUpdateAsync(set => set.SetProperty(video => video.PrimaryFileId, otherId), Ct);
        }

        var file = tracked.Files.Single(file => file.Basename == name + "-a.mp4");
        file.Basename = name + "-0.mp4";
        file.Size = 99;
        await SaveAsync(db, isAsync, Ct);

        Assert.Equal(1, conflicts.Count);
        // One batch reload plus the video and file queries for metric recomputation.
        Assert.InRange(reads.Count, 1, 3);
        Assert.Equal(otherId, tracked.PrimaryFileId);
        await using var check = database.CreateContext();
        var stored = await check.Videos.Include(video => video.Files).SingleAsync(video => video.Id == videoId, Ct);
        Assert.Equal(11, await check.Videos.CountAsync(video => video.Title == name && video.MaxFileSize == 99, Ct));
        Assert.Equal(otherId, stored.PrimaryFileId);
        Assert.Equal(99, stored.MaxFileSize);
        Assert.Equal(stored.Files.Min(row => row.Path), stored.MinPath);
        Assert.Contains(stored.Files, row => row.Basename == name + "-0.mp4");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TagThatIsDeletedBeforeItsCountIsStored_DoesNotFailTheSave(bool isAsync)
    {
        var name = $"deleted-tag-{isAsync}";
        var videoId = await SeedAsync(name, name + ".mp4");
        int tagId;
        await using (var seed = database.CreateContext())
        {
            var tag = new Tag { Name = name };
            seed.Tags.Add(tag);
            await seed.SaveChangesAsync(Ct);
            tagId = tag.Id;
        }

        await using var db = Create(new BeforeSecondSave(async () =>
        {
            await using var other = database.CreateContext();
            await other.Tags.Where(tag => tag.Id == tagId).ExecuteDeleteAsync(Ct);
        }));
        db.Set<VideoTag>().Add(new VideoTag { VideoId = videoId, TagId = tagId });

        await SaveAsync(db, isAsync, Ct);

        Assert.DoesNotContain(db.ChangeTracker.Entries(), entry => entry.State != EntityState.Unchanged);
    }

    [Fact]
    public async Task FileAndTagThatAnotherSessionAddsBeforeTheCommit_AreCounted()
    {
        var videoId = await SeedAsync("counted", "counted.mp4");
        var taggedId = await SeedAsync("counted-tagged", "counted-tagged.mp4");
        var otherTaggedId = await SeedAsync("counted-other", "counted-other.mp4");
        int tagId;
        await using (var seed = database.CreateContext())
        {
            var tag = new Tag { Name = "counted" };
            seed.Tags.Add(tag);
            await seed.SaveChangesAsync(Ct);
            tagId = tag.Id;
        }

        await using (var db = Create(new AtCommit(committing: async () =>
        {
            await using var other = database.CreateContext();
            other.VideoFiles.Add(File("counted-2.mp4", videoId));
            other.Set<VideoTag>().Add(new VideoTag { VideoId = otherTaggedId, TagId = tagId });
            await other.SaveChangesAsync(Ct);
        })))
        {
            db.VideoFiles.Add(File("counted-3.mp4", videoId));
            db.Set<VideoTag>().Add(new VideoTag { VideoId = taggedId, TagId = tagId });
            await db.SaveChangesAsync(Ct);
        }

        await using var check = database.CreateContext();
        Assert.Equal(3, (await check.Videos.SingleAsync(video => video.Id == videoId, Ct)).FileCount);
        Assert.Equal(2, (await check.Tags.SingleAsync(tag => tag.Id == tagId, Ct)).VideoCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SaveInATransactionOfItsCaller_IsCompleteBeforeTheCommitAndLeavesNothingAfterARollback(bool isAsync)
    {
        var name = $"caller-{isAsync}.mp4";
        await using (var db = database.CreateContext())
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, Ct);
            var video = new Video { Title = name, Files = [File(name)] };
            db.Videos.Add(video);
            await SaveAsync(db, isAsync, Ct);

            var stored = await db.Videos.AsNoTracking().SingleAsync(row => row.Title == name, Ct);
            Assert.Equal(video.Files.Single().Id, stored.PrimaryFileId);
            Assert.Equal(1, stored.FileCount);
            await transaction.RollbackAsync(Ct);
        }

        await using var check = database.CreateContext();
        Assert.False(await check.Videos.AnyAsync(video => video.Title == name, Ct));
        Assert.False(await check.VideoFiles.AnyAsync(file => file.Basename == name, Ct));
    }

    private async Task<int> SeedAsync(string title, params string[] files)
    {
        await using var seed = database.CreateContext();
        var video = new Video { Title = title, Files = [.. files.Select(name => File(name))] };
        seed.Videos.Add(video);
        await seed.SaveChangesAsync(Ct);
        return video.Id;
    }

    private static Task<int> SaveAsync(CoveContext db, bool isAsync, CancellationToken cancellationToken)
        => isAsync ? db.SaveChangesAsync(cancellationToken) : Task.Run(() => db.SaveChanges(), CancellationToken.None);

    private CoveContext Create(params IInterceptor[] interceptors) => new(Options(interceptors));

    private DbContextOptions<CoveContext> Options(params IInterceptor[] interceptors)
        => database.CreateOptions(options => options
            .UseNpgsql(database.DataSource, npgsql => npgsql.EnableCoveRetryOnFailure(maxRetryDelay: TimeSpan.FromMilliseconds(20)))
            .AddInterceptors(interceptors));

    private static VideoFile File(string name, int? videoId = null, long size = 10) => new()
    {
        Basename = name,
        VideoId = videoId,
        ParentFolder = new Folder { Path = "/library/" + name },
        Size = size,
        Duration = 5,
        Width = 640,
        Height = 480,
        ModTime = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
    };

    /// <summary>Acts once, just before or just after the first commit of the context.</summary>
    private sealed class AtCommit(Func<Task>? committing = null, Func<Task>? committed = null) : DbTransactionInterceptor
    {
        private Func<Task>? _committing = committing;
        private Func<Task>? _committed = committed;

        public override InterceptionResult TransactionCommitting(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result)
        {
            Interlocked.Exchange(ref _committing, null)?.Invoke().GetAwaiter().GetResult();
            return result;
        }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _committing, null) is { } act) await act();
            return result;
        }

        public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
            => Interlocked.Exchange(ref _committed, null)?.Invoke().GetAwaiter().GetResult();

        public override async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _committed, null) is { } act) await act();
        }
    }

    /// <summary>Fails once, after the statement that sets the main file of the new videos.</summary>
    private sealed class AfterMainFileUpdate(Exception failure) : DbCommandInterceptor
    {
        public bool HasFailed { get; private set; }

        public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
        {
            Fail(command);
            return result;
        }

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            Fail(command);
            return ValueTask.FromResult(result);
        }

        private void Fail(DbCommand command)
        {
            if (HasFailed || !command.CommandText.Contains("SET \"PrimaryFileId\"", StringComparison.Ordinal)) return;
            HasFailed = true;
            throw failure;
        }
    }

    private sealed class RetryReads(CountConflicts conflicts) : DbCommandInterceptor
    {
        public int Count { get; private set; }

        private void Observe(DbCommand command)
        {
            if (conflicts.Count > 0 && command.CommandText.StartsWith("SELECT", StringComparison.Ordinal))
                Count++;
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Observe(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Observe(command);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class CountConflicts : SaveChangesInterceptor
    {
        public int Count { get; private set; }

        public override InterceptionResult ThrowingConcurrencyException(ConcurrencyExceptionEventData eventData, InterceptionResult result)
        {
            Count++;
            return result;
        }

        public override ValueTask<InterceptionResult> ThrowingConcurrencyExceptionAsync(ConcurrencyExceptionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Acts once, just before the save that stores the counts.</summary>
    private sealed class BeforeSecondSave(Func<Task> act) : SaveChangesInterceptor
    {
        private int _saves;

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            if (++_saves == 2) act().GetAwaiter().GetResult();
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (++_saves == 2) await act();
            return result;
        }
    }
}
