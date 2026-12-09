using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class PurchaseInvoiceConfiguration : IEntityTypeConfiguration<PurchaseInvoice>
{
    public void Configure(EntityTypeBuilder<PurchaseInvoice> builder)
    {
        builder.ToTable("PurchaseInvoices", table =>
        {
            table.HasCheckConstraint("CK_PurchaseInvoices_Status", "\"Status\" BETWEEN 0 AND 2");
            table.HasCheckConstraint("CK_PurchaseInvoices_Money",
                "\"Subtotal\" > 0 AND \"DiscountAmount\" >= 0 AND \"DiscountAmount\" <= \"Subtotal\" " +
                "AND \"TotalAmount\" = \"Subtotal\" - \"DiscountAmount\" AND \"TotalAmount\" > 0");
            table.HasCheckConstraint("CK_PurchaseInvoices_DueDate", "\"DueDate\" >= \"InvoiceDate\"");
            table.HasCheckConstraint("CK_PurchaseInvoices_Draft",
                "\"Status\" <> 0 OR (\"PayableId\" IS NULL AND \"JournalEntryId\" IS NULL " +
                "AND \"ReversalJournalId\" IS NULL AND \"PostedAt\" IS NULL AND \"ReversedAt\" IS NULL)");
            table.HasCheckConstraint("CK_PurchaseInvoices_Posted",
                "\"Status\" <> 1 OR (\"PayableId\" IS NOT NULL AND \"JournalEntryId\" IS NOT NULL " +
                "AND \"ReversalJournalId\" IS NULL AND \"PostedAt\" IS NOT NULL AND \"ReversedAt\" IS NULL)");
            table.HasCheckConstraint("CK_PurchaseInvoices_Reversed",
                "\"Status\" <> 2 OR (\"PayableId\" IS NOT NULL AND \"JournalEntryId\" IS NOT NULL " +
                "AND \"ReversalJournalId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL AND \"ReversedAt\" IS NOT NULL)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.InvoiceNumber).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.InvoiceNumber).IsUnique();
        builder.Property(x => x.SupplierInvoiceReference).HasMaxLength(100);
        builder.Property(x => x.Description).HasMaxLength(500).IsRequired();
        builder.Property(x => x.ReferenceNumber).HasMaxLength(100);
        builder.Property(x => x.Subtotal).HasPrecision(20, 2);
        builder.Property(x => x.DiscountAmount).HasPrecision(20, 2);
        builder.Property(x => x.TotalAmount).HasPrecision(20, 2);
        builder.HasIndex(x => new { x.SupplierId, x.InvoiceDate });
        builder.HasIndex(x => x.SupplierInvoiceReference);
        builder.HasIndex(x => new { x.SupplierId, x.SupplierInvoiceReference })
            .IsUnique().HasFilter("\"SupplierInvoiceReference\" IS NOT NULL");
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.InvoiceDate);
        builder.HasIndex(x => x.PayableAccountId);
        builder.HasIndex(x => x.PayableId).IsUnique().HasFilter("\"PayableId\" IS NOT NULL");
        builder.HasIndex(x => x.JournalEntryId).IsUnique().HasFilter("\"JournalEntryId\" IS NOT NULL");
        builder.HasIndex(x => x.ReversalJournalId).IsUnique().HasFilter("\"ReversalJournalId\" IS NOT NULL");

        builder.HasOne(x => x.Supplier).WithMany().HasForeignKey(x => x.SupplierId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.PayableAccount).WithMany().HasForeignKey(x => x.PayableAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Payable).WithMany().HasForeignKey(x => x.PayableId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.JournalEntry).WithMany().HasForeignKey(x => x.JournalEntryId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.ReversalJournal).WithMany().HasForeignKey(x => x.ReversalJournalId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.Lines).WithOne(x => x.PurchaseInvoice).HasForeignKey(x => x.PurchaseInvoiceId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.PostedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ReversedBy).OnDelete(DeleteBehavior.SetNull);
    }
}
