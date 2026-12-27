using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cove.Data.Services;

/// <summary>The limits of the suspicious-assignment review, on cosine similarity to the assigned performer.</summary>
internal static class FaceAssignmentLimits
{
    /// <summary>An appearance of a mixed face is suspicious up to this similarity, and a face needs one to be in doubt.</summary>
    public const float Suspicious = .10f;
    /// <summary>Weak appearances of a face in doubt are stored up to this similarity, for reviewers who ask for more.</summary>
    public const float Stored = .25f;
    /// <summary>A mixed face also has an appearance that matches the performer at least this well.</summary>
    public const float StrongMatch = .55f;
    /// <summary>Two appearances on different files that show the same unknown person.</summary>
    public const float SamePerson = .4f;
    /// <summary>A match this close with a trusted sample of the performer explains a weak appearance.</summary>
    public const float Corroborated = .65f;
    /// <summary>An appearance is similar to a selected one from this similarity.</summary>
    public const float Similar = .50f;
    /// <summary>And it must be this much closer to the selected one than to the performer.</summary>
    public const float SimilarMargin = .05f;
}

internal static class FaceAssignmentConcerns
{
    /// <summary>Some appearances match the performer and others clearly do not.</summary>
    public const string Mixed = "mixed";
    /// <summary>No appearance matches the performer, so the whole face may be linked to the wrong one.</summary>
    public const string WeakLink = "weakLink";
}

/// <summary>
/// One appearance that may not show the performer its face is linked to. Holds only references to the original
/// evidence. No copies of vectors, media paths or images.
/// </summary>
internal sealed class FaceAssignmentFinding
{
    public int Id { get; set; }
    public int PerformerId { get; set; }
    public int FaceId { get; set; }
    public int AppearanceId { get; set; }
    public int EmbeddingId { get; set; }
    public DateTime EmbeddingUpdatedAt { get; set; }
    public FaceAppearanceHostType HostType { get; set; }
    public int HostId { get; set; }
    public float Similarity { get; set; }
    /// <summary>
    /// False when the latest review no longer doubts the appearance. Such a row is kept only for the decisions on it,
    /// so that an appearance someone marked correct does not come back when the face is in doubt again.
    /// </summary>
    public bool Active { get; set; } = true;
    public int? OtherPerformerId { get; set; }
    public int? OtherAppearanceId { get; set; }
    public int SupportingFiles { get; set; }
    public float Margin { get; set; }
    public List<User> KeptBy { get; private set; } = [];

    public FaceAssignmentFinding Copy()
    {
        var copy = (FaceAssignmentFinding)MemberwiseClone();
        copy.KeptBy = [];
        return copy;
    }
}

/// <summary>What the latest review found about a linked face as a whole, also when no appearance is in doubt.</summary>
internal sealed class FaceAssignmentSummary
{
    public int FaceId { get; set; }
    public int PerformerId { get; set; }
    /// <summary>One of <see cref="FaceAssignmentConcerns"/>, or null when at most single appearances are in doubt.</summary>
    public string? Concern { get; set; }
    public int ComparedCount { get; set; }
    /// <summary>Whether enough consistent samples of the performer exist to judge the face as a whole.</summary>
    public bool HasReference { get; set; }
    /// <summary>A typical appearance of the performer, to compare the doubtful ones with.</summary>
    public int? ReferenceAppearanceId { get; set; }

    public FaceAssignmentSummary Copy() => (FaceAssignmentSummary)MemberwiseClone();
}

internal sealed class FaceAssignmentSummaryConfiguration : IEntityTypeConfiguration<FaceAssignmentSummary>
{
    public void Configure(EntityTypeBuilder<FaceAssignmentSummary> builder)
    {
        builder.ToTable("face_assignment_summaries");
        builder.HasKey(x => x.FaceId);
        builder.Property(x => x.FaceId).ValueGeneratedNever();
        builder.HasOne<Face>().WithMany().HasForeignKey(x => x.FaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Performer>().WithMany().HasForeignKey(x => x.PerformerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FaceAppearance>().WithMany().HasForeignKey(x => x.ReferenceAppearanceId).OnDelete(DeleteBehavior.SetNull);
    }
}

internal sealed class FaceAssignmentFindingConfiguration : IEntityTypeConfiguration<FaceAssignmentFinding>
{
    public void Configure(EntityTypeBuilder<FaceAssignmentFinding> builder)
    {
        builder.ToTable("face_assignment_findings");
        builder.HasIndex(x => new { x.PerformerId, x.AppearanceId }).IsUnique();
        builder.HasIndex(x => new { x.FaceId, x.Similarity });
        builder.HasOne<Embedding>().WithMany().HasForeignKey(x => x.EmbeddingId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FaceAppearance>().WithMany().HasForeignKey(x => x.AppearanceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Performer>().WithMany().HasForeignKey(x => x.PerformerId).OnDelete(DeleteBehavior.Cascade);
        // Losing the alternative does not make the appearance itself less doubtful.
        builder.HasOne<FaceAppearance>().WithMany().HasForeignKey(x => x.OtherAppearanceId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Performer>().WithMany().HasForeignKey(x => x.OtherPerformerId).OnDelete(DeleteBehavior.SetNull);
        builder.HasMany(x => x.KeptBy).WithMany().UsingEntity("face_assignment_confirmations");
    }
}
