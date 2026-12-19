using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cove.Data.Services;

// Only references to the original evidence. No copies of vectors, media paths or images.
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
    public int ComparisonId { get; set; }
    public int? OtherPerformerId { get; set; }
    public int? OtherAppearanceId { get; set; }
    // Null for a single appearance with a corroborated alternative performer.
    public string? Concern { get; set; }
    public int SampleCount { get; set; }
    public int FileCount { get; set; }
    public List<AssignmentSample> Samples { get; set; } = [];
    public int SupportingFiles { get; set; }
    public float Margin { get; set; }
    public List<User> KeptBy { get; private set; } = [];

    public FaceAssignmentFinding Copy()
    {
        var copy = (FaceAssignmentFinding)MemberwiseClone();
        copy.KeptBy = [];
        copy.Samples = Samples.Select(s => s.Copy()).ToList();
        return copy;
    }
}

internal sealed class AssignmentSample
{
    public int FindingId { get; set; }
    public int AppearanceId { get; set; }
    public int EmbeddingId { get; set; }
    public DateTime EmbeddingUpdatedAt { get; set; }
    public float Similarity { get; set; }
    public AssignmentSample Copy() => (AssignmentSample)MemberwiseClone();
}

internal sealed class AssignmentSampleConfiguration : IEntityTypeConfiguration<AssignmentSample>
{
    public void Configure(EntityTypeBuilder<AssignmentSample> builder)
    {
        builder.ToTable("face_assignment_samples");
        builder.HasKey(s => new { s.FindingId, s.AppearanceId });
        builder.HasOne<FaceAssignmentFinding>().WithMany(x => x.Samples).HasForeignKey(s => s.FindingId);
    }
}

internal sealed class FaceAssignmentFindingConfiguration : IEntityTypeConfiguration<FaceAssignmentFinding>
{
    public void Configure(EntityTypeBuilder<FaceAssignmentFinding> builder)
    {
        builder.ToTable("face_assignment_findings");
        builder.HasIndex(x => new { x.PerformerId, x.AppearanceId }).IsUnique();
        builder.HasOne<Embedding>().WithMany().HasForeignKey(x => x.EmbeddingId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FaceAppearance>().WithMany().HasForeignKey(x => x.AppearanceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FaceAppearance>().WithMany().HasForeignKey(x => x.ComparisonId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<FaceAppearance>().WithMany().HasForeignKey(x => x.OtherAppearanceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Performer>().WithMany().HasForeignKey(x => x.PerformerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Performer>().WithMany().HasForeignKey(x => x.OtherPerformerId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.KeptBy).WithMany().UsingEntity("face_assignment_confirmations");
    }
}
