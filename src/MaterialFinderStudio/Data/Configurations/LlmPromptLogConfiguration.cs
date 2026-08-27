using MaterialFinderStudio.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MaterialFinderStudio.Data.Configurations;

public class LlmPromptLogConfiguration : IEntityTypeConfiguration<LlmPromptLog>
{
    public void Configure(EntityTypeBuilder<LlmPromptLog> builder)
    {
        builder.ToTable("llm_prompt_logs");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ProviderName).HasMaxLength(100).IsRequired();
        builder.Property(x => x.OperationName).HasMaxLength(100);
        builder.Property(x => x.ModelName).HasMaxLength(100);
        builder.Property(x => x.PromptText).HasColumnType("text").IsRequired();
        builder.Property(x => x.ResponseText).HasColumnType("text");
        builder.Property(x => x.ErrorMessage).HasColumnType("text");
    }
}
