using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class FixedAssetDisposalConfiguration : IEntityTypeConfiguration<FixedAssetDisposal>
{
    public void Configure(EntityTypeBuilder<FixedAssetDisposal> builder)
    {
        builder.ToTable("FixedAssetDisposals", table =>
        {
            table.HasCheckConstraint("CK_FixedAssetDisposals_Type", "\"DisposalType\" BETWEEN 0 AND 2");
            table.HasCheckConstraint("CK_FixedAssetDisposals_Money",
                "\"Proceeds\" >= 0 AND \"AccumulatedDepreciation\" >= 0 AND \"NetBookValue\" >= 0");
            table.HasCheckConstraint("CK_FixedAssetDisposals_GainLoss",
                "\"GainLoss\" = \"Proceeds\" - \"NetBookValue\"");
        });

        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.AssetId).IsUnique();
        builder.HasIndex(x => x.DisposalDate);
        builder.HasIndex(x => x.DisposalType);
        builder.HasIndex(x => x.JournalEntryId).IsUnique();
        builder.Property(x => x.Proceeds).HasPrecision(20, 2);
        builder.Property(x => x.AccumulatedDepreciation).HasPrecision(20, 2);
        builder.Property(x => x.NetBookValue).HasPrecision(20, 2);
        builder.Property(x => x.GainLoss).HasPrecision(20, 2);
        builder.Property(x => x.Reason).HasMaxLength(500);
        builder.HasOne(x => x.Asset).WithOne(x => x.Disposal).HasForeignKey<FixedAssetDisposal>(x => x.AssetId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.ProceedsAccount).WithMany().HasForeignKey(x => x.ProceedsAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.GainOnDisposalAccount).WithMany().HasForeignKey(x => x.GainOnDisposalAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.LossOnDisposalAccount).WithMany().HasForeignKey(x => x.LossOnDisposalAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.JournalEntry).WithMany().HasForeignKey(x => x.JournalEntryId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.DisposedBy).OnDelete(DeleteBehavior.SetNull);
    }
}
