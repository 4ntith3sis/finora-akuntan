using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class ReceivableConfiguration : IEntityTypeConfiguration<Receivable>
{
    public void Configure(EntityTypeBuilder<Receivable> builder)
    {
        builder.ToTable("Receivables", table =>
        {
            table.HasCheckConstraint("CK_Receivable_Status", "\"Status\" BETWEEN 0 AND 4");
            table.HasCheckConstraint("CK_Receivable_OriginalAmount", "\"OriginalAmount\" > 0");
            table.HasCheckConstraint("CK_Receivable_Outstanding", "\"OutstandingAmount\" >= 0");
            // Lifecycle ketat: Draft tanpa jurnal; Posted/PartiallyPaid/Paid wajib punya
            // jurnal + PostedAt; Reversed wajib ReversedAt; Paid & Reversed outstanding 0.
            table.HasCheckConstraint("CK_Receivable_Draft",
                "\"Status\" <> 0 OR (\"JournalEntryId\" IS NULL AND \"OutstandingAmount\" = \"OriginalAmount\")");
            table.HasCheckConstraint("CK_Receivable_Posted",
                "\"Status\" NOT IN (1,2,3) OR (\"JournalEntryId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL)");
            table.HasCheckConstraint("CK_Receivable_Reversed",
                "\"Status\" <> 4 OR (\"JournalEntryId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL AND \"ReversedAt\" IS NOT NULL AND \"OutstandingAmount\" = 0)");
            table.HasCheckConstraint("CK_Receivable_Paid",
                "\"Status\" <> 3 OR \"OutstandingAmount\" = 0");
            table.HasCheckConstraint("CK_Receivable_Open",
                "\"Status\" <> 1 OR \"OutstandingAmount\" = \"OriginalAmount\"");
            table.HasCheckConstraint("CK_Receivable_Partial",
                "\"Status\" <> 2 OR (\"OutstandingAmount\" > 0 AND \"OutstandingAmount\" < \"OriginalAmount\")");
            table.HasCheckConstraint("CK_Receivable_DueDate", "\"DueDate\" >= \"TransactionDate\"");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ReceivableNumber).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.ReceivableNumber).IsUnique();
        builder.Property(x => x.Description).HasMaxLength(500).IsRequired();
        builder.Property(x => x.ReferenceNumber).HasMaxLength(100);
        builder.Property(x => x.OriginalAmount).HasPrecision(20, 2);
        builder.Property(x => x.OutstandingAmount).HasPrecision(20, 2);
        builder.HasIndex(x => new { x.CustomerId, x.TransactionDate });
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.DueDate);
        builder.HasIndex(x => x.ReceivableAccountId);
        // Satu jurnal hanya boleh menaungi satu receivable (anti duplicate journal generation).
        builder.HasIndex(x => x.JournalEntryId).IsUnique().HasFilter("\"JournalEntryId\" IS NOT NULL");
        builder.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.ReceivableAccount).WithMany().HasForeignKey(x => x.ReceivableAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.CounterpartAccount).WithMany().HasForeignKey(x => x.CounterpartAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.JournalEntry).WithMany().HasForeignKey(x => x.JournalEntryId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.PostedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ReversedBy).OnDelete(DeleteBehavior.SetNull);
    }
}
