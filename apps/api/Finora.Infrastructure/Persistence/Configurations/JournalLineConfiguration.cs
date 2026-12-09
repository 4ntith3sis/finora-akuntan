using Finora.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class JournalLineConfiguration : IEntityTypeConfiguration<JournalLine>
{
    public void Configure(EntityTypeBuilder<JournalLine> builder)
    {
        builder.ToTable("JournalLines", table =>
        {
            table.HasCheckConstraint("CK_JournalLines_NonNegative", "\"Debit\" >= 0 AND \"Credit\" >= 0");
            table.HasCheckConstraint("CK_JournalLines_OneSide",
                "(\"Debit\" > 0 AND \"Credit\" = 0) OR (\"Credit\" > 0 AND \"Debit\" = 0)");
            table.HasCheckConstraint("CK_JournalLines_LineNumberPositive", "\"LineNumber\" >= 1");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Description).HasMaxLength(500);
        builder.Property(x => x.Debit).HasPrecision(20, 2);
        builder.Property(x => x.Credit).HasPrecision(20, 2);
        builder.HasIndex(x => x.JournalEntryId);
        builder.HasIndex(x => new { x.JournalEntryId, x.LineNumber }).IsUnique();
        builder.HasIndex(x => x.AccountId);
        builder.HasOne(x => x.JournalEntry).WithMany(x => x.Lines).HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
