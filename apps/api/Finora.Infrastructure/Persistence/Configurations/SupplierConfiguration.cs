using Finora.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class SupplierConfiguration : IEntityTypeConfiguration<Supplier>
{
    public void Configure(EntityTypeBuilder<Supplier> builder)
    {
        builder.ToTable("Suppliers", table =>
        {
            table.HasCheckConstraint("CK_Supplier_PaymentTermsDays", "\"PaymentTermsDays\" BETWEEN 0 AND 3650");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.SupplierCode).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.SupplierCode).IsUnique();
        builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
        builder.Property(x => x.ContactPerson).HasMaxLength(100);
        builder.Property(x => x.Email).HasMaxLength(254);
        builder.Property(x => x.Phone).HasMaxLength(32);
        builder.Property(x => x.Address).HasMaxLength(500);
        builder.Property(x => x.TaxIdentificationNumber).HasMaxLength(32);
        builder.HasIndex(x => x.Name);
        builder.HasOne(x => x.PayableAccount).WithMany().HasForeignKey(x => x.PayableAccountId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
