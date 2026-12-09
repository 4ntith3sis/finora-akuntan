using Finora.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class FiscalPeriodConfiguration : IEntityTypeConfiguration<FiscalPeriod>
{
    public void Configure(EntityTypeBuilder<FiscalPeriod> builder)
    {
        builder.ToTable("FiscalPeriods", table =>
        {
            table.HasCheckConstraint("CK_FiscalPeriods_DateRange", "\"StartDate\" <= \"EndDate\"");
            table.HasCheckConstraint("CK_FiscalPeriods_Type", "\"PeriodType\" IN (0, 1)");
            table.HasCheckConstraint("CK_FiscalPeriods_Status", "\"Status\" IN (0, 1)");
            table.HasCheckConstraint("CK_FiscalPeriods_AnnualParent", "(\"PeriodType\" = 0 AND \"ParentPeriodId\" IS NULL) OR (\"PeriodType\" = 1 AND \"ParentPeriodId\" IS NOT NULL)");
            table.HasCheckConstraint("CK_FiscalPeriods_CurrentIsMonthly", "NOT \"IsCurrent\" OR \"PeriodType\" = 1");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Name).HasMaxLength(120).IsRequired();
        builder.HasIndex(x => x.Name).IsUnique();
        builder.HasIndex(x => new { x.StartDate, x.EndDate });
        builder.HasIndex(x => x.ParentPeriodId);
        builder.HasIndex(x => new { x.ParentPeriodId, x.StartDate, x.EndDate }).IsUnique().HasFilter("\"ParentPeriodId\" IS NOT NULL");
        builder.HasIndex(x => x.IsCurrent).IsUnique().HasFilter("\"IsCurrent\" = TRUE");
        builder.HasOne(x => x.ParentPeriod).WithMany().HasForeignKey(x => x.ParentPeriodId).OnDelete(DeleteBehavior.Restrict);
    }
}
