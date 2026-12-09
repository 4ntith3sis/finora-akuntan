using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Laporan Fixed Asset Management (Phase 9). Semua laporan hanya membaca register, jadwal
/// Posted, dan disposal; tidak ada tabel saldo baru dan tidak ada penulisan data.
/// </summary>
public static class FixedAssetReportEndpoints
{
    public static void MapFixedAssetReportEndpoints(this WebApplication app)
    {
        var reports = app.MapGroup("/api/v1/reports").RequireAuthorization("Authenticated");
        reports.MapGet("/fixed-assets", RegisterAsync);
        reports.MapGet("/depreciation", DepreciationAsync);
        reports.MapGet("/asset-movements", MovementsAsync);
        reports.MapGet("/asset-disposals", DisposalsAsync);
    }

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static async Task<IResult> RegisterAsync(FinoraDbContext db, DateOnly? asOfDate, Guid? categoryId,
        FixedAssetStatus? status, CancellationToken ct)
    {
        var asOf = asOfDate ?? FixedAssetShared.Today;
        var query = db.FixedAssets.AsNoTracking()
            .Where(x => x.CapitalizationDate != null && x.CapitalizationDate <= asOf &&
                x.Status != FixedAssetStatus.Draft && x.Status != FixedAssetStatus.Reversed &&
                (x.Disposal == null || x.Disposal.DisposalDate >= asOf));
        if (categoryId.HasValue) query = query.Where(x => x.CategoryId == categoryId.Value);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        var rows = await query.Include(x => x.Category).OrderBy(x => x.Category!.CategoryCode)
            .ThenBy(x => x.AssetCode).ToListAsync(ct);
        var accumulated = await FixedAssetShared.LoadAccumulatedAsync(db, rows.Select(x => x.Id).ToList(),
            asOf, ct);
        var items = rows.Select(x =>
        {
            var accum = accumulated.GetValueOrDefault(x.Id);
            return new FixedAssetRegisterRowDto(x.Id, x.AssetCode, x.AssetName, x.CategoryId,
                x.Category!.CategoryCode, x.Category.CategoryName, x.AcquisitionDate, x.CapitalizationDate,
                x.AcquisitionCost, accum, FixedAssetRules.NetBookValue(x.AcquisitionCost, accum),
                x.ResidualValue, x.UsefulLifeMonths, x.Status, x.SourceType, x.Location);
        }).ToList();
        var totals = new FixedAssetRegisterTotalsDto(items.Count, items.Sum(x => x.AcquisitionCost),
            items.Sum(x => x.AccumulatedDepreciation), items.Sum(x => x.NetBookValue));
        return Results.Ok(new ApiResponse<object>(true, "Laporan register aset tetap.",
            new FixedAssetRegisterReportDto(asOf, categoryId, status, items, totals)));
    }

    private static async Task<IResult> DepreciationAsync(FinoraDbContext db, DateOnly? startDate,
        DateOnly? endDate, Guid? categoryId, Guid? assetId, CancellationToken ct)
    {
        var today = FixedAssetShared.Today;
        var start = startDate ?? new DateOnly(today.Year, 1, 1);
        var end = endDate ?? today;
        if (end < start) return Invalid("Tanggal akhir harus setelah atau sama dengan tanggal awal.");
        var query = db.DepreciationSchedules.AsNoTracking()
            .Where(x => x.PeriodDate >= start && x.PeriodDate <= end);
        if (categoryId.HasValue) query = query.Where(x => x.Asset!.CategoryId == categoryId.Value);
        if (assetId.HasValue) query = query.Where(x => x.AssetId == assetId.Value);
        var rows = await query.OrderBy(x => x.PeriodDate).ThenBy(x => x.Asset!.AssetCode)
            .Include(x => x.Asset).ThenInclude(x => x!.Category)
            .Include(x => x.JournalEntry)
            .AsSplitQuery()
            .ToListAsync(ct);
        var items = rows.Select(x => new DepreciationReportRowDto(x.Id, x.AssetId, x.Asset!.AssetCode,
            x.Asset.AssetName, x.Asset.CategoryId, x.Asset.Category!.CategoryCode,
            x.Asset.Category.CategoryName, x.PeriodYear, x.PeriodMonth, x.PeriodDate, x.OpeningBookValue,
            x.DepreciationAmount, x.AccumulatedDepreciation, x.ClosingBookValue, x.Status,
            x.JournalEntryId, x.JournalEntry?.JournalNumber)).ToList();
        var totals = new DepreciationReportTotalsDto(items.Count,
            items.Count(x => x.Status == DepreciationScheduleStatus.Posted),
            items.Count(x => x.Status == DepreciationScheduleStatus.Unposted),
            items.Sum(x => x.DepreciationAmount),
            items.Where(x => x.Status == DepreciationScheduleStatus.Posted)
                .Sum(x => x.DepreciationAmount));
        return Results.Ok(new ApiResponse<object>(true, "Laporan penyusutan.",
            new DepreciationReportDto(start, end, categoryId, assetId, items, totals)));
    }

    private static async Task<IResult> MovementsAsync(FinoraDbContext db, DateOnly? startDate, DateOnly? endDate,
        Guid? categoryId, CancellationToken ct)
    {
        var today = FixedAssetShared.Today;
        var start = startDate ?? new DateOnly(today.Year, 1, 1);
        var end = endDate ?? today;
        if (end < start) return Invalid("Tanggal akhir harus setelah atau sama dengan tanggal awal.");
        var query = db.FixedAssets.AsNoTracking()
            .Where(x => x.CapitalizationDate != null && x.CapitalizationDate <= end &&
                x.Status != FixedAssetStatus.Draft && x.Status != FixedAssetStatus.Reversed);
        if (categoryId.HasValue) query = query.Where(x => x.CategoryId == categoryId.Value);
        var assets = await query.Include(x => x.Category).Include(x => x.Disposal)
            .AsSplitQuery().ToListAsync(ct);
        var activeAssets = assets.Where(x => x.Disposal is null || x.Disposal.DisposalDate >= start).ToList();
        var ids = assets.Select(x => x.Id).ToList();
        var openingRows = ids.Count == 0
            ? []
            : await db.DepreciationSchedules.AsNoTracking()
                .Where(x => ids.Contains(x.AssetId) && x.Status == DepreciationScheduleStatus.Posted &&
                    x.PeriodDate < start)
                .GroupBy(x => x.AssetId)
                .Select(group => new { AssetId = group.Key, Amount = group.Sum(x => x.DepreciationAmount) })
                .ToListAsync(ct);
        var periodRows = ids.Count == 0
            ? []
            : await db.DepreciationSchedules.AsNoTracking()
                .Where(x => ids.Contains(x.AssetId) && x.Status == DepreciationScheduleStatus.Posted &&
                    x.PeriodDate >= start && x.PeriodDate <= end)
                .GroupBy(x => x.AssetId)
                .Select(group => new { AssetId = group.Key, Amount = group.Sum(x => x.DepreciationAmount) })
                .ToListAsync(ct);
        var openingMap = openingRows.ToDictionary(x => x.AssetId, x => x.Amount);
        var periodMap = periodRows.ToDictionary(x => x.AssetId, x => x.Amount);

        var rows = activeAssets.GroupBy(x => new { x.CategoryId, x.Category!.CategoryCode, x.Category.CategoryName })
            .Select(group =>
            {
                var openingCost = 0m;
                var additions = 0m;
                var disposals = 0m;
                var openingAccumulated = 0m;
                var depreciation = 0m;
                var depreciationRemoved = 0m;
                foreach (var asset in group)
                {
                    var capitalizationDate = asset.CapitalizationDate!.Value;
                    if (capitalizationDate < start) openingCost += asset.AcquisitionCost;
                    else additions += asset.AcquisitionCost;
                    openingAccumulated += openingMap.GetValueOrDefault(asset.Id);
                    depreciation += periodMap.GetValueOrDefault(asset.Id);
                    if (asset.Disposal is { } disposal && disposal.DisposalDate >= start &&
                        disposal.DisposalDate <= end)
                    {
                        disposals += asset.AcquisitionCost;
                        depreciationRemoved += disposal.AccumulatedDepreciation;
                    }
                }
                var closingCost = openingCost + additions - disposals;
                var closingAccumulated = openingAccumulated + depreciation - depreciationRemoved;
                return new AssetMovementRowDto(group.Key.CategoryId, group.Key.CategoryCode,
                    group.Key.CategoryName, openingCost, additions, disposals, closingCost,
                    openingAccumulated, depreciation, depreciationRemoved, closingAccumulated,
                    closingCost - closingAccumulated);
            }).OrderBy(x => x.CategoryCode).ToList();
        var totals = new AssetMovementTotalsDto(rows.Sum(x => x.OpeningCost), rows.Sum(x => x.Additions),
            rows.Sum(x => x.Disposals), rows.Sum(x => x.ClosingCost),
            rows.Sum(x => x.OpeningAccumulatedDepreciation), rows.Sum(x => x.Depreciation),
            rows.Sum(x => x.DepreciationRemoved), rows.Sum(x => x.ClosingAccumulatedDepreciation),
            rows.Sum(x => x.NetBookValue));
        return Results.Ok(new ApiResponse<object>(true, "Laporan mutasi aset tetap.",
            new AssetMovementReportDto(start, end, categoryId, rows, totals)));
    }

    private static async Task<IResult> DisposalsAsync(FinoraDbContext db, DateOnly? startDate, DateOnly? endDate,
        Guid? categoryId, CancellationToken ct)
    {
        var today = FixedAssetShared.Today;
        var start = startDate ?? new DateOnly(today.Year, 1, 1);
        var end = endDate ?? today;
        if (end < start) return Invalid("Tanggal akhir harus setelah atau sama dengan tanggal awal.");
        var query = db.FixedAssetDisposals.AsNoTracking()
            .Where(x => x.DisposalDate >= start && x.DisposalDate <= end);
        if (categoryId.HasValue) query = query.Where(x => x.Asset!.CategoryId == categoryId.Value);
        var rows = await query.OrderBy(x => x.DisposalDate).ThenBy(x => x.Asset!.AssetCode)
            .Include(x => x.Asset).ThenInclude(x => x!.Category)
            .Include(x => x.JournalEntry)
            .Include(x => x.ProceedsAccount)
            .Include(x => x.GainOnDisposalAccount)
            .Include(x => x.LossOnDisposalAccount)
            .AsSplitQuery()
            .ToListAsync(ct);
        var names = await CashBankPosting.LoadUserNamesAsync(db, rows.Select(x => x.DisposedBy).ToList(), ct);
        var items = rows.Select(x => FixedAssetShared.MapDisposal(x, x.Asset!,
            CashBankPosting.NameOf(names, x.DisposedBy))).ToList();
        return Results.Ok(new ApiResponse<object>(true, "Laporan disposal aset.",
            new AssetDisposalReportDto(start, end, categoryId, items, items.Count,
                items.Sum(x => x.Proceeds), items.Sum(x => x.GainLoss))));
    }
}
