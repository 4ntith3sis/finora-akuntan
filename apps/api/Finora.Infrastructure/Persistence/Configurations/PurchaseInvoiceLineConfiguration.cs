using Finora.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class PurchaseInvoiceLineConfiguration : IEntityTypeConfiguration<PurchaseInvoiceLine>
{
    public void Configure(EntityTypeBuilder<PurchaseInvoiceLine> builder)
    {
        builder.ToTable("PurchaseInvoiceLines", table =>
        {
            table.HasCheckConstraint("CK_PurchaseInvoiceLines_LineNumber", "\"LineNumber\" >= 1");
            table.HasCheckConstraint("CK_PurchaseInvoiceLines_Quantity", "\"Quantity\" > 0");
            table.HasCheckConstraint("CK_PurchaseInvoiceLines_UnitPrice", "\"UnitPrice\" >= 0");
            table.HasCheckConstraint("CK_PurchaseInvoiceLines_Discount", "\"DiscountAmount\" >= 0 AND \"DiscountAmount\" <= \"Quantity\" * \"UnitPrice\"");
            table.HasCheckConstraint("CK_PurchaseInvoiceLines_LineTotal", "\"LineTotal\" > 0");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Description).HasMaxLength(300).IsRequired();
        builder.Property(x => x.Unit).HasMaxLength(20);
        builder.Property(x => x.Quantity).HasPrecision(18, 4);
        builder.Property(x => x.UnitPrice).HasPrecision(20, 2);
        builder.Property(x => x.DiscountAmount).HasPrecision(20, 2);
        builder.Property(x => x.LineTotal).HasPrecision(20, 2);
        builder.HasIndex(x => new { x.PurchaseInvoiceId, x.LineNumber }).IsUnique();
        builder.HasIndex(x => x.AccountId);
        builder.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
