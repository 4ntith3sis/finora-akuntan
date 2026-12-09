using Finora.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class SalesInvoiceLineConfiguration : IEntityTypeConfiguration<SalesInvoiceLine>
{
    public void Configure(EntityTypeBuilder<SalesInvoiceLine> builder)
    {
        builder.ToTable("SalesInvoiceLines", table =>
        {
            table.HasCheckConstraint("CK_SalesInvoiceLines_LineNumber", "\"LineNumber\" >= 1");
            table.HasCheckConstraint("CK_SalesInvoiceLines_Quantity", "\"Quantity\" > 0");
            table.HasCheckConstraint("CK_SalesInvoiceLines_UnitPrice", "\"UnitPrice\" >= 0");
            table.HasCheckConstraint("CK_SalesInvoiceLines_Discount", "\"DiscountAmount\" >= 0 AND \"DiscountAmount\" <= \"Quantity\" * \"UnitPrice\"");
            table.HasCheckConstraint("CK_SalesInvoiceLines_LineTotal", "\"LineTotal\" > 0");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Description).HasMaxLength(300).IsRequired();
        builder.Property(x => x.Unit).HasMaxLength(20);
        builder.Property(x => x.Quantity).HasPrecision(18, 4);
        builder.Property(x => x.UnitPrice).HasPrecision(20, 2);
        builder.Property(x => x.DiscountAmount).HasPrecision(20, 2);
        builder.Property(x => x.LineTotal).HasPrecision(20, 2);
        builder.HasIndex(x => new { x.SalesInvoiceId, x.LineNumber }).IsUnique();
        builder.HasIndex(x => x.RevenueAccountId);
        builder.HasOne(x => x.RevenueAccount).WithMany().HasForeignKey(x => x.RevenueAccountId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
