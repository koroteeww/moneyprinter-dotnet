using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Models.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MaterialFinderStudio.Data.Configurations;

public class ProviderSearchRunConfiguration : IEntityTypeConfiguration<ProviderSearchRun>
{
    public void Configure(EntityTypeBuilder<ProviderSearchRun> builder)
    {
        builder.ToTable("provider_search_runs");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ProviderName).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(50);
        builder.Property(x => x.AssetId).HasMaxLength(200);
        builder.Property(x => x.QueryText).HasMaxLength(500);
        builder.Property(x => x.SourceUrl).HasMaxLength(2000);
        builder.Property(x => x.ErrorMessage).HasColumnType("text");
    }
}
