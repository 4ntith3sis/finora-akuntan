using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Finora.Infrastructure.Persistence.Configurations;

public sealed class PeriodEndWorkflowConfiguration : IEntityTypeConfiguration<PeriodEndWorkflow>
{
    public void Configure(EntityTypeBuilder<PeriodEndWorkflow> builder)
    {
        builder.ToTable("PeriodEndWorkflows", table =>
        {
            table.HasCheckConstraint("CK_PeriodEndWorkflows_Status", "\"Status\" BETWEEN 0 AND 5");
        });
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.FiscalPeriodId).IsUnique();
        builder.HasIndex(x => x.Status);
        builder.HasOne(x => x.FiscalPeriod).WithMany().HasForeignKey(x => x.FiscalPeriodId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.StartedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.SubmittedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ApprovedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ClosedBy).OnDelete(DeleteBehavior.SetNull);
        builder.Property(x => x.LastValidationHash).HasMaxLength(64);
    }
}

public sealed class PeriodEndValidationConfiguration : IEntityTypeConfiguration<PeriodEndValidation>
{
    public void Configure(EntityTypeBuilder<PeriodEndValidation> builder)
    {
        builder.ToTable("PeriodEndValidations", table =>
        {
            table.HasCheckConstraint("CK_PeriodEndValidations_Overall", "\"OverallStatus\" BETWEEN 0 AND 2");
            table.HasCheckConstraint("CK_PeriodEndValidations_Counts",
                "\"PassedCount\" >= 0 AND \"WarningCount\" >= 0 AND \"FailedCount\" >= 0");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.DataHash).HasMaxLength(64).IsRequired();
        builder.HasIndex(x => new { x.FiscalPeriodId, x.RunAt });
        builder.HasIndex(x => x.DataHash);
        builder.HasOne(x => x.FiscalPeriod).WithMany().HasForeignKey(x => x.FiscalPeriodId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.RunBy).OnDelete(DeleteBehavior.SetNull);
    }
}

public sealed class PeriodEndChecklistResultConfiguration : IEntityTypeConfiguration<PeriodEndChecklistResult>
{
    public void Configure(EntityTypeBuilder<PeriodEndChecklistResult> builder)
    {
        builder.ToTable("PeriodEndChecklistResults", table =>
        {
            table.HasCheckConstraint("CK_PeriodEndChecklistResults_Status", "\"Status\" BETWEEN 0 AND 3");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.AreaCode).HasMaxLength(8).IsRequired();
        builder.Property(x => x.AreaName).HasMaxLength(160).IsRequired();
        builder.Property(x => x.ActualValue).HasMaxLength(500).IsRequired();
        builder.Property(x => x.ExpectedValue).HasMaxLength(500).IsRequired();
        builder.Property(x => x.Message).HasMaxLength(1000).IsRequired();
        builder.Property(x => x.Reference).HasMaxLength(500);
        builder.Property(x => x.Difference).HasPrecision(20, 2);
        builder.HasIndex(x => new { x.ValidationId, x.SortOrder });
        builder.HasIndex(x => new { x.ValidationId, x.AreaCode }).IsUnique();
        builder.HasOne(x => x.Validation).WithMany(x => x.Items).HasForeignKey(x => x.ValidationId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class PeriodEndAdjustmentConfiguration : IEntityTypeConfiguration<PeriodEndAdjustment>
{
    public void Configure(EntityTypeBuilder<PeriodEndAdjustment> builder)
    {
        builder.ToTable("PeriodEndAdjustments");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Notes).HasMaxLength(500);
        builder.HasIndex(x => x.JournalEntryId).IsUnique();
        builder.HasIndex(x => x.FiscalPeriodId);
        builder.HasOne(x => x.FiscalPeriod).WithMany().HasForeignKey(x => x.FiscalPeriodId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.JournalEntry).WithMany().HasForeignKey(x => x.JournalEntryId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
    }
}

public sealed class PeriodEndClosingConfiguration : IEntityTypeConfiguration<PeriodEndClosing>
{
    public void Configure(EntityTypeBuilder<PeriodEndClosing> builder)
    {
        builder.ToTable("PeriodEndClosings", table =>
        {
            table.HasCheckConstraint("CK_PeriodEndClosings_Type", "\"ClosingType\" IN (0, 1)");
            table.HasCheckConstraint("CK_PeriodEndClosings_Status", "\"Status\" IN (0, 1)");
            table.HasCheckConstraint("CK_PeriodEndClosings_ClosedAt", "\"ClosedAt\" IS NOT NULL");
            table.HasCheckConstraint("CK_PeriodEndClosings_Active",
                "(\"Status\" = 0 AND \"IsActive\" AND \"ReopenedAt\" IS NULL) OR " +
                "(\"Status\" = 1 AND NOT \"IsActive\" AND \"ReopenedAt\" IS NOT NULL)");
            table.HasCheckConstraint("CK_PeriodEndClosings_ReopenReason",
                "\"Status\" <> 1 OR \"ReopenReason\" IS NOT NULL");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ReopenReason).HasMaxLength(500);
        builder.Property(x => x.Notes).HasMaxLength(1000);
        builder.HasIndex(x => new { x.FiscalPeriodId, x.ClosingType, x.ClosedAt });
        // Hanya satu penutupan aktif untuk setiap periode + jenis; riwayat reopen tetap disimpan.
        builder.HasIndex(x => new { x.FiscalPeriodId, x.ClosingType }).IsUnique()
            .HasFilter("\"IsActive\" = TRUE");
        builder.HasIndex(x => x.ClosingJournalId).IsUnique().HasFilter("\"ClosingJournalId\" IS NOT NULL");
        builder.HasIndex(x => x.ReversalJournalId).IsUnique().HasFilter("\"ReversalJournalId\" IS NOT NULL");
        builder.HasOne(x => x.FiscalPeriod).WithMany().HasForeignKey(x => x.FiscalPeriodId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.ClosingJournal).WithMany().HasForeignKey(x => x.ClosingJournalId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.ReversalJournal).WithMany().HasForeignKey(x => x.ReversalJournalId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ClosedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ReopenedBy).OnDelete(DeleteBehavior.SetNull);
    }
}

public sealed class YearEndClosingSettingConfiguration : IEntityTypeConfiguration<YearEndClosingSetting>
{
    public void Configure(EntityTypeBuilder<YearEndClosingSetting> builder)
    {
        builder.ToTable("YearEndClosingSettings");
        builder.HasKey(x => x.Id);
        builder.HasOne(x => x.RetainedEarningsAccount).WithMany().HasForeignKey(x => x.RetainedEarningsAccountId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UpdatedBy).OnDelete(DeleteBehavior.SetNull);
    }
}
