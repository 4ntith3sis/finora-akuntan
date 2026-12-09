using Finora.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class FinancialNoteConfiguration : IEntityTypeConfiguration<FinancialNote>
{
    public void Configure(EntityTypeBuilder<FinancialNote> builder)
    {
        builder.ToTable("FinancialNotes", table =>
        {
            table.HasCheckConstraint("CK_FinancialNotes_Title", "length(\"Title\") BETWEEN 1 AND 200");
            table.HasCheckConstraint("CK_FinancialNotes_Content", "length(\"Content\") BETWEEN 1 AND 4000");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Title).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Content).HasMaxLength(4000).IsRequired();
        builder.HasIndex(x => x.CreatedAt);
    }
}
