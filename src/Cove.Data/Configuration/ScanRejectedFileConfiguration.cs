using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cove.Data.Configuration;

public sealed class ScanRejectedFileConfiguration : IEntityTypeConfiguration<ScanRejectedFile>
{
    public void Configure(EntityTypeBuilder<ScanRejectedFile> builder)
    {
        builder.ToTable("scan_rejected_files");
        builder.HasKey(file => file.Path);
    }
}
