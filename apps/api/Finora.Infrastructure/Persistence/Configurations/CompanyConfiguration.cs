using Finora.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class CompanyConfiguration : IEntityTypeConfiguration<Company>
{
    public void Configure(EntityTypeBuilder<Company> builder)
    {
        builder.ToTable("Companies", table =>
        {
            table.HasCheckConstraint("CK_Companies_Singleton", "\"Id\" = '00000000-0000-0000-0000-000000000001'");
            table.HasCheckConstraint("CK_Companies_FiscalYearStartMonth", "\"FiscalYearStartMonth\" BETWEEN 1 AND 12");
            table.HasCheckConstraint("CK_Companies_CurrencyCode", "\"CurrencyCode\" ~ '^[A-Z]{3}$'");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.CompanyName).HasMaxLength(200).IsRequired();
        builder.Property(x => x.BusinessName).HasMaxLength(200);
        builder.Property(x => x.BusinessType).HasMaxLength(100);
        builder.Property(x => x.BusinessField).HasMaxLength(150);
        builder.Property(x => x.TaxIdentificationNumber).HasMaxLength(32);
        builder.Property(x => x.Address).HasMaxLength(500);
        builder.Property(x => x.City).HasMaxLength(100);
        builder.Property(x => x.Province).HasMaxLength(100);
        builder.Property(x => x.PostalCode).HasMaxLength(16);
        builder.Property(x => x.Country).HasMaxLength(100).IsRequired();
        builder.Property(x => x.PhoneNumber).HasMaxLength(40);
        builder.Property(x => x.Email).HasMaxLength(254);
        builder.Property(x => x.Website).HasMaxLength(255);
        builder.Property(x => x.CurrencyCode).HasMaxLength(3).IsRequired();
        builder.Property(x => x.TimeZone).HasMaxLength(80).IsRequired();
    }
}
