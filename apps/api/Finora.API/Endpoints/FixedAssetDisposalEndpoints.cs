using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Pelepasan aset tetap (Phase 9). Satu jurnal disposal mencatat proceeds, akumulasi
/// penyusutan, nilai buku, serta gain/loss. Proceeds dicatat pada akun yang dipilih eksplisit
/// dan tidak memicu transaksi kas/bank Phase 6 kedua, sehingga tidak ada double accounting.
/// </summary>
public static class FixedAssetDisposalEndpoints
{
    public static void MapFixedAssetDisposalEndpoints(this WebApplication app)
    {
        var assets = app.MapGroup("/api/v1/fixed-assets").RequireAuthorization("Authenticated");
        assets.MapGet("/disposals", ListAsync);
        assets.MapGet("/disposals/{id:guid}", GetAsync);
        assets.MapPost("/{id:guid}/dispose", DisposeAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static IResult NotFoundResult() =>
        Results.NotFound(new ApiResponse<object>(false, "Disposal aset tidak ditemukan.", null));

    private static IResult Conflict(string message) =>
        Results.Conflict(new ApiResponse<object>(false, message, null));

    private static async Task<IResult> ListAsync(FinoraDbContext db, string? search, Guid? categoryId,
        AssetDisposalType? disposalType, DateOnly? startDate, DateOnly? endDate, int page = 1,
        int pageSize = 20, CancellationToken ct = default)
    {
        if (startDate.HasValue && endDate.HasValue && endDate < startDate)
            return Invalid("Tanggal akhir harus setelah atau sama dengan tanggal awal.");
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.FixedAssetDisposals.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.Asset!.AssetCode.Contains(term) || x.Asset.AssetName.Contains(term) ||
                x.Asset.Category!.CategoryName.Contains(term));
        }
        if (categoryId.HasValue) query = query.Where(x => x.Asset!.CategoryId == categoryId.Value);
        if (disposalType.HasValue) query = query.Where(x => x.DisposalType == disposalType.Value);
        if (startDate.HasValue) query = query.Where(x => x.DisposalDate >= startDate.Value);
        if (endDate.HasValue) query = query.Where(x => x.DisposalDate <= endDate.Value);
        var total = await query.CountAsync(ct);
        var totalProceeds = await query.SumAsync(x => (decimal?)x.Proceeds, ct) ?? 0m;
        var totalGainLoss = await query.SumAsync(x => (decimal?)x.GainLoss, ct) ?? 0m;
        var rows = await query
            .OrderByDescending(x => x.DisposalDate).ThenByDescending(x => x.Asset!.AssetCode)
            .Skip((page - 1) * pageSize).Take(pageSize)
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
        return Results.Ok(new ApiResponse<object>(true, "Daftar disposal aset.",
            new FixedAssetDisposalListDto(items, total, page, pageSize, totalProceeds, totalGainLoss)));
    }

    private static async Task<IResult> GetAsync(Guid id, FinoraDbContext db, CancellationToken ct)
    {
        var row = await LoadAsync(db, id, ct);
        if (row is null) return NotFoundResult();
        var names = await CashBankPosting.LoadUserNamesAsync(db, [row.DisposedBy], ct);
        return Results.Ok(new ApiResponse<object>(true, "Detail disposal aset.",
            FixedAssetShared.MapDisposal(row, row.Asset!, CashBankPosting.NameOf(names, row.DisposedBy))));
    }

    private static async Task<IResult> DisposeAsync(Guid id, FixedAssetDisposalRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        if (request.DisposalDate == default) return Invalid("Tanggal pelepasan wajib diisi.");
        var proceedsIssue = FixedAssetRules.ValidateDisposal(request.Proceeds);
        if (proceedsIssue is not null) return Invalid(proceedsIssue);
        var reasonIssue = FixedAssetShared.ValidateText(request.Reason, "Alasan pelepasan", 500, false);
        if (reasonIssue is not null) return Invalid(reasonIssue);
        if (request.DisposalType != AssetDisposalType.Sale && request.Proceeds != 0m)
            return Invalid("Proceeds hanya boleh diisi untuk tipe Sale. Write-off/Retirement tidak memiliki proceeds.");
        if (request.Proceeds > 0m && request.ProceedsAccountId is null)
            return Invalid("Akun proceeds wajib dipilih bila nilai pelepasan lebih besar dari nol.");

        var userId = FixedAssetShared.CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await FixedAssetShared.AcquireAssetLockAsync(db, id, ct);

        var asset = await db.FixedAssets.AsNoTracking()
            .Include(x => x.Category)
            .Include(x => x.AssetAccount)
            .Include(x => x.AccumulatedDepreciationAccount)
            .Include(x => x.GainOnDisposalAccount)
            .Include(x => x.LossOnDisposalAccount)
            .Include(x => x.Disposal)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (asset is null) return Results.NotFound(new ApiResponse<object>(false, "Aset tetap tidak ditemukan.", null));
        if (asset.Status is not (FixedAssetStatus.Active or FixedAssetStatus.FullyDepreciated))
            return Conflict($"Aset berstatus {asset.Status} dan tidak dapat dilepas.");
        if (asset.Disposal is not null) return Conflict("Aset sudah pernah dilepas.");
        if (asset.CapitalizationDate is DateOnly capitalizationDate && request.DisposalDate < capitalizationDate)
            return Invalid("Tanggal pelepasan tidak boleh sebelum tanggal kapitalisasi.");

        var proceedsAccount = request.ProceedsAccountId;
        if (proceedsAccount is Guid proceedsAccountId)
        {
            var accountIssue = await FixedAssetShared.ValidateAccountAsync(db, proceedsAccountId,
                "Akun proceeds", ct, AccountType.Asset);
            if (accountIssue is not null) return Invalid(accountIssue);
        }
        var gainAccount = request.GainOnDisposalAccountId ?? asset.GainOnDisposalAccountId;
        var lossAccount = request.LossOnDisposalAccountId ?? asset.LossOnDisposalAccountId;
        if (gainAccount is Guid gainId)
        {
            var issue = await FixedAssetShared.ValidateAccountAsync(db, gainId, "Akun gain pelepasan", ct,
                AccountType.Revenue);
            if (issue is not null) return Invalid(issue);
        }
        if (lossAccount is Guid lossId)
        {
            var issue = await FixedAssetShared.ValidateAccountAsync(db, lossId, "Akun loss pelepasan", ct,
                AccountType.Expense);
            if (issue is not null) return Invalid(issue);
        }

        var accumulated = await db.DepreciationSchedules.AsNoTracking()
            .Where(x => x.AssetId == id && x.Status == DepreciationScheduleStatus.Posted)
            .SumAsync(x => (decimal?)x.DepreciationAmount, ct) ?? 0m;
        var depreciable = FixedAssetRules.DepreciableAmount(asset.AcquisitionCost, asset.ResidualValue);
        if (accumulated > depreciable)
            return Conflict("Akumulasi penyusutan melebihi jumlah tersusutkan. Periksa integritas data sebelum disposal.");
        var netBookValue = FixedAssetRules.NetBookValue(asset.AcquisitionCost, accumulated);
        if (netBookValue < asset.ResidualValue)
            return Conflict("Nilai buku berada di bawah nilai residu. Periksa integritas data sebelum disposal.");
        var gainLoss = FixedAssetRules.GainLoss(request.Proceeds, netBookValue);
        if (gainLoss > 0m && gainAccount is null)
            return Invalid("Akun gain pelepasan wajib dipilih karena disposal menghasilkan gain.");
        if (gainLoss < 0m && lossAccount is null)
            return Invalid("Akun loss pelepasan wajib dipilih karena disposal menghasilkan loss.");

        var monthStart = new DateOnly(request.DisposalDate.Year, request.DisposalDate.Month, 1);
        var disposalMonthEnd = FixedAssetRules.PeriodEndDate(request.DisposalDate.Year, request.DisposalDate.Month);
        var unpostedBefore = await db.DepreciationSchedules.AsNoTracking()
            .Where(x => x.AssetId == id && x.Status == DepreciationScheduleStatus.Unposted &&
                x.PeriodDate < monthStart)
            .OrderBy(x => x.PeriodDate).FirstOrDefaultAsync(ct);
        if (unpostedBefore is not null)
            return Conflict($"Penyusutan periode {unpostedBefore.PeriodYear:D4}-{unpostedBefore.PeriodMonth:D2} " +
                "belum diposting. Posting penyusutan tersebut sebelum disposal.");
        var postedAfter = await db.DepreciationSchedules.AsNoTracking()
            .Where(x => x.AssetId == id && x.Status == DepreciationScheduleStatus.Posted &&
                x.PeriodDate > disposalMonthEnd)
            .OrderByDescending(x => x.PeriodDate).FirstOrDefaultAsync(ct);
        if (postedAfter is not null)
            return Conflict($"Ada penyusutan terposting setelah bulan disposal ({postedAfter.PeriodYear:D4}-" +
                $"{postedAfter.PeriodMonth:D2}). Periksa jadwal aset sebelum disposal.");

        var period = await CashBankPosting.FindPeriodAsync(db, request.DisposalDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk tanggal pelepasan.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal tanggal pelepasan harus berstatus Open.");

        var lines = new List<(Guid AccountId, decimal Debit, decimal Credit, string? Description)>();
        if (request.Proceeds > 0m)
            lines.Add((proceedsAccount!.Value, request.Proceeds, 0m, "Proceeds pelepasan"));
        if (accumulated > 0m)
            lines.Add((asset.AccumulatedDepreciationAccountId, accumulated, 0m, "Akumulasi penyusutan"));
        if (gainLoss < 0m)
            lines.Add((lossAccount!.Value, -gainLoss, 0m, "Loss pelepasan"));
        lines.Add((asset.AssetAccountId, 0m, asset.AcquisitionCost, "Nilai perolehan aset"));
        if (gainLoss > 0m)
            lines.Add((gainAccount!.Value, 0m, gainLoss, "Gain pelepasan"));

        var journalNumber = JournalRules.FormatNumber(request.DisposalDate.Year,
            await CashBankPosting.AllocateJournalNumberAsync(db, request.DisposalDate.Year, now, ct));
        var journal = CashBankPosting.BuildPostedJournal(journalNumber, request.DisposalDate,
            $"Pelepasan aset {asset.AssetCode} - {asset.AssetName}", asset.AssetCode, period.Id, userId, now,
            lines);
        var disposal = new FixedAssetDisposal
        {
            Id = Guid.NewGuid(),
            AssetId = asset.Id,
            DisposalDate = request.DisposalDate,
            DisposalType = request.DisposalType,
            Proceeds = request.Proceeds,
            AccumulatedDepreciation = accumulated,
            NetBookValue = netBookValue,
            GainLoss = gainLoss,
            ProceedsAccountId = proceedsAccount,
            GainOnDisposalAccountId = gainAccount,
            LossOnDisposalAccountId = lossAccount,
            JournalEntryId = journal.Id,
            Reason = FixedAssetShared.NormalizeOptional(request.Reason, 500),
            DisposedBy = userId,
            DisposedAt = now
        };
        db.JournalEntries.Add(journal);
        db.FixedAssetDisposals.Add(disposal);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (CashBankPosting.IsJournalNumberConflict(ex))
        {
            await transaction.RollbackAsync(ct);
            return Conflict("Nomor jurnal bentrok. Silakan coba lagi.");
        }
        catch (DbUpdateException ex) when (FixedAssetShared.IsDisposalConflict(ex))
        {
            await transaction.RollbackAsync(ct);
            return Conflict("Aset sudah memiliki disposal. Muat ulang dan coba lagi.");
        }

        var claimed = await db.FixedAssets
            .Where(x => x.Id == id && x.UpdatedAt == asset.UpdatedAt &&
                (x.Status == FixedAssetStatus.Active || x.Status == FixedAssetStatus.FullyDepreciated))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, FixedAssetStatus.Disposed)
                .SetProperty(x => x.UpdatedAt, now), ct);
        if (claimed == 0)
        {
            await transaction.RollbackAsync(ct);
            return Conflict("Aset berubah atau sudah dilepas oleh proses lain. Muat ulang dan coba lagi.");
        }
        await db.DepreciationSchedules.Where(x => x.AssetId == id &&
            x.Status == DepreciationScheduleStatus.Unposted).ExecuteDeleteAsync(ct);
        audit.Add(userId, "FixedAssetDisposed", "FixedAsset", id.ToString(),
            $"Aset {asset.AssetCode} dilepas pada {request.DisposalDate:yyyy-MM-dd} melalui jurnal " +
            $"{journalNumber} (proceeds {FixedAssetShared.FormatMoney(request.Proceeds)}, " +
            $"gain/loss {FixedAssetShared.FormatMoney(gainLoss)}).", context);
        audit.Add(userId, "FixedAssetDisposalCreated", "FixedAssetDisposal", disposal.Id.ToString(),
            $"Disposal aset {asset.AssetCode} dicatat (NBV {FixedAssetShared.FormatMoney(netBookValue)}).", context);
        audit.Add(userId, "JournalCreated", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} dibuat dari pelepasan aset {asset.AssetCode}.", context);
        audit.Add(userId, "JournalPosted", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} diposting dari pelepasan aset {asset.AssetCode}.", context);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        var saved = await LoadAsync(db, disposal.Id, ct);
        var names = await CashBankPosting.LoadUserNamesAsync(db, [userId], ct);
        return Results.Created($"/api/v1/fixed-assets/disposals/{disposal.Id}",
            new ApiResponse<object>(true, "Aset tetap dilepas.",
                FixedAssetShared.MapDisposal(saved!, saved!.Asset!, CashBankPosting.NameOf(names, userId))));
    }

    private static async Task<FixedAssetDisposal?> LoadAsync(FinoraDbContext db, Guid id, CancellationToken ct) =>
        await db.FixedAssetDisposals.AsNoTracking()
            .Include(x => x.Asset).ThenInclude(x => x!.Category)
            .Include(x => x.JournalEntry)
            .Include(x => x.ProceedsAccount)
            .Include(x => x.GainOnDisposalAccount)
            .Include(x => x.LossOnDisposalAccount)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, ct);
}
