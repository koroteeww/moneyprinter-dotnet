using MaterialFinderStudio.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MaterialFinderStudio.Data.Configurations;

public class VideoScenarioConfiguration : IEntityTypeConfiguration<VideoScenario>
{
    public void Configure(EntityTypeBuilder<VideoScenario> builder)
    {
        builder.ToTable("video_scenarios");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Status).HasMaxLength(50).IsRequired();
        builder.Property(x => x.JsonPayload).IsRequired();
        builder.Property(x => x.ValidationErrors).HasMaxLength(4000);
        builder.Property(x => x.ModelName).HasMaxLength(100).IsRequired();

        // "Latest scenario for a task" is always by (TaskItemId, CreatedAtUtc).
        builder.HasIndex(x => new { x.TaskItemId, x.CreatedAtUtc });

        builder.HasOne(x => x.TaskItem)
            .WithMany()
            .HasForeignKey(x => x.TaskItemId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
