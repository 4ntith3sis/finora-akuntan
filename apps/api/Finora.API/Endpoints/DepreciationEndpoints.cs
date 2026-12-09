using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Penyusutan aset tetap (Phase 9): daftar jadwal, generate deterministik, posting tunggal,
/// dan posting batch. Setiap posting membuat satu jurnal Posted yang seimbang (Debit beban
/// penyusutan / Credit akumulasi penyusutan) dan mengklaim baris jadwal secara optimistis
/// sehingga tidak mungkin ada jurnal penyusutan ganda untuk periode yang sama.
/// </summary>
public static class DepreciationEndpoints
{
    public static void MapDepreciationEndpoints(this WebApplication app)
    {
        var depreciation = app.MapGroup("/api/v1/fixed-assets/depreciation")
            .RequireAuthorization("Authenticated");
        depreciation.MapGet("", ListAsync);
        depreciation.MapPost("/post", BatchPostAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        depreciation.MapPost("/{id:guid}/post", PostAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        depreciation.MapPost("/generate/{assetId:guid}", GenerateAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static IResult Conflict(string message) =>
        Results.Conflict(new ApiResponse<object>(false, message, null));

    private static async Task<IResult> ListAsync(FinoraDbContext db, int? year, int? month, Guid? assetId,
        Guid? categoryId, DepreciationScheduleStatus? status, CancellationToken ct)
    {
        if (month is < 1 or > 12) return Invalid("Bulan harus antara 1 dan 12.");
        var query = db.DepreciationSchedules.AsNoTracking();
        if (year.HasValue) query = query.Where(x => x.PeriodYear == year.Value);
        if (month.HasValue)
        {
            query = query.Where(x => x.PeriodMonth == month.Value);
            if (!year.HasValue)
            {
                var currentYear = FixedAssetShared.Today.Year;
                query = query.Where(x => x.PeriodYear == currentYear);
            }
        }
        if (assetId.HasValue) query = query.Where(x => x.AssetId == assetId.Value);
        if (categoryId.HasValue) query = query.Where(x => x.Asset!.CategoryId == categoryId.Value);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        var rows = await query
            .OrderBy(x => x.PeriodDate).ThenBy(x => x.Asset!.AssetCode)
            .Include(x => x.Asset).ThenInclude(x => x!.Category)
            .Include(x => x.JournalEntry)
            .AsSplitQuery()
            .ToListAsync(ct);
        var names = await CashBankPosting.LoadUserNamesAsync(db, rows.Select(x => x.PostedBy).ToList(), ct);
        var items = rows.Select(x => FixedAssetShared.MapSchedule(x, x.Asset!,
            CashBankPosting.NameOf(names, x.PostedBy))).ToList();
        return Results.Ok(new ApiResponse<object>(true, "Jadwal penyusutan.", new FixedAssetScheduleListDto(
            year, month, assetId, categoryId, status?.ToString(), items,
            items.Sum(x => x.DepreciationAmount),
            items.Count(x => x.Status == DepreciationScheduleStatus.Posted),
            items.Count(x => x.Status == DepreciationScheduleStatus.Unposted))));
    }

    private static async Task<IResult> GenerateAsync(Guid assetId, FinoraDbContext db, AuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await FixedAssetShared.AcquireAssetLockAsync(db, assetId, ct);
        var asset = await db.FixedAssets.AsNoTracking().Include(x => x.Category)
            .FirstOrDefaultAsync(x => x.Id == assetId, ct);
        if (asset is null) return Results.NotFound(new ApiResponse<object>(false, "Aset tetap tidak ditemukan.", null));
        if (asset.Status is FixedAssetStatus.Draft or FixedAssetStatus.Reversed or FixedAssetStatus.Disposed)
            return Conflict("Jadwal hanya dapat dibuat untuk aset aktif yang belum disposed.");
        if (asset.CapitalizationDate is null) return Conflict("Aset belum dikapitalisasi.");
        if (await db.DepreciationSchedules.AsNoTracking().AnyAsync(x => x.AssetId == assetId &&
                x.Status == DepreciationScheduleStatus.Posted, ct))
            return Conflict("Aset sudah memiliki penyusutan terposting; jadwal tidak dapat dibuat ulang.");
        var schedules = FixedAssetShared.BuildSchedules(asset);
        await db.DepreciationSchedules.Where(x => x.AssetId == assetId &&
            x.Status == DepreciationScheduleStatus.Unposted).ExecuteDeleteAsync(ct);
        if (schedules.Count > 0) db.DepreciationSchedules.AddRange(schedules);
        audit.Add(FixedAssetShared.CurrentUserId(context), "FixedAssetDepreciationGenerated", "FixedAsset",
            assetId.ToString(), $"Jadwal penyusutan {asset.AssetCode} dibuat ulang ({schedules.Count} periode).",
            context);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (FixedAssetShared.IsScheduleConflict(ex))
        {
            await transaction.RollbackAsync(ct);
            return Conflict("Jadwal penyusutan bentrok. Muat ulang dan coba lagi.");
        }
        return Results.Ok(new ApiResponse<object>(true, "Jadwal penyusutan dibuat.",
            new { assetId, assetCode = asset.AssetCode, count = schedules.Count }));
    }

    private static async Task<IResult> PostAsync(Guid id, FinoraDbContext db, AuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        var schedule = await db.DepreciationSchedules.AsNoTracking()
            .Include(x => x.Asset).ThenInclude(x => x!.Category)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (schedule is null)
            return Results.NotFound(new ApiResponse<object>(false, "Jadwal penyusutan tidak ditemukan.", null));
        if (schedule.Status != DepreciationScheduleStatus.Unposted)
            return Conflict("Jadwal penyusutan sudah pernah diposting.");
        var asset = schedule.Asset!;
        if (asset.Status != FixedAssetStatus.Active)
            return Conflict($"Aset berstatus {asset.Status}; penyusutan hanya dapat diposting untuk aset Active.");
        if (schedule.DepreciationAmount <= 0m) return Conflict("Nilai penyusutan harus lebih besar dari nol.");
        var period = await CashBankPosting.FindPeriodAsync(db, schedule.PeriodDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk tanggal penyusutan.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal tanggal penyusutan harus berstatus Open.");

        var userId = FixedAssetShared.CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await FixedAssetShared.AcquireAssetLockAsync(db, schedule.AssetId, ct);

        // Re-read under the asset lock so a concurrent disposal/reversal cannot leave a
        // newly posted schedule behind after this request has validated the asset.
        schedule = await db.DepreciationSchedules.AsNoTracking()
            .Include(x => x.Asset).ThenInclude(x => x!.Category)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (schedule is null)
            return Results.NotFound(new ApiResponse<object>(false, "Jadwal penyusutan tidak ditemukan.", null));
        if (schedule.Status != DepreciationScheduleStatus.Unposted)
            return Conflict("Jadwal penyusutan sudah pernah diposting.");
        asset = schedule.Asset!;
        if (asset.Status != FixedAssetStatus.Active)
            return Conflict($"Aset berstatus {asset.Status}; penyusutan hanya dapat diposting untuk aset Active.");
        if (schedule.DepreciationAmount <= 0m) return Conflict("Nilai penyusutan harus lebih besar dari nol.");
        period = await CashBankPosting.FindPeriodAsync(db, schedule.PeriodDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk tanggal penyusutan.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal tanggal penyusutan harus berstatus Open.");

        var journalNumber = JournalRules.FormatNumber(schedule.PeriodDate.Year,
            await CashBankPosting.AllocateJournalNumberAsync(db, schedule.PeriodDate.Year, now, ct));
        var journal = CashBankPosting.BuildPostedJournal(journalNumber, schedule.PeriodDate,
            $"Penyusutan {asset.AssetCode} {schedule.PeriodYear:D4}-{schedule.PeriodMonth:D2}",
            asset.AssetCode, period.Id, userId, now,
            [
                (asset.DepreciationExpenseAccountId, schedule.DepreciationAmount, 0m, (string?)"Beban penyusutan"),
                (asset.AccumulatedDepreciationAccountId, 0m, schedule.DepreciationAmount, "Akumulasi penyusutan")
            ]);
        db.JournalEntries.Add(journal);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (CashBankPosting.IsJournalNumberConflict(ex))
        {
            await transaction.RollbackAsync(ct);
            return Conflict("Nomor jurnal bentrok. Silakan coba lagi.");
        }
        var claimed = await db.DepreciationSchedules
            .Where(x => x.Id == id && x.Status == DepreciationScheduleStatus.Unposted)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, DepreciationScheduleStatus.Posted)
                .SetProperty(x => x.JournalEntryId, (Guid?)journal.Id)
                .SetProperty(x => x.PostedBy, userId)
                .SetProperty(x => x.PostedAt, (DateTimeOffset?)now)
                .SetProperty(x => x.UpdatedAt, now), ct);
        if (claimed == 0)
        {
            await transaction.RollbackAsync(ct);
            return Conflict("Jadwal penyusutan sudah diposting oleh proses lain. Muat ulang.");
        }
        var newStatus = await RefreshAssetStatusAsync(db, asset.Id, asset.AcquisitionCost, asset.ResidualValue,
            now, ct);
        audit.Add(userId, "FixedAssetDepreciationPosted", "DepreciationSchedule", id.ToString(),
            $"Penyusutan {asset.AssetCode} periode {schedule.PeriodYear:D4}-{schedule.PeriodMonth:D2} " +
            $"diposting melalui jurnal {journalNumber} ({FixedAssetShared.FormatMoney(schedule.DepreciationAmount)}).",
            context);
        audit.Add(userId, "JournalCreated", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} dibuat dari penyusutan aset {asset.AssetCode}.", context);
        audit.Add(userId, "JournalPosted", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} diposting dari penyusutan aset {asset.AssetCode}.", context);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Penyusutan diposting.",
            new DepreciationPostResultDto(schedule.Id, asset.Id, asset.AssetCode, asset.AssetName,
                schedule.PeriodYear, schedule.PeriodMonth, schedule.DepreciationAmount, journal.Id, journalNumber,
                newStatus, now)));
    }

    private static async Task<IResult> BatchPostAsync(DepreciationBatchPostRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        if (request.Year is < 1900 or > 9998) return Invalid("Tahun tidak valid.");
        if (request.Month is < 1 or > 12) return Invalid("Bulan harus antara 1 dan 12.");
        var requestedIds = request.ScheduleIds?.Distinct().ToList();
        if (requestedIds is { Count: 0 }) return Invalid("Daftar jadwal yang dipilih kosong.");
        var query = db.DepreciationSchedules.AsNoTracking()
            .Where(x => x.PeriodYear == request.Year && x.PeriodMonth == request.Month &&
                x.Status == DepreciationScheduleStatus.Unposted);
        if (requestedIds is not null) query = query.Where(x => requestedIds.Contains(x.Id));
        var schedules = await query.Include(x => x.Asset).ThenInclude(x => x!.Category)
            .OrderBy(x => x.Asset!.AssetCode).ToListAsync(ct);
        if (schedules.Count == 0) return Invalid("Tidak ada jadwal penyusutan Unposted untuk periode tersebut.");
        if (requestedIds is not null && schedules.Count != requestedIds.Count)
            return Invalid("Sebagian jadwal yang dipilih tidak ditemukan, bukan periode tersebut, atau sudah diposting.");
        foreach (var schedule in schedules)
        {
            if (schedule.Asset!.Status != FixedAssetStatus.Active)
                return Conflict($"Aset {schedule.Asset.AssetCode} berstatus {schedule.Asset.Status}; " +
                    "penyusutan hanya dapat diposting untuk aset Active.");
            if (schedule.DepreciationAmount <= 0m)
                return Conflict($"Jadwal {schedule.Asset.AssetCode} memiliki nilai penyusutan nol.");
            if (schedule.PeriodYear != request.Year || schedule.PeriodMonth != request.Month)
                return Conflict("Jadwal tidak sesuai periode batch.");
        }
        var periodDate = FixedAssetRules.PeriodEndDate(request.Year, request.Month);
        var period = await CashBankPosting.FindPeriodAsync(db, periodDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk periode penyusutan.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal penyusutan harus berstatus Open.");

        var userId = FixedAssetShared.CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await FixedAssetShared.AcquireAssetLocksAsync(db, schedules.Select(x => x.AssetId), ct);

        // Refresh the batch under the same per-asset locks used by disposal/reversal/generation.
        schedules = await query.Include(x => x.Asset).ThenInclude(x => x!.Category)
            .OrderBy(x => x.Asset!.AssetCode).ToListAsync(ct);
        if (schedules.Count == 0) return Invalid("Tidak ada jadwal penyusutan Unposted untuk periode tersebut.");
        if (requestedIds is not null && schedules.Count != requestedIds.Count)
            return Invalid("Sebagian jadwal yang dipilih tidak ditemukan, bukan periode tersebut, atau sudah diposting.");
        foreach (var schedule in schedules)
        {
            if (schedule.Asset!.Status != FixedAssetStatus.Active)
                return Conflict($"Aset {schedule.Asset.AssetCode} berstatus {schedule.Asset.Status}; " +
                    "penyusutan hanya dapat diposting untuk aset Active.");
            if (schedule.DepreciationAmount <= 0m)
                return Conflict($"Jadwal {schedule.Asset.AssetCode} memiliki nilai penyusutan nol.");
            if (schedule.PeriodYear != request.Year || schedule.PeriodMonth != request.Month)
                return Conflict("Jadwal tidak sesuai periode batch.");
        }
        period = await CashBankPosting.FindPeriodAsync(db, periodDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk periode penyusutan.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal penyusutan harus berstatus Open.");

        var journals = new List<(DepreciationSchedule Schedule, JournalEntry Journal)>();
        foreach (var schedule in schedules)
        {
            var asset = schedule.Asset!;
            var journalNumber = JournalRules.FormatNumber(request.Year,
                await CashBankPosting.AllocateJournalNumberAsync(db, request.Year, now, ct));
            var journal = CashBankPosting.BuildPostedJournal(journalNumber, schedule.PeriodDate,
                $"Penyusutan {asset.AssetCode} {request.Year:D4}-{request.Month:D2}", asset.AssetCode,
                period.Id, userId, now,
                [
                    (asset.DepreciationExpenseAccountId, schedule.DepreciationAmount, 0m,
                        (string?)"Beban penyusutan"),
                    (asset.AccumulatedDepreciationAccountId, 0m, schedule.DepreciationAmount,
                        "Akumulasi penyusutan")
                ]);
            db.JournalEntries.Add(journal);
            journals.Add((schedule, journal));
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (CashBankPosting.IsJournalNumberConflict(ex))
        {
            await transaction.RollbackAsync(ct);
            return Conflict("Nomor jurnal bentrok. Silakan coba lagi.");
        }

        foreach (var (schedule, journal) in journals)
        {
            var claimed = await db.DepreciationSchedules
                .Where(x => x.Id == schedule.Id && x.Status == DepreciationScheduleStatus.Unposted)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, DepreciationScheduleStatus.Posted)
                    .SetProperty(x => x.JournalEntryId, (Guid?)journal.Id)
                    .SetProperty(x => x.PostedBy, userId)
                    .SetProperty(x => x.PostedAt, (DateTimeOffset?)now)
                    .SetProperty(x => x.UpdatedAt, now), ct);
            if (claimed == 0)
            {
                await transaction.RollbackAsync(ct);
                return Conflict($"Jadwal {schedule.Asset!.AssetCode} sudah diposting oleh proses lain. Muat ulang.");
            }
        }
        var results = new List<DepreciationPostResultDto>(journals.Count);
        foreach (var assetGroup in journals.GroupBy(x => x.Schedule.Asset!))
        {
            var asset = assetGroup.Key;
            var status = await RefreshAssetStatusAsync(db, asset.Id, asset.AcquisitionCost,
                asset.ResidualValue, now, ct);
            foreach (var (schedule, journal) in assetGroup)
                results.Add(new DepreciationPostResultDto(schedule.Id, asset.Id, asset.AssetCode, asset.AssetName,
                    schedule.PeriodYear, schedule.PeriodMonth, schedule.DepreciationAmount, journal.Id,
                    journal.JournalNumber, status, now));
        }
        foreach (var (schedule, journal) in journals)
        {
            audit.Add(userId, "FixedAssetDepreciationPosted", "DepreciationSchedule", schedule.Id.ToString(),
                $"Penyusutan {schedule.Asset!.AssetCode} periode {request.Year:D4}-{request.Month:D2} " +
                $"diposting melalui jurnal {journal.JournalNumber}.",
                context);
            audit.Add(userId, "JournalCreated", "JournalEntry", journal.Id.ToString(),
                $"Jurnal {journal.JournalNumber} dibuat dari penyusutan aset {schedule.Asset.AssetCode}.",
                context);
            audit.Add(userId, "JournalPosted", "JournalEntry", journal.Id.ToString(),
                $"Jurnal {journal.JournalNumber} diposting dari penyusutan aset {schedule.Asset.AssetCode}.",
                context);
        }
        audit.Add(userId, "FixedAssetDepreciationBatchPosted", "DepreciationSchedule", null,
            $"Batch penyusutan {request.Year:D4}-{request.Month:D2} diposting untuk {journals.Count} jadwal.",
            context);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Batch penyusutan diposting.",
            new DepreciationBatchPostResultDto(request.Year, request.Month,
                results.OrderBy(x => x.AssetCode).ToList(), results.Sum(x => x.DepreciationAmount))));
    }

    private static async Task<FixedAssetStatus> RefreshAssetStatusAsync(FinoraDbContext db, Guid assetId,
        decimal acquisitionCost, decimal residualValue, DateTimeOffset now, CancellationToken ct)
    {
        var accumulated = await db.DepreciationSchedules.AsNoTracking()
            .Where(x => x.AssetId == assetId && x.Status == DepreciationScheduleStatus.Posted)
            .SumAsync(x => (decimal?)x.DepreciationAmount, ct) ?? 0m;
        var status = await db.FixedAssets.AsNoTracking().Where(x => x.Id == assetId)
            .Select(x => x.Status).SingleAsync(ct);
        if (status == FixedAssetStatus.Active &&
            FixedAssetRules.IsFullyDepreciated(acquisitionCost, residualValue, accumulated))
        {
            await db.FixedAssets.Where(x => x.Id == assetId && x.Status == FixedAssetStatus.Active)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, FixedAssetStatus.FullyDepreciated)
                    .SetProperty(x => x.UpdatedAt, now), ct);
            return FixedAssetStatus.FullyDepreciated;
        }
        return status;
    }
}
