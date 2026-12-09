using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class DepreciationScheduleConfiguration : IEntityTypeConfiguration<DepreciationSchedule>
{
    public void Configure(EntityTypeBuilder<DepreciationSchedule> builder)
    {
        builder.ToTable("DepreciationSchedules", table =>
        {
            table.HasCheckConstraint("CK_DepreciationSchedules_Period",
                "\"PeriodYear\" BETWEEN 1900 AND 9998 AND \"PeriodMonth\" BETWEEN 1 AND 12");
            table.HasCheckConstraint("CK_DepreciationSchedules_Status", "\"Status\" BETWEEN 0 AND 1");
            table.HasCheckConstraint("CK_DepreciationSchedules_Money",
                "\"OpeningBookValue\" >= 0 AND \"DepreciationAmount\" >= 0 " +
                "AND \"AccumulatedDepreciation\" >= 0 AND \"ClosingBookValue\" >= 0");
            table.HasCheckConstraint("CK_DepreciationSchedules_BookValue",
                "\"OpeningBookValue\" = \"ClosingBookValue\" + \"DepreciationAmount\"");
            table.HasCheckConstraint("CK_DepreciationSchedules_UnpostedMetadata",
                "\"Status\" <> 0 OR (\"JournalEntryId\" IS NULL AND \"PostedAt\" IS NULL AND \"PostedBy\" IS NULL)");
            table.HasCheckConstraint("CK_DepreciationSchedules_PostedMetadata",
                "\"Status\" <> 1 OR (\"JournalEntryId\" IS NOT NULL AND \"PostedAt\" IS NOT NULL " +
                "AND \"PostedBy\" IS NOT NULL)");
        });

        builder.HasKey(x => x.Id);
        builder.HasIndex(x => new { x.AssetId, x.PeriodYear, x.PeriodMonth }).IsUnique();
        builder.HasIndex(x => new { x.Status, x.PeriodYear, x.PeriodMonth });
        builder.HasIndex(x => x.PeriodDate);
        builder.HasIndex(x => x.JournalEntryId).IsUnique().HasFilter("\"JournalEntryId\" IS NOT NULL");
        builder.HasOne(x => x.Asset).WithMany(x => x.DepreciationSchedules).HasForeignKey(x => x.AssetId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.JournalEntry).WithMany().HasForeignKey(x => x.JournalEntryId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.PostedBy).OnDelete(DeleteBehavior.SetNull);
    }
}
