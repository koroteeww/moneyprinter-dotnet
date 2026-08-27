using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Models.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MaterialFinderStudio.Data.Configurations;

public class MaterialAssetConfiguration : IEntityTypeConfiguration<MaterialAsset>
{
    public void Configure(EntityTypeBuilder<MaterialAsset> builder)
    {
        builder.ToTable("material_assets");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ProviderName).HasMaxLength(100).IsRequired();
        builder.Property(x => x.AssetId).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Title).HasMaxLength(300).IsRequired();
        builder.Property(x => x.Description).HasColumnType("text");
        builder.Property(x => x.SourceUrl).HasMaxLength(2000);
        builder.Property(x => x.LocalPath).HasMaxLength(2000);
        builder.Property(x => x.SourceName).HasMaxLength(200);
        builder.Property(x => x.AuthorName).HasMaxLength(200);
        builder.Property(x => x.LicenseType).HasMaxLength(200);
        builder.Property(x => x.AttributionText).HasColumnType("text");
        builder.Property(x => x.RawJson).HasColumnType("text");
        builder.Property(x => x.ContentHashSha256).HasMaxLength(64);
        builder.Property(x => x.ReviewStatus).HasConversion<string>().HasMaxLength(50);

        builder.HasIndex(x => x.SourceUrl);
        builder.HasIndex(x => new { x.TaskItemId, x.ContentHashSha256 });
    }
}
