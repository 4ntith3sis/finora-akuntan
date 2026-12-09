using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class FixedAssetConfiguration : IEntityTypeConfiguration<FixedAsset>
{
    public void Configure(EntityTypeBuilder<FixedAsset> builder)
    {
        builder.ToTable("FixedAssets", table =>
        {
            table.HasCheckConstraint("CK_FixedAssets_Status", "\"Status\" BETWEEN 0 AND 4");
            table.HasCheckConstraint("CK_FixedAssets_Money",
                "\"AcquisitionCost\" > 0 AND \"ResidualValue\" >= 0 AND \"ResidualValue\" <= \"AcquisitionCost\"");
            table.HasCheckConstraint("CK_FixedAssets_UsefulLife", "\"UsefulLifeMonths\" > 0");
            table.HasCheckConstraint("CK_FixedAssets_Method", "\"DepreciationMethod\" IN (0)");
            table.HasCheckConstraint("CK_FixedAssets_Source",
                "(\"SourceType\" = 0 AND \"PurchaseInvoiceId\" IS NULL AND \"PurchaseInvoiceLineId\" IS NULL) " +
                "OR (\"SourceType\" = 1 AND \"PurchaseInvoiceId\" IS NOT NULL AND \"PurchaseInvoiceLineId\" IS NOT NULL)");
            table.HasCheckConstraint("CK_FixedAssets_Date",
                "\"CapitalizationDate\" IS NULL OR \"CapitalizationDate\" >= \"AcquisitionDate\"");
            table.HasCheckConstraint("CK_FixedAssets_Draft",
                "\"Status\" <> 0 OR (\"CapitalizationDate\" IS NULL AND \"CapitalizationJournalId\" IS NULL " +
                "AND \"CapitalizedAt\" IS NULL AND \"ReversalJournalId\" IS NULL AND \"ReversedAt\" IS NULL)");
            table.HasCheckConstraint("CK_FixedAssets_Capitalized",
                "\"Status\" NOT IN (1, 2, 3) OR (\"CapitalizationDate\" IS NOT NULL " +
                "AND \"CapitalizationJournalId\" IS NOT NULL AND \"CapitalizedAt\" IS NOT NULL " +
                "AND \"ReversalJournalId\" IS NULL AND \"ReversedAt\" IS NULL)");
            table.HasCheckConstraint("CK_FixedAssets_Reversed",
                "\"Status\" <> 4 OR (\"CapitalizationDate\" IS NOT NULL AND \"CapitalizationJournalId\" IS NOT NULL " +
                "AND \"CapitalizedAt\" IS NOT NULL AND \"ReversalJournalId\" IS NOT NULL " +
                "AND \"ReversedAt\" IS NOT NULL)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.AssetCode).HasMaxLength(32).IsRequired();
        builder.HasIndex(x => x.AssetCode).IsUnique();
        builder.Property(x => x.AssetName).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(1000);
        builder.Property(x => x.AcquisitionCost).HasPrecision(20, 2);
        builder.Property(x => x.ResidualValue).HasPrecision(20, 2);
        builder.Property(x => x.Location).HasMaxLength(200);
        builder.Property(x => x.SerialNumber).HasMaxLength(100);
        builder.Property(x => x.SupplierReference).HasMaxLength(100);
        builder.HasIndex(x => new { x.CategoryId, x.Status });
        builder.HasIndex(x => new { x.Status, x.AcquisitionDate });
        builder.HasIndex(x => x.CapitalizationDate);
        builder.HasIndex(x => x.PurchaseInvoiceId);
        builder.HasIndex(x => x.PurchaseInvoiceLineId);
        builder.HasIndex(x => x.CapitalizationJournalId);
        builder.HasIndex(x => x.ReversalJournalId).IsUnique().HasFilter("\"ReversalJournalId\" IS NOT NULL");

        builder.HasOne(x => x.Category).WithMany(x => x.Assets).HasForeignKey(x => x.CategoryId)
            .OnDelete(DeleteBehavior.Restrict);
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
        builder.HasOne(x => x.PurchaseInvoice).WithMany().HasForeignKey(x => x.PurchaseInvoiceId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.PurchaseInvoiceLine).WithMany().HasForeignKey(x => x.PurchaseInvoiceLineId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.CapitalizationCounterpartAccount).WithMany()
            .HasForeignKey(x => x.CapitalizationCounterpartAccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.CapitalizationJournal).WithMany().HasForeignKey(x => x.CapitalizationJournalId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.ReversalJournal).WithMany().HasForeignKey(x => x.ReversalJournalId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.CapitalizedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ReversedBy).OnDelete(DeleteBehavior.SetNull);
    }
}
