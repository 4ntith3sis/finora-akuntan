using Finora.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class BankAccountConfiguration : IEntityTypeConfiguration<BankAccount>
{
    public void Configure(EntityTypeBuilder<BankAccount> builder)
    {
        builder.ToTable("BankAccounts");
        builder.HasKey(x => x.Id);
        // Satu akun COA hanya boleh menjadi satu rekening bank (tanpa double counting, §6.3).
        builder.HasIndex(x => x.AccountId).IsUnique();
        // Nomor rekening sama pada bank yang sama = duplikat registry.
        builder.HasIndex(x => new { x.BankName, x.AccountNumber }).IsUnique();
        builder.Property(x => x.BankName).HasMaxLength(100).IsRequired();
        builder.Property(x => x.AccountName).HasMaxLength(200).IsRequired();
        builder.Property(x => x.AccountNumber).HasMaxLength(34).IsRequired();
        builder.Property(x => x.BranchName).HasMaxLength(100);
        builder.Property(x => x.Description).HasMaxLength(500);
        builder.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
