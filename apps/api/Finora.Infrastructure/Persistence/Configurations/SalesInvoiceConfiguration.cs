using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class SalesInvoiceConfiguration : IEntityTypeConfiguration<SalesInvoice>
{
    public void Configure(EntityTypeBuilder<SalesInvoice> builder)
    {
        builder.ToTable("SalesInvoices", table =>
        {
            table.HasCheckConstraint("CK_SalesInvoices_Status", "\"Status\" BETWEEN 0 AND 2");
            table.HasCheckConstraint("CK_SalesInvoices_Money",
                "\"Subtotal\" > 0 AND \"DiscountAmount\" >= 0 AND \"DiscountAmount\" <= \"Subtotal\" " +
                "AND \"TotalAmount\" = \"Subtotal\" - \"DiscountAmount\" AND \"TotalAmount\" > 0");
            table.HasCheckConstraint("CK_SalesInvoices_DueDate", "\"DueDate\" >= \"InvoiceDate\"");
            table.HasCheckConstraint("CK_SalesInvoices_Draft",
                "\"Status\" <> 0 OR (\"ReceivableId\" IS NULL AND \"JournalEntryId\" IS NULL " +
                "AND \"ReversalJournalId\" IS NULL AND \"PostedAt\" IS NULL AND \"ReversedAt\" IS NULL)");
            table.HasCheckConstraint("CK_SalesInvoices_Posted",
                "\"Status\" <> 1 OR (\"ReceivableId\" IS NOT NULL AND \"JournalEntryId\" IS NOT NULL " +
                "AND \"ReversalJournalId\" IS NULL AND \"PostedAt\" IS NOT NULL AND \"ReversedAt\" IS NULL)");
            table.HasCheckConstraint("CK_SalesInvoices_Reversed",
                "\"Status\" <> 2 OR (\"ReceivableId\" IS NOT NULL AND \"JournalEntryId\" IS NOT NULL " +
                "AND \"ReversalJournalId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL AND \"ReversedAt\" IS NOT NULL)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.InvoiceNumber).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.InvoiceNumber).IsUnique();
        builder.Property(x => x.Description).HasMaxLength(500).IsRequired();
        builder.Property(x => x.ReferenceNumber).HasMaxLength(100);
        builder.Property(x => x.Subtotal).HasPrecision(20, 2);
        builder.Property(x => x.DiscountAmount).HasPrecision(20, 2);
        builder.Property(x => x.TotalAmount).HasPrecision(20, 2);
        builder.HasIndex(x => new { x.CustomerId, x.InvoiceDate });
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.InvoiceDate);
        builder.HasIndex(x => x.ReceivableAccountId);
        builder.HasIndex(x => x.ReceivableId).IsUnique().HasFilter("\"ReceivableId\" IS NOT NULL");
        builder.HasIndex(x => x.JournalEntryId).IsUnique().HasFilter("\"JournalEntryId\" IS NOT NULL");
        builder.HasIndex(x => x.ReversalJournalId).IsUnique().HasFilter("\"ReversalJournalId\" IS NOT NULL");

        builder.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.ReceivableAccount).WithMany().HasForeignKey(x => x.ReceivableAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Receivable).WithMany().HasForeignKey(x => x.ReceivableId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.JournalEntry).WithMany().HasForeignKey(x => x.JournalEntryId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.ReversalJournal).WithMany().HasForeignKey(x => x.ReversalJournalId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.Lines).WithOne(x => x.SalesInvoice).HasForeignKey(x => x.SalesInvoiceId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.PostedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ReversedBy).OnDelete(DeleteBehavior.SetNull);
    }
}
