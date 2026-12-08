using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cove.Data.Configuration;

public sealed class FileHealthRunConfiguration : IEntityTypeConfiguration<FileHealthRun>
{
    public void Configure(EntityTypeBuilder<FileHealthRun> builder)
    {
        builder.ToTable("file_health_runs");
        builder.HasKey(run => run.Id);
        builder.Property(run => run.OwnerKey).HasMaxLength(96);
        builder.Property(run => run.JobId).HasMaxLength(32);
        builder.Property(run => run.OptionsJson).HasMaxLength(4_000);
        builder.Property(run => run.Status).HasConversion<string>().HasMaxLength(24);
        builder.Property(run => run.Error).HasMaxLength(2_000);
        builder.HasIndex(run => new { run.OwnerKey, run.CreatedAt });
        builder.HasIndex(run => run.ExpiresAt);
        builder.HasIndex(run => run.Status);
        builder.HasMany(run => run.Checks)
            .WithOne(check => check.Run)
            .HasForeignKey(check => check.RunId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class FileHealthRunCheckConfiguration : IEntityTypeConfiguration<FileHealthRunCheck>
{
    public void Configure(EntityTypeBuilder<FileHealthRunCheck> builder)
    {
        builder.ToTable("file_health_run_checks");
        builder.HasKey(check => check.Id);
        builder.Property(check => check.CheckId).HasMaxLength(64);
        builder.Property(check => check.Status).HasConversion<string>().HasMaxLength(24);
        builder.Property(check => check.Error).HasMaxLength(2_000);
        builder.HasIndex(check => new { check.RunId, check.CheckId }).IsUnique();
    }
}

public sealed class FileHealthIssueConfiguration : IEntityTypeConfiguration<FileHealthIssue>
{
    public void Configure(EntityTypeBuilder<FileHealthIssue> builder)
    {
        builder.ToTable("file_health_issues");
        builder.HasKey(issue => issue.Id);
        builder.Property(issue => issue.CheckId).HasMaxLength(64);
        builder.Property(issue => issue.EntityKind).HasMaxLength(16);
        builder.Property(issue => issue.Code).HasMaxLength(64);
        builder.Property(issue => issue.Path).HasMaxLength(4_096);
        builder.Property(issue => issue.Detail).HasMaxLength(2_000);
        builder.Property(issue => issue.DataJson).HasMaxLength(8_000);
        builder.Property(issue => issue.Status).HasConversion<string>().HasMaxLength(24);
        builder.Property(issue => issue.ResolvedReason).HasMaxLength(96);
        builder.Property(issue => issue.LastFixId).HasMaxLength(64);
        builder.Property(issue => issue.LastFixStatus).HasConversion<string>().HasMaxLength(24);
        builder.Property(issue => issue.LastFixError).HasMaxLength(2_000);
        builder.Property(issue => issue.FixJobId).HasMaxLength(32);
        builder.Property(issue => issue.SubjectKey).HasMaxLength(64);
        // Row issues are unique per entity, file and code; an issue about a path that has no row is unique per path.
        builder.HasIndex(issue => new { issue.CheckId, issue.EntityKind, issue.EntityId, issue.FileId, issue.Code }).IsUnique()
            .HasFilter("\"SubjectKey\" IS NULL");
        builder.HasIndex(issue => new { issue.CheckId, issue.EntityKind, issue.SubjectKey }).IsUnique()
            .HasFilter("\"SubjectKey\" IS NOT NULL");
        builder.HasIndex(issue => new { issue.EntityKind, issue.EntityId, issue.Status });
        builder.HasIndex(issue => new { issue.Status, issue.CheckId });
        builder.HasIndex(issue => issue.FileId);
        builder.HasIndex(issue => issue.LastSeenRunId);
    }
}

public sealed class FileHealthProbeConfiguration : IEntityTypeConfiguration<FileHealthProbe>
{
    public void Configure(EntityTypeBuilder<FileHealthProbe> builder)
    {
        builder.ToTable("file_health_probes");
        builder.HasKey(probe => probe.FileId);
        builder.Property(probe => probe.FileId).ValueGeneratedNever();
        builder.HasOne<BaseFileEntity>().WithMany().HasForeignKey(probe => probe.FileId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class FileHealthCheckStateConfiguration : IEntityTypeConfiguration<FileHealthCheckState>
{
    public void Configure(EntityTypeBuilder<FileHealthCheckState> builder)
    {
        builder.ToTable("file_health_check_states");
        builder.HasKey(state => state.CheckId);
        builder.Property(state => state.CheckId).HasMaxLength(64);
        builder.Property(state => state.CoverageJson).HasMaxLength(4_000);
    }
}
