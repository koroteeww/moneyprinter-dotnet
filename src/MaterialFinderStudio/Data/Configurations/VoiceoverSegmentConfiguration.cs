using MaterialFinderStudio.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MaterialFinderStudio.Data.Configurations;

public class VoiceoverSegmentConfiguration : IEntityTypeConfiguration<VoiceoverSegment>
{
    public void Configure(EntityTypeBuilder<VoiceoverSegment> builder)
    {
        builder.ToTable("voiceover_segments");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Text).HasMaxLength(8000).IsRequired();
        builder.Property(x => x.AudioFilePath).HasMaxLength(1000);
        builder.Property(x => x.TtsProviderName).HasMaxLength(100);
        builder.Property(x => x.ModelName).HasMaxLength(100);
        builder.Property(x => x.VoiceName).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(50).IsRequired();
        builder.Property(x => x.ErrorMessage).HasMaxLength(4000);

        // Ordered playback within a task is always by (TaskItemId, OrderIndex).
        builder.HasIndex(x => new { x.TaskItemId, x.OrderIndex });

        builder.HasOne(x => x.TaskItem)
            .WithMany()
            .HasForeignKey(x => x.TaskItemId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.ScriptDraft)
            .WithMany()
            .HasForeignKey(x => x.ScriptDraftId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
