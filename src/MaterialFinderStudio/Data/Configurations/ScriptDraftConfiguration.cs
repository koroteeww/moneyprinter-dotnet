using MaterialFinderStudio.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MaterialFinderStudio.Data.Configurations;

public class ScriptDraftConfiguration : IEntityTypeConfiguration<ScriptDraft>
{
    public void Configure(EntityTypeBuilder<ScriptDraft> builder)
    {
        builder.ToTable("script_drafts");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Title).HasMaxLength(300).IsRequired();
        builder.Property(x => x.Content).HasColumnType("text");
        builder.Property(x => x.SourceSummary).HasColumnType("text");
    }
}
