using Finora.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public void Configure(EntityTypeBuilder<Account> builder)
    {
        builder.ToTable("Accounts", table =>
        {
            table.HasCheckConstraint("CK_Accounts_AccountType", "\"AccountType\" BETWEEN 0 AND 4");
            table.HasCheckConstraint("CK_Accounts_NormalBalance", "\"NormalBalance\" BETWEEN 0 AND 1");
            table.HasCheckConstraint("CK_Accounts_NotOwnParent", "\"ParentAccountId\" IS NULL OR \"ParentAccountId\" <> \"Id\"");
            table.HasCheckConstraint("CK_Accounts_NormalBalanceMatchesType", "(\"AccountType\" IN (0,4) AND \"NormalBalance\" = 0) OR (\"AccountType\" IN (1,2,3) AND \"NormalBalance\" = 1)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.AccountCode).HasMaxLength(32).IsRequired();
        builder.Property(x => x.AccountName).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(500);
        builder.HasIndex(x => x.AccountCode).IsUnique();
        builder.HasIndex(x => new { x.AccountType, x.IsActive, x.DisplayOrder });
        builder.HasIndex(x => x.ParentAccountId);
        builder.HasOne(x => x.ParentAccount).WithMany(x => x.Children).HasForeignKey(x => x.ParentAccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
