using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class BankReconciliationConfiguration : IEntityTypeConfiguration<BankReconciliation>
{
    public void Configure(EntityTypeBuilder<BankReconciliation> builder)
    {
        builder.ToTable("BankReconciliations", table =>
        {
            table.HasCheckConstraint("CK_BankReconciliation_Status", "\"Status\" BETWEEN 0 AND 2");
            table.HasCheckConstraint("CK_BankReconciliation_Period", "\"PeriodStart\" <= \"PeriodEnd\"");
            table.HasCheckConstraint("CK_BankReconciliation_Balances",
                "\"OpeningBalance\" >= 0 AND \"ClosingBalance\" >= 0");
            table.HasCheckConstraint("CK_BankReconciliation_Completed",
                "\"Status\" <> 2 OR \"CompletedAt\" IS NOT NULL");
        });
        builder.HasKey(x => x.Id);
        // Satu rekonsiliasi per rekening dan periode (mencegah rekonsiliasi ganda yang
        // berebut transaksi yang sama untuk di-match).
        builder.HasIndex(x => new { x.BankAccountId, x.PeriodStart, x.PeriodEnd }).IsUnique();
        builder.HasIndex(x => x.Status);
        builder.Property(x => x.OpeningBalance).HasPrecision(20, 2);
        builder.Property(x => x.ClosingBalance).HasPrecision(20, 2);
        builder.HasOne(x => x.BankAccount).WithMany().HasForeignKey(x => x.BankAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.CompletedBy).OnDelete(DeleteBehavior.SetNull);
    }
}
