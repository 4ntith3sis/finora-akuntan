using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class PayableConfiguration : IEntityTypeConfiguration<Payable>
{
    public void Configure(EntityTypeBuilder<Payable> builder)
    {
        builder.ToTable("Payables", table =>
        {
            table.HasCheckConstraint("CK_Payable_Status", "\"Status\" BETWEEN 0 AND 4");
            table.HasCheckConstraint("CK_Payable_OriginalAmount", "\"OriginalAmount\" > 0");
            table.HasCheckConstraint("CK_Payable_Outstanding", "\"OutstandingAmount\" >= 0");
            table.HasCheckConstraint("CK_Payable_Draft",
                "\"Status\" <> 0 OR (\"JournalEntryId\" IS NULL AND \"OutstandingAmount\" = \"OriginalAmount\")");
            table.HasCheckConstraint("CK_Payable_Posted",
                "\"Status\" NOT IN (1,2,3) OR (\"JournalEntryId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL)");
            table.HasCheckConstraint("CK_Payable_Reversed",
                "\"Status\" <> 4 OR (\"JournalEntryId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL AND \"ReversedAt\" IS NOT NULL AND \"OutstandingAmount\" = 0)");
            table.HasCheckConstraint("CK_Payable_Paid",
                "\"Status\" <> 3 OR \"OutstandingAmount\" = 0");
            table.HasCheckConstraint("CK_Payable_Open",
                "\"Status\" <> 1 OR \"OutstandingAmount\" = \"OriginalAmount\"");
            table.HasCheckConstraint("CK_Payable_Partial",
                "\"Status\" <> 2 OR (\"OutstandingAmount\" > 0 AND \"OutstandingAmount\" < \"OriginalAmount\")");
            table.HasCheckConstraint("CK_Payable_DueDate", "\"DueDate\" >= \"TransactionDate\"");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.PayableNumber).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.PayableNumber).IsUnique();
        builder.Property(x => x.Description).HasMaxLength(500).IsRequired();
        builder.Property(x => x.ReferenceNumber).HasMaxLength(100);
        builder.Property(x => x.OriginalAmount).HasPrecision(20, 2);
        builder.Property(x => x.OutstandingAmount).HasPrecision(20, 2);
        builder.HasIndex(x => new { x.SupplierId, x.TransactionDate });
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.DueDate);
        builder.HasIndex(x => x.PayableAccountId);
        builder.HasIndex(x => x.JournalEntryId).IsUnique().HasFilter("\"JournalEntryId\" IS NOT NULL");
        builder.HasOne(x => x.Supplier).WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.PayableAccount).WithMany().HasForeignKey(x => x.PayableAccountId)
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
