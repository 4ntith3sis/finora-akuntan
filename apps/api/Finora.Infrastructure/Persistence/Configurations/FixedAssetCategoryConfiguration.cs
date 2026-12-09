using Finora.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class FixedAssetCategoryConfiguration : IEntityTypeConfiguration<FixedAssetCategory>
{
    public void Configure(EntityTypeBuilder<FixedAssetCategory> builder)
    {
        builder.ToTable("FixedAssetCategories", table =>
        {
            table.HasCheckConstraint("CK_FixedAssetCategories_UsefulLife", "\"DefaultUsefulLifeMonths\" > 0");
            table.HasCheckConstraint("CK_FixedAssetCategories_Method", "\"DefaultDepreciationMethod\" IN (0)");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.CategoryCode).HasMaxLength(32).IsRequired();
        builder.Property(x => x.CategoryName).HasMaxLength(150).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(500);
        builder.HasIndex(x => x.CategoryCode).IsUnique();
        builder.HasIndex(x => new { x.IsActive, x.CategoryName });
        builder.HasOne(x => x.AssetAccount).WithMany().HasForeignKey(x => x.AssetAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.AccumulatedDepreciationAccount).WithMany()
            .HasForeignKey(x => x.AccumulatedDepreciationAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.DepreciationExpenseAccount).WithMany()
            .HasForeignKey(x => x.DepreciationExpenseAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.GainOnDisposalAccount).WithMany().HasForeignKey(x => x.GainOnDisposalAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.LossOnDisposalAccount).WithMany().HasForeignKey(x => x.LossOnDisposalAccountId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
