using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class BankTransactionConfiguration : IEntityTypeConfiguration<BankTransaction>
{
    public void Configure(EntityTypeBuilder<BankTransaction> builder)
    {
        builder.ToTable("BankTransactions", table =>
        {
            table.HasCheckConstraint("CK_BankTransaction_Type", "\"Type\" BETWEEN 0 AND 2");
            table.HasCheckConstraint("CK_BankTransaction_TransferKind",
                "\"Type\" <> 2 OR \"TransferType\" BETWEEN 0 AND 2");
            table.HasCheckConstraint("CK_BankTransaction_Status", "\"Status\" BETWEEN 0 AND 2");
            table.HasCheckConstraint("CK_BankTransaction_Amount", "\"Amount\" > 0");
            // Konsistensi peran: penerimaan/pengeluaran wajib punya akun lawan; transfer wajib
            // punya jenis transfer dan kedua sisi COA — tanpa kolom yang saling bertentangan.
            table.HasCheckConstraint("CK_BankTransaction_Roles",
                "(\"Type\" IN (0, 1) AND \"CounterpartAccountId\" IS NOT NULL AND \"TransferType\" IS NULL " +
                "AND \"TransferSourceAccountId\" IS NULL AND \"TransferDestinationAccountId\" IS NULL) " +
                "OR (\"Type\" = 2 AND \"TransferType\" IS NOT NULL AND \"CounterpartAccountId\" IS NULL " +
                "AND \"TransferSourceAccountId\" IS NOT NULL AND \"TransferDestinationAccountId\" IS NOT NULL)");
            table.HasCheckConstraint("CK_BankTransaction_Posted",
                "\"Status\" <> 1 OR (\"JournalEntryId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL)");
            table.HasCheckConstraint("CK_BankTransaction_Reversed",
                "\"Status\" <> 2 OR \"ReversedAt\" IS NOT NULL");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TransactionNumber).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.TransactionNumber).IsUnique();
        builder.Property(x => x.Description).HasMaxLength(500).IsRequired();
        builder.Property(x => x.ReferenceNumber).HasMaxLength(100);
        builder.Property(x => x.Amount).HasPrecision(20, 2);
        builder.HasIndex(x => new { x.BankAccountId, x.TransactionDate });
        builder.HasIndex(x => x.CounterpartAccountId);
        builder.HasIndex(x => x.TransferSourceAccountId);
        builder.HasIndex(x => x.TransferDestinationAccountId);
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.CreatedBy);
        // Satu jurnal hanya boleh menaungi satu transaksi (anti duplicate journal generation).
        builder.HasIndex(x => x.JournalEntryId).IsUnique().HasFilter("\"JournalEntryId\" IS NOT NULL");
        builder.HasOne(x => x.BankAccount).WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.CounterpartAccount).WithMany().HasForeignKey(x => x.CounterpartAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.TransferSourceAccount).WithMany().HasForeignKey(x => x.TransferSourceAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.TransferDestinationAccount).WithMany().HasForeignKey(x => x.TransferDestinationAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.JournalEntry).WithMany().HasForeignKey(x => x.JournalEntryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.PostedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ReversedBy).OnDelete(DeleteBehavior.SetNull);
    }
}
