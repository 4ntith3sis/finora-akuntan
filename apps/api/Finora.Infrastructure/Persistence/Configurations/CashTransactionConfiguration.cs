using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class CashTransactionConfiguration : IEntityTypeConfiguration<CashTransaction>
{
    public void Configure(EntityTypeBuilder<CashTransaction> builder)
    {
        builder.ToTable("CashTransactions", table =>
        {
            table.HasCheckConstraint("CK_CashTransaction_Type", "\"Type\" BETWEEN 0 AND 1");
            table.HasCheckConstraint("CK_CashTransaction_Status", "\"Status\" BETWEEN 0 AND 2");
            table.HasCheckConstraint("CK_CashTransaction_Amount", "\"Amount\" > 0");
            table.HasCheckConstraint("CK_CashTransaction_Posted",
                "\"Status\" <> 1 OR (\"JournalEntryId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL)");
            table.HasCheckConstraint("CK_CashTransaction_Reversed",
                "\"Status\" <> 2 OR \"ReversedAt\" IS NOT NULL");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TransactionNumber).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.TransactionNumber).IsUnique();
        builder.Property(x => x.Description).HasMaxLength(500).IsRequired();
        builder.Property(x => x.ReferenceNumber).HasMaxLength(100);
        builder.Property(x => x.Amount).HasPrecision(20, 2);
        builder.HasIndex(x => new { x.CashAccountId, x.TransactionDate });
        builder.HasIndex(x => x.CounterpartAccountId);
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.CreatedBy);
        // Satu jurnal hanya boleh menaungi satu transaksi (anti duplicate journal generation).
        builder.HasIndex(x => x.JournalEntryId).IsUnique().HasFilter("\"JournalEntryId\" IS NOT NULL");
        builder.HasOne(x => x.CashAccount).WithMany().HasForeignKey(x => x.CashAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.CounterpartAccount).WithMany().HasForeignKey(x => x.CounterpartAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.JournalEntry).WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.PostedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ReversedBy).OnDelete(DeleteBehavior.SetNull);
    }
}
