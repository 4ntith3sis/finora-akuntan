using Finora.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.ToTable("Customers", table =>
        {
            table.HasCheckConstraint("CK_Customer_PaymentTermsDays", "\"PaymentTermsDays\" BETWEEN 0 AND 3650");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.CustomerCode).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.CustomerCode).IsUnique();
        builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
        builder.Property(x => x.ContactPerson).HasMaxLength(100);
        builder.Property(x => x.Email).HasMaxLength(254);
        builder.Property(x => x.Phone).HasMaxLength(32);
        builder.Property(x => x.Address).HasMaxLength(500);
        builder.Property(x => x.TaxIdentificationNumber).HasMaxLength(32);
        builder.HasIndex(x => x.Name);
        builder.HasOne(x => x.ReceivableAccount).WithMany().HasForeignKey(x => x.ReceivableAccountId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
