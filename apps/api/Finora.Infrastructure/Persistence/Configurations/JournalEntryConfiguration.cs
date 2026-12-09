using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class JournalEntryConfiguration : IEntityTypeConfiguration<JournalEntry>
{
    public void Configure(EntityTypeBuilder<JournalEntry> builder)
    {
        builder.ToTable("JournalEntries", table =>
        {
            table.HasCheckConstraint("CK_JournalEntries_Status", "\"Status\" BETWEEN 0 AND 2");
            table.HasCheckConstraint("CK_JournalEntries_TotalsNonNegative", "\"TotalDebit\" >= 0 AND \"TotalCredit\" >= 0");
            table.HasCheckConstraint("CK_JournalEntries_PostedBalanced",
                "\"Status\" <> 1 OR (\"TotalDebit\" > 0 AND \"TotalDebit\" = \"TotalCredit\" AND \"PostedAt\" IS NOT NULL)");
            table.HasCheckConstraint("CK_JournalEntries_ReversedMetadata", "\"Status\" <> 2 OR \"ReversedAt\" IS NOT NULL");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.JournalNumber).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.JournalNumber).IsUnique();
        builder.Property(x => x.Description).HasMaxLength(500).IsRequired();
        builder.Property(x => x.ReferenceNumber).HasMaxLength(100);
        builder.Property(x => x.TotalDebit).HasPrecision(20, 2);
        builder.Property(x => x.TotalCredit).HasPrecision(20, 2);
        builder.HasIndex(x => x.JournalDate);
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.FiscalPeriodId);
        builder.HasIndex(x => x.CreatedBy);
        builder.HasIndex(x => x.ReversalOfJournalId).IsUnique().HasFilter("\"ReversalOfJournalId\" IS NOT NULL");
        builder.HasOne(x => x.FiscalPeriod).WithMany().HasForeignKey(x => x.FiscalPeriodId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.ReversalOf).WithMany().HasForeignKey(x => x.ReversalOfJournalId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.PostedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ReversedBy).OnDelete(DeleteBehavior.SetNull);
    }
}
