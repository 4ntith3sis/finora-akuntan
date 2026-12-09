using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class StatementLineConfiguration : IEntityTypeConfiguration<StatementLine>
{
    public void Configure(EntityTypeBuilder<StatementLine> builder)
    {
        builder.ToTable("StatementLines", table =>
        {
            // Tepat satu sisi nominal yang positif: penarikan (Debit) ATAU setoran (Credit).
            table.HasCheckConstraint("CK_StatementLine_Amounts",
                "\"Debit\" >= 0 AND \"Credit\" >= 0 AND (\"Debit\" > 0 OR \"Credit\" > 0) " +
                "AND NOT (\"Debit\" > 0 AND \"Credit\" > 0)");
            table.HasCheckConstraint("CK_StatementLine_MatchStatus", "\"MatchStatus\" BETWEEN 0 AND 1");
            // MatchStatus dan MatchedTransactionId selalu konsisten (satu sumber kebenaran match).
            table.HasCheckConstraint("CK_StatementLine_MatchConsistency",
                "(\"MatchStatus\" = 0 AND \"MatchedTransactionId\" IS NULL) " +
                "OR (\"MatchStatus\" = 1 AND \"MatchedTransactionId\" IS NOT NULL)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Description).HasMaxLength(500).IsRequired();
        builder.Property(x => x.ReferenceNumber).HasMaxLength(100);
        builder.Property(x => x.ExternalReference).HasMaxLength(100);
        builder.Property(x => x.Debit).HasPrecision(20, 2);
        builder.Property(x => x.Credit).HasPrecision(20, 2);
        builder.HasIndex(x => x.ReconciliationId);
        builder.HasIndex(x => x.MatchStatus);
        // Satu transaksi internal maksimal di-match pada satu baris di seluruh sistem (§9.5).
        builder.HasIndex(x => x.MatchedTransactionId).IsUnique().HasFilter("\"MatchedTransactionId\" IS NOT NULL");
        builder.HasOne(x => x.Reconciliation).WithMany(x => x.Lines).HasForeignKey(x => x.ReconciliationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.MatchedTransaction).WithMany().HasForeignKey(x => x.MatchedTransactionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.MatchedBy).OnDelete(DeleteBehavior.SetNull);
    }
}
