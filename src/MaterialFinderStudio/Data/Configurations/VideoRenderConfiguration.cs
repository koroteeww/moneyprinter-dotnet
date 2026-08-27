using MaterialFinderStudio.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MaterialFinderStudio.Data.Configurations;

public class VideoRenderConfiguration : IEntityTypeConfiguration<VideoRender>
{
    public void Configure(EntityTypeBuilder<VideoRender> builder)
    {
        builder.ToTable("video_renders");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Status).HasMaxLength(50).IsRequired();
        builder.Property(x => x.FfmpegArgumentsJson).IsRequired();
        builder.Property(x => x.OutputFilePath).HasMaxLength(1000);
        builder.Property(x => x.ErrorMessage).HasMaxLength(8000);

        // Render history for a task is always listed newest first.
        builder.HasIndex(x => new { x.TaskItemId, x.CreatedAtUtc });

        builder.HasOne(x => x.TaskItem)
            .WithMany()
            .HasForeignKey(x => x.TaskItemId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Scenario)
            .WithMany()
            .HasForeignKey(x => x.ScenarioId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
