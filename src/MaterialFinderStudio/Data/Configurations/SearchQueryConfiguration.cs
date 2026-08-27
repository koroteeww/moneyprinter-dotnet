using MaterialFinderStudio.Models.Entities;
using MaterialFinderStudio.Models.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MaterialFinderStudio.Data.Configurations;

public class SearchQueryConfiguration : IEntityTypeConfiguration<SearchQuery>
{
    public void Configure(EntityTypeBuilder<SearchQuery> builder)
    {
        builder.ToTable("search_queries");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.QueryType).HasConversion<string>().HasMaxLength(50);
        builder.Property(x => x.Text).HasMaxLength(500).IsRequired();
    }
}
