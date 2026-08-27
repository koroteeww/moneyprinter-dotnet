using MaterialFinderStudio.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MaterialFinderStudio.Data.Configurations;

public class FetchJobConfiguration : IEntityTypeConfiguration<FetchJob>
{
    public void Configure(EntityTypeBuilder<FetchJob> builder)
    {
        builder.ToTable("fetch_jobs");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Kind).HasMaxLength(100).IsRequired();
        builder.Property(x => x.PayloadJson).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(50).IsRequired();
        builder.Property(x => x.LastError).HasMaxLength(4000);

        // Worker pickup query filters on (Status, RunAfterUtc).
        builder.HasIndex(x => new { x.Status, x.RunAfterUtc });
        builder.HasIndex(x => x.TaskItemId);

        builder.HasOne(x => x.TaskItem)
            .WithMany()
            .HasForeignKey(x => x.TaskItemId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
