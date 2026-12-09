using System.Security.Claims;
using Finora.API.Contracts;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Finora.API.Services;

/// <summary>
/// Helper bersama Fixed Asset Management: validasi akun, pemetaan DTO, agregasi akumulasi
/// penyusutan, dan pembentukan jadwal. Semua nilai uang berasal dari entity/aturan domain;
/// helper tidak pernah menjadi sumber angka yang berbeda dari jurnal.
/// </summary>
internal static class FixedAssetShared
{
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    public static string FormatMoney(decimal amount) => $"Rp{amount:N2}";

    public static Guid? CurrentUserId(HttpContext context) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    /// <summary>
    /// Serializes every state transition that can affect an asset's schedules or disposal:
    /// capitalization reversal, schedule generation, single/batch posting, and disposal.
    /// The lock is transactional and released automatically on commit/rollback. Batch callers
    /// acquire distinct asset locks in a stable order to avoid deadlocks.
    /// </summary>
    public static async Task AcquireAssetLockAsync(FinoraDbContext db, Guid assetId, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(93001, hashtext({assetId.ToString()}))", ct);
    }

    public static async Task AcquireAssetLocksAsync(FinoraDbContext db, IEnumerable<Guid> assetIds,
        CancellationToken ct)
    {
        foreach (var assetId in assetIds.Distinct().OrderBy(x => x.ToString("N"), StringComparer.Ordinal))
            await AcquireAssetLockAsync(db, assetId, ct);
    }

    public static string? NormalizeOptional(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }

    public static string? ValidateText(string? value, string label, int maxLength, bool required)
    {
        if (string.IsNullOrWhiteSpace(value)) return required ? $"{label} wajib diisi." : null;
        return value.Trim().Length > maxLength ? $"{label} maksimal {maxLength} karakter." : null;
    }

    /// <summary>Akun harus ada, aktif, non-header, dan bertipe salah satu yang diizinkan.</summary>
    public static async Task<string?> ValidateAccountAsync(FinoraDbContext db, Guid accountId, string label,
        CancellationToken ct, params AccountType[] allowedTypes)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == accountId, ct);
        return ValidateAccount(account, label, allowedTypes);
    }

    public static string? ValidateAccount(Account? account, string label, params AccountType[] allowedTypes)
    {
        if (account is null) return $"{label} tidak ditemukan.";
        if (!account.IsActive) return $"{label} {account.AccountCode} tidak aktif.";
        if (account.IsHeader) return $"{label} {account.AccountCode} adalah akun header dan tidak dapat digunakan.";
        if (allowedTypes.Length > 0 && !allowedTypes.Contains(account.AccountType))
            return $"{label} {account.AccountCode} harus bertipe {string.Join("/", allowedTypes)}.";
        return null;
    }

    public static async Task<string?> ValidateCategoryAccountsAsync(FinoraDbContext db, Guid assetAccountId,
        Guid accumulatedAccountId, Guid expenseAccountId, Guid? gainAccountId, Guid? lossAccountId,
        CancellationToken ct)
    {
        var issue = await ValidateAccountAsync(db, assetAccountId, "Akun aset", ct, AccountType.Asset)
            ?? await ValidateAccountAsync(db, accumulatedAccountId, "Akun akumulasi penyusutan", ct,
                AccountType.Asset)
            ?? await ValidateAccountAsync(db, expenseAccountId, "Akun beban penyusutan", ct, AccountType.Expense);
        if (issue is not null) return issue;
        if (assetAccountId == accumulatedAccountId)
            return "Akun aset dan akun akumulasi penyusutan tidak boleh sama.";
        if (gainAccountId is Guid gainId)
        {
            issue = await ValidateAccountAsync(db, gainId, "Akun gain pelepasan", ct, AccountType.Revenue);
            if (issue is not null) return issue;
        }
        if (lossAccountId is Guid lossId)
        {
            issue = await ValidateAccountAsync(db, lossId, "Akun loss pelepasan", ct, AccountType.Expense);
            if (issue is not null) return issue;
        }
        return null;
    }

    /// <summary>Akun lawan manual boleh akun non-header aktif apa pun selain akun aset/akumulasi aset itu.</summary>
    public static async Task<string?> ValidateCounterpartAccountAsync(FinoraDbContext db, Guid accountId,
        Guid assetAccountId, Guid accumulatedAccountId, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == accountId, ct);
        var issue = ValidateAccount(account, "Akun lawan kapitalisasi");
        if (issue is not null) return issue;
        if (accountId == assetAccountId || accountId == accumulatedAccountId)
            return "Akun lawan kapitalisasi tidak boleh sama dengan akun aset atau akumulasi penyusutan.";
        return null;
    }

    public static async Task<Dictionary<Guid, decimal>> LoadAccumulatedAsync(FinoraDbContext db,
        IReadOnlyCollection<Guid> assetIds, DateOnly? asOfDate, CancellationToken ct)
    {
        if (assetIds.Count == 0) return [];
        var ids = assetIds;
        var query = db.DepreciationSchedules.AsNoTracking()
            .Where(x => ids.Contains(x.AssetId) && x.Status == DepreciationScheduleStatus.Posted);
        if (asOfDate is DateOnly asOf) query = query.Where(x => x.PeriodDate <= asOf);
        var rows = await query.GroupBy(x => x.AssetId)
            .Select(group => new { AssetId = group.Key, Amount = group.Sum(x => x.DepreciationAmount) })
            .ToListAsync(ct);
        return rows.ToDictionary(x => x.AssetId, x => x.Amount);
    }

    public static async Task<decimal> LoadAccumulatedAsync(FinoraDbContext db, Guid assetId, DateOnly? asOfDate,
        CancellationToken ct)
    {
        var map = await LoadAccumulatedAsync(db, new[] { assetId }, asOfDate, ct);
        return map.GetValueOrDefault(assetId);
    }

    /// <summary>Jadwal deterministik dari aturan domain. Dipanggil hanya setelah aset dikapitalisasi.</summary>
    public static List<DepreciationSchedule> BuildSchedules(FixedAsset asset)
    {
        if (asset.CapitalizationDate is not DateOnly capitalizationDate)
            throw new InvalidOperationException("Jadwal hanya dapat dibuat untuk aset yang sudah dikapitalisasi.");
        var (year, month) = FixedAssetRules.FirstDepreciationPeriod(capitalizationDate);
        var rows = FixedAssetRules.BuildStraightLineSchedule(asset.AcquisitionCost, asset.ResidualValue,
            asset.UsefulLifeMonths, year, month);
        return rows.Select(row => new DepreciationSchedule
        {
            Id = Guid.NewGuid(),
            AssetId = asset.Id,
            PeriodYear = row.Year,
            PeriodMonth = row.Month,
            PeriodDate = row.PeriodDate,
            OpeningBookValue = row.OpeningBookValue,
            DepreciationAmount = row.DepreciationAmount,
            AccumulatedDepreciation = row.AccumulatedDepreciation,
            ClosingBookValue = row.ClosingBookValue,
            Status = DepreciationScheduleStatus.Unposted
        }).ToList();
    }

    public static FixedAssetAccountRefDto Ref(Account account) =>
        new(account.Id, account.AccountCode, account.AccountName);

    public static FixedAssetScheduleDto MapSchedule(DepreciationSchedule schedule, FixedAsset asset,
        string? postedByName) =>
        new(schedule.Id, schedule.AssetId, asset.AssetCode, asset.AssetName, asset.CategoryId,
            asset.Category!.CategoryCode, asset.Category.CategoryName, schedule.PeriodYear, schedule.PeriodMonth,
            schedule.PeriodDate, schedule.OpeningBookValue, schedule.DepreciationAmount,
            schedule.AccumulatedDepreciation, schedule.ClosingBookValue, schedule.Status,
            schedule.JournalEntryId, schedule.JournalEntry?.JournalNumber, postedByName, schedule.PostedAt);

    public static FixedAssetListItemDto MapListItem(FixedAsset asset, decimal accumulated)
    {
        var netBookValue = FixedAssetRules.NetBookValue(asset.AcquisitionCost, accumulated);
        return new FixedAssetListItemDto(asset.Id, asset.AssetCode, asset.AssetName, asset.CategoryId,
            asset.Category!.CategoryCode, asset.Category.CategoryName, asset.AcquisitionDate,
            asset.CapitalizationDate, asset.AcquisitionCost, accumulated, netBookValue, asset.ResidualValue,
            asset.UsefulLifeMonths, asset.DepreciationMethod, asset.Status, asset.SourceType,
            asset.PurchaseInvoiceId, asset.PurchaseInvoice?.InvoiceNumber, asset.PurchaseInvoiceLineId,
            asset.CapitalizationJournalId, asset.CapitalizationJournal?.JournalNumber, asset.Location,
            asset.SerialNumber, asset.SupplierReference, asset.Disposal?.DisposalDate, asset.CreatedAt);
    }

    public static FixedAssetDisposalDto MapDisposal(FixedAssetDisposal disposal, FixedAsset asset,
        string? disposedByName) =>
        new(disposal.Id, asset.Id, asset.AssetCode, asset.AssetName, asset.CategoryId,
            asset.Category!.CategoryCode, asset.Category.CategoryName, disposal.DisposalDate,
            disposal.DisposalType, disposal.Proceeds, disposal.AccumulatedDepreciation, disposal.NetBookValue,
            disposal.GainLoss, disposal.ProceedsAccount is null ? null : Ref(disposal.ProceedsAccount),
            disposal.GainOnDisposalAccount is null ? null : Ref(disposal.GainOnDisposalAccount),
            disposal.LossOnDisposalAccount is null ? null : Ref(disposal.LossOnDisposalAccount),
            disposal.JournalEntryId, disposal.JournalEntry?.JournalNumber ?? string.Empty, disposal.Reason,
            disposedByName, disposal.DisposedAt, disposal.CreatedAt);

    public static FixedAssetCategoryDto MapCategory(FixedAssetCategory category, int assetCount) =>
        new(category.Id, category.CategoryCode, category.CategoryName, category.Description,
            Ref(category.AssetAccount!), Ref(category.AccumulatedDepreciationAccount!),
            Ref(category.DepreciationExpenseAccount!),
            category.GainOnDisposalAccount is null ? null : Ref(category.GainOnDisposalAccount),
            category.LossOnDisposalAccount is null ? null : Ref(category.LossOnDisposalAccount),
            category.DefaultUsefulLifeMonths, category.DefaultDepreciationMethod, category.IsActive, assetCount,
            category.CreatedAt, category.UpdatedAt);

    public static string? MapAssetCodeConflict(DbUpdateException exception) =>
        IsUniqueViolation(exception, "IX_FixedAssets_AssetCode")
            ? "Nomor aset bentrok. Silakan coba lagi."
            : null;

    public static bool IsCategoryCodeConflict(DbUpdateException exception) =>
        IsUniqueViolation(exception, "IX_FixedAssetCategories_CategoryCode");

    public static bool IsScheduleConflict(DbUpdateException exception) =>
        IsUniqueViolation(exception, "IX_DepreciationSchedules_AssetId_PeriodYear_PeriodMonth")
        || IsUniqueViolation(exception, "IX_DepreciationSchedules_JournalEntryId");

    public static bool IsDisposalConflict(DbUpdateException exception) =>
        IsUniqueViolation(exception, "IX_FixedAssetDisposals_AssetId")
        || IsUniqueViolation(exception, "IX_FixedAssetDisposals_JournalEntryId");

    private static bool IsUniqueViolation(DbUpdateException exception, string constraint) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        } postgres && postgres.ConstraintName == constraint;
}
