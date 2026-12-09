using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Register aset tetap (Phase 9): Draft → kapitalisasi → penyusutan → disposal/reversal.
/// Aset sumber faktur pembelian memakai jurnal faktur yang sudah Posted dan tidak membuat
/// jurnal pembelian kedua. Kapitalisasi manual membuat satu jurnal debit aset / credit akun
/// lawan yang dipilih eksplisit. Semua transisi status diklaim secara optimistis di dalam
/// transaksi database agar kapitalisasi ganda tidak mungkin terjadi.
/// </summary>
public static class FixedAssetEndpoints
{
    public static void MapFixedAssetEndpoints(this WebApplication app)
    {
        var assets = app.MapGroup("/api/v1/fixed-assets").RequireAuthorization("Authenticated");
        assets.MapGet("", ListAsync);
        assets.MapGet("/dashboard", DashboardAsync);
        assets.MapGet("/purchase-lines", PurchaseLinesAsync);
        assets.MapGet("/{id:guid}", GetAsync);
        assets.MapPost("", CreateAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        assets.MapPut("/{id:guid}", UpdateAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        assets.MapPost("/{id:guid}/capitalize", CapitalizeAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        assets.MapPost("/{id:guid}/reverse", ReverseAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static IResult NotFoundResult() =>
        Results.NotFound(new ApiResponse<object>(false, "Aset tetap tidak ditemukan.", null));

    private static IResult Conflict(string message) =>
        Results.Conflict(new ApiResponse<object>(false, message, null));

    // ---------- Daftar & dashboard ----------

    private static async Task<IResult> ListAsync(FinoraDbContext db, string? search, Guid? categoryId,
        FixedAssetStatus? status, FixedAssetSourceType? sourceType, DateOnly? acquisitionStart,
        DateOnly? acquisitionEnd, DateOnly? capitalizationStart, DateOnly? capitalizationEnd,
        int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.FixedAssets.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.AssetCode.Contains(term) || x.AssetName.Contains(term) ||
                (x.Location != null && x.Location.Contains(term)) ||
                (x.SerialNumber != null && x.SerialNumber.Contains(term)) ||
                (x.SupplierReference != null && x.SupplierReference.Contains(term)) ||
                (x.PurchaseInvoice != null && x.PurchaseInvoice.InvoiceNumber.Contains(term)) ||
                x.Category!.CategoryName.Contains(term));
        }
        if (categoryId.HasValue) query = query.Where(x => x.CategoryId == categoryId.Value);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        if (sourceType.HasValue) query = query.Where(x => x.SourceType == sourceType.Value);
        if (acquisitionStart.HasValue) query = query.Where(x => x.AcquisitionDate >= acquisitionStart.Value);
        if (acquisitionEnd.HasValue) query = query.Where(x => x.AcquisitionDate <= acquisitionEnd.Value);
        if (capitalizationStart.HasValue)
            query = query.Where(x => x.CapitalizationDate >= capitalizationStart.Value);
        if (capitalizationEnd.HasValue)
            query = query.Where(x => x.CapitalizationDate <= capitalizationEnd.Value);

        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(x => x.AcquisitionDate).ThenByDescending(x => x.AssetCode)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Include(x => x.Category)
            .Include(x => x.PurchaseInvoice)
            .Include(x => x.CapitalizationJournal)
            .Include(x => x.Disposal)
            .AsSplitQuery()
            .ToListAsync(ct);
        var accumulated = await FixedAssetShared.LoadAccumulatedAsync(db, rows.Select(x => x.Id).ToList(), null, ct);
        var items = rows.Select(x => FixedAssetShared.MapListItem(x, accumulated.GetValueOrDefault(x.Id))).ToList();

        var totalCost = await query.SumAsync(x => (decimal?)x.AcquisitionCost, ct) ?? 0m;
        var filteredIds = query.Select(x => x.Id);
        var totalAccumulated = await db.DepreciationSchedules.AsNoTracking()
            .Where(s => s.Status == DepreciationScheduleStatus.Posted && filteredIds.Contains(s.AssetId))
            .SumAsync(s => (decimal?)s.DepreciationAmount, ct) ?? 0m;
        return Results.Ok(new ApiResponse<object>(true, "Daftar aset tetap.", new FixedAssetListDto(items, total,
            page, pageSize, totalCost, totalAccumulated, totalCost - totalAccumulated)));
    }

    private static async Task<IResult> DashboardAsync(FinoraDbContext db, CancellationToken ct)
    {
        var today = FixedAssetShared.Today;
        var assets = await db.FixedAssets.AsNoTracking()
            .Where(x => x.Status != FixedAssetStatus.Reversed)
            .Include(x => x.Category)
            .Include(x => x.PurchaseInvoice)
            .Include(x => x.CapitalizationJournal)
            .Include(x => x.Disposal)
            .AsSplitQuery()
            .ToListAsync(ct);
        var accumulated = await FixedAssetShared.LoadAccumulatedAsync(db, assets.Select(x => x.Id).ToList(), null, ct);
        var capitalized = assets.Where(x => x.CapitalizationDate != null).ToList();
        var byCategory = capitalized.GroupBy(x => new { x.CategoryId, x.Category!.CategoryCode, x.Category.CategoryName })
            .Select(group =>
            {
                var cost = group.Sum(x => x.AcquisitionCost);
                var accum = group.Sum(x => accumulated.GetValueOrDefault(x.Id));
                return new FixedAssetCategorySummaryDto(group.Key.CategoryId, group.Key.CategoryCode,
                    group.Key.CategoryName, group.Count(), cost, accum, cost - accum);
            }).OrderBy(x => x.CategoryCode).ToList();
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var monthEnd = FixedAssetRules.PeriodEndDate(today.Year, today.Month);
        var currentMonthDepreciation = await db.DepreciationSchedules.AsNoTracking()
            .Where(x => x.Status == DepreciationScheduleStatus.Posted &&
                x.PeriodDate >= monthStart && x.PeriodDate <= monthEnd)
            .SumAsync(x => (decimal?)x.DepreciationAmount, ct) ?? 0m;
        var pending = await db.DepreciationSchedules.AsNoTracking()
            .Where(x => x.Status == DepreciationScheduleStatus.Unposted).ToListAsync(ct);
        var reversedCount = await db.FixedAssets.AsNoTracking()
            .CountAsync(x => x.Status == FixedAssetStatus.Reversed, ct);
        var totalCost = capitalized.Sum(x => x.AcquisitionCost);
        var totalAccumulated = capitalized.Sum(x => accumulated.GetValueOrDefault(x.Id));
        return Results.Ok(new ApiResponse<object>(true, "Dashboard aset tetap.", new FixedAssetDashboardDto(
            assets.Count,
            assets.Count(x => x.Status == FixedAssetStatus.Draft),
            assets.Count(x => x.Status == FixedAssetStatus.Active),
            assets.Count(x => x.Status == FixedAssetStatus.FullyDepreciated),
            assets.Count(x => x.Status == FixedAssetStatus.Disposed),
            reversedCount, totalCost, totalAccumulated, totalCost - totalAccumulated, today.Year, today.Month,
            currentMonthDepreciation, pending.Count,
            pending.Count(x => x.PeriodYear == today.Year && x.PeriodMonth == today.Month),
            byCategory,
            assets.OrderByDescending(x => x.CreatedAt).Take(8)
                .Select(x => FixedAssetShared.MapListItem(x, accumulated.GetValueOrDefault(x.Id))).ToList())));
    }

    // ---------- Detail ----------

    private static async Task<IResult> GetAsync(Guid id, FinoraDbContext db, CancellationToken ct)
    {
        var asset = await LoadAssetAsync(db, id, ct);
        if (asset is null) return NotFoundResult();
        var dto = await MapDetailAsync(db, asset, ct);
        return Results.Ok(new ApiResponse<object>(true, "Detail aset tetap.", dto));
    }

    // ---------- Create & update Draft ----------

    private static async Task<IResult> CreateAsync(FixedAssetCreateRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var nameIssue = FixedAssetShared.ValidateText(request.AssetName, "Nama aset", 200, true);
        if (nameIssue is not null) return Invalid(nameIssue);
        var textIssue = FixedAssetShared.ValidateText(request.Description, "Deskripsi", 1000, false)
            ?? FixedAssetShared.ValidateText(request.Location, "Lokasi", 200, false)
            ?? FixedAssetShared.ValidateText(request.SerialNumber, "Nomor seri", 100, false)
            ?? FixedAssetShared.ValidateText(request.SupplierReference, "Referensi pemasok", 100, false);
        if (textIssue is not null) return Invalid(textIssue);
        if (request.AcquisitionDate == default) return Invalid("Tanggal perolehan wajib diisi.");
        var acquisitionIssue = FixedAssetRules.ValidateAcquisition(request.AcquisitionCost,
            request.ResidualValue, request.UsefulLifeMonths);
        if (acquisitionIssue is not null) return Invalid(acquisitionIssue);
        if (request.DepreciationMethod != DepreciationMethod.StraightLine)
            return Invalid("Metode penyusutan yang didukung Phase 9 hanya Straight Line.");

        var category = await db.FixedAssetCategories.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == request.CategoryId, ct);
        if (category is null) return Invalid("Kategori aset tidak ditemukan.");
        if (!category.IsActive) return Invalid("Kategori aset nonaktif. Aktifkan kembali sebelum membuat aset baru.");

        var assetAccountId = request.AssetAccountId ?? category.AssetAccountId;
        var accumulatedAccountId = request.AccumulatedDepreciationAccountId ??
            category.AccumulatedDepreciationAccountId;
        var expenseAccountId = request.DepreciationExpenseAccountId ?? category.DepreciationExpenseAccountId;
        var gainAccountId = request.GainOnDisposalAccountId ?? category.GainOnDisposalAccountId;
        var lossAccountId = request.LossOnDisposalAccountId ?? category.LossOnDisposalAccountId;
        var accountIssue = await FixedAssetShared.ValidateCategoryAccountsAsync(db, assetAccountId,
            accumulatedAccountId, expenseAccountId, gainAccountId, lossAccountId, ct);
        if (accountIssue is not null) return Invalid(accountIssue);

        PurchaseInvoiceLine? sourceLine = null;
        PurchaseInvoice? sourceInvoice = null;
        if (request.SourceType == FixedAssetSourceType.PurchaseInvoice)
        {
            if (request.PurchaseInvoiceLineId is not Guid lineId)
                return Invalid("Baris faktur pembelian wajib dipilih untuk aset dari pembelian.");
            sourceLine = await db.PurchaseInvoiceLines.AsNoTracking()
                .Include(x => x.PurchaseInvoice).ThenInclude(x => x!.Supplier)
                .Include(x => x.Account)
                .FirstOrDefaultAsync(x => x.Id == lineId, ct);
            if (sourceLine?.PurchaseInvoice is null) return Invalid("Baris faktur pembelian tidak ditemukan.");
            sourceInvoice = sourceLine.PurchaseInvoice;
            if (sourceInvoice.Status != InvoiceStatus.Posted || sourceInvoice.JournalEntryId is null)
                return Invalid("Hanya faktur pembelian Posted yang dapat menjadi sumber aset tetap.");
            if (sourceLine.Account is null || sourceLine.Account.AccountType != AccountType.Asset)
                return Invalid("Baris faktur pembelian harus memakai akun Aset untuk menjadi aset tetap.");
            if (sourceLine.AccountId != assetAccountId)
                return Invalid("Akun aset harus sama dengan akun baris faktur pembelian.");
            if (request.CapitalizationCounterpartAccountId is not null)
                return Invalid("Akun lawan manual hanya boleh diisi untuk aset sumber Manual.");
            var net = await LineNetAmountAsync(db, sourceInvoice.Id, sourceLine.Id, ct);
            if (net is null) return Invalid("Nilai bersih baris faktur pembelian tidak ditemukan.");
            var used = await CapitalizedLineAmountAsync(db, sourceLine.Id, ct);
            if (request.AcquisitionCost > net.Value - used)
                return Invalid($"Harga perolehan melebihi sisa nilai baris faktur ({FixedAssetShared.FormatMoney(net.Value - used)}).");
        }
        else
        {
            if (request.PurchaseInvoiceLineId is not null)
                return Invalid("Baris faktur pembelian hanya boleh diisi untuk sumber Purchase Invoice.");
        }
        if (request.SourceType == FixedAssetSourceType.Manual &&
            request.CapitalizationCounterpartAccountId is Guid counterpartId)
        {
            var counterpartIssue = await FixedAssetShared.ValidateCounterpartAccountAsync(db, counterpartId,
                assetAccountId, accumulatedAccountId, ct);
            if (counterpartIssue is not null) return Invalid(counterpartIssue);
        }

        var userId = FixedAssetShared.CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var sequence = await CashBankPosting.AllocateTransactionNumberAsync(db, FixedAssetRules.AssetPrefix,
            request.AcquisitionDate.Year, now, ct);
        var asset = new FixedAsset
        {
            Id = Guid.NewGuid(),
            AssetCode = FixedAssetRules.FormatNumber(request.AcquisitionDate.Year, sequence),
            AssetName = request.AssetName.Trim(),
            CategoryId = category.Id,
            Description = FixedAssetShared.NormalizeOptional(request.Description, 1000),
            AcquisitionDate = request.AcquisitionDate,
            AcquisitionCost = request.AcquisitionCost,
            ResidualValue = request.ResidualValue,
            UsefulLifeMonths = request.UsefulLifeMonths,
            DepreciationMethod = DepreciationMethod.StraightLine,
            AssetAccountId = assetAccountId,
            AccumulatedDepreciationAccountId = accumulatedAccountId,
            DepreciationExpenseAccountId = expenseAccountId,
            GainOnDisposalAccountId = gainAccountId,
            LossOnDisposalAccountId = lossAccountId,
            Location = FixedAssetShared.NormalizeOptional(request.Location, 200),
            SerialNumber = FixedAssetShared.NormalizeOptional(request.SerialNumber, 100),
            SupplierReference = FixedAssetShared.NormalizeOptional(request.SupplierReference, 100) ??
                sourceInvoice?.SupplierInvoiceReference ?? sourceInvoice?.InvoiceNumber,
            SourceType = request.SourceType,
            PurchaseInvoiceId = sourceInvoice?.Id,
            PurchaseInvoiceLineId = sourceLine?.Id,
            CapitalizationCounterpartAccountId = request.SourceType == FixedAssetSourceType.Manual
                ? request.CapitalizationCounterpartAccountId
                : null,
            Status = FixedAssetStatus.Draft,
            CreatedBy = userId
        };
        db.FixedAssets.Add(asset);
        audit.Add(userId, "FixedAssetCreated", "FixedAsset", asset.Id.ToString(),
            $"Aset {asset.AssetCode} ({asset.AssetName}) dibuat sebagai Draft.", context);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (FixedAssetShared.MapAssetCodeConflict(ex) is string message)
        {
            return Conflict(message);
        }
        var saved = await LoadAssetAsync(db, asset.Id, ct);
        return Results.Created($"/api/v1/fixed-assets/{asset.Id}",
            new ApiResponse<object>(true, "Aset tetap dibuat sebagai Draft.", await MapDetailAsync(db, saved!, ct)));
    }

    private static async Task<IResult> UpdateAsync(Guid id, FixedAssetUpdateRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await FixedAssetShared.AcquireAssetLockAsync(db, id, ct);
        var asset = await db.FixedAssets
            .Include(x => x.Category)
            .Include(x => x.PurchaseInvoiceLine).ThenInclude(x => x!.Account)
            .Include(x => x.PurchaseInvoice)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (asset is null) return NotFoundResult();
        if (asset.Status != FixedAssetStatus.Draft) return Conflict("Hanya aset Draft yang dapat diubah.");
        var nameIssue = FixedAssetShared.ValidateText(request.AssetName, "Nama aset", 200, true);
        if (nameIssue is not null) return Invalid(nameIssue);
        var textIssue = FixedAssetShared.ValidateText(request.Description, "Deskripsi", 1000, false)
            ?? FixedAssetShared.ValidateText(request.Location, "Lokasi", 200, false)
            ?? FixedAssetShared.ValidateText(request.SerialNumber, "Nomor seri", 100, false)
            ?? FixedAssetShared.ValidateText(request.SupplierReference, "Referensi pemasok", 100, false);
        if (textIssue is not null) return Invalid(textIssue);
        if (request.AcquisitionDate == default) return Invalid("Tanggal perolehan wajib diisi.");
        var acquisitionIssue = FixedAssetRules.ValidateAcquisition(request.AcquisitionCost,
            request.ResidualValue, request.UsefulLifeMonths);
        if (acquisitionIssue is not null) return Invalid(acquisitionIssue);
        if (request.DepreciationMethod != DepreciationMethod.StraightLine)
            return Invalid("Metode penyusutan yang didukung Phase 9 hanya Straight Line.");
        var category = await db.FixedAssetCategories.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == request.CategoryId, ct);
        if (category is null) return Invalid("Kategori aset tidak ditemukan.");
        if (!category.IsActive) return Invalid("Kategori aset nonaktif. Aktifkan kembali sebelum mengubah aset.");

        var assetAccountId = request.AssetAccountId ?? (asset.SourceType == FixedAssetSourceType.PurchaseInvoice
            ? asset.AssetAccountId : category.AssetAccountId);
        var accumulatedAccountId = request.AccumulatedDepreciationAccountId ??
            category.AccumulatedDepreciationAccountId;
        var expenseAccountId = request.DepreciationExpenseAccountId ?? category.DepreciationExpenseAccountId;
        var gainAccountId = request.GainOnDisposalAccountId ?? category.GainOnDisposalAccountId;
        var lossAccountId = request.LossOnDisposalAccountId ?? category.LossOnDisposalAccountId;

        if (asset.SourceType == FixedAssetSourceType.PurchaseInvoice)
        {
            if (asset.PurchaseInvoice is null || asset.PurchaseInvoiceLine?.Account is null)
                return Conflict("Sumber faktur pembelian aset tidak lengkap.");
            if (asset.PurchaseInvoice.Status != InvoiceStatus.Posted)
                return Conflict("Faktur pembelian sumber tidak berstatus Posted.");
            if (asset.PurchaseInvoiceLine.Account.AccountType != AccountType.Asset)
                return Conflict("Akun baris faktur sumber bukan akun Aset.");
            if (assetAccountId != asset.PurchaseInvoiceLine.AccountId)
                return Invalid("Akun aset harus sama dengan akun baris faktur pembelian.");
            var net = await LineNetAmountAsync(db, asset.PurchaseInvoiceId!.Value,
                asset.PurchaseInvoiceLineId!.Value, ct);
            var used = await CapitalizedLineAmountAsync(db, asset.PurchaseInvoiceLineId.Value, ct);
            if (net is null) return Invalid("Nilai bersih baris faktur pembelian tidak ditemukan.");
            if (request.AcquisitionCost > net.Value - used)
                return Invalid($"Harga perolehan melebihi sisa nilai baris faktur ({FixedAssetShared.FormatMoney(net.Value - used)}).");
            if (request.CapitalizationCounterpartAccountId is not null)
                return Invalid("Akun lawan manual hanya boleh diisi untuk aset sumber Manual.");
        }
        else if (request.CapitalizationCounterpartAccountId is Guid counterpartId)
        {
            var counterpartIssue = await FixedAssetShared.ValidateCounterpartAccountAsync(db, counterpartId,
                assetAccountId, accumulatedAccountId, ct);
            if (counterpartIssue is not null) return Invalid(counterpartIssue);
        }

        var accountIssue = await FixedAssetShared.ValidateCategoryAccountsAsync(db, assetAccountId,
            accumulatedAccountId, expenseAccountId, gainAccountId, lossAccountId, ct);
        if (accountIssue is not null) return Invalid(accountIssue);

        asset.AssetName = request.AssetName.Trim();
        asset.CategoryId = category.Id;
        asset.Description = FixedAssetShared.NormalizeOptional(request.Description, 1000);
        asset.AcquisitionDate = request.AcquisitionDate;
        asset.AcquisitionCost = request.AcquisitionCost;
        asset.ResidualValue = request.ResidualValue;
        asset.UsefulLifeMonths = request.UsefulLifeMonths;
        asset.AssetAccountId = assetAccountId;
        asset.AccumulatedDepreciationAccountId = accumulatedAccountId;
        asset.DepreciationExpenseAccountId = expenseAccountId;
        asset.GainOnDisposalAccountId = gainAccountId;
        asset.LossOnDisposalAccountId = lossAccountId;
        asset.Location = FixedAssetShared.NormalizeOptional(request.Location, 200);
        asset.SerialNumber = FixedAssetShared.NormalizeOptional(request.SerialNumber, 100);
        asset.SupplierReference = FixedAssetShared.NormalizeOptional(request.SupplierReference, 100);
        if (asset.SourceType == FixedAssetSourceType.Manual)
            asset.CapitalizationCounterpartAccountId = request.CapitalizationCounterpartAccountId;
        if (asset.PurchaseInvoice is not null)
            asset.SupplierReference ??= asset.PurchaseInvoice.SupplierInvoiceReference ??
                asset.PurchaseInvoice.InvoiceNumber;
        audit.Add(FixedAssetShared.CurrentUserId(context), "FixedAssetUpdated", "FixedAsset", id.ToString(),
            $"Aset {asset.AssetCode} diperbarui sebagai Draft.", context);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var saved = await LoadAssetAsync(db, id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Aset tetap diperbarui.",
            await MapDetailAsync(db, saved!, ct)));
    }

    // ---------- Kapitalisasi ----------

    private static async Task<IResult> CapitalizeAsync(Guid id, FixedAssetCapitalizeRequest request,
        FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await FixedAssetShared.AcquireAssetLockAsync(db, id, ct);
        var asset = await LoadAssetAsync(db, id, ct);
        if (asset is null) return NotFoundResult();
        if (asset.Status != FixedAssetStatus.Draft) return Conflict("Hanya aset Draft yang dapat dikapitalisasi.");
        var capitalizationDate = request.CapitalizationDate ?? FixedAssetShared.Today;
        if (capitalizationDate < asset.AcquisitionDate)
            return Invalid("Tanggal kapitalisasi tidak boleh sebelum tanggal perolehan.");
        var acquisitionIssue = FixedAssetRules.ValidateAcquisition(asset.AcquisitionCost, asset.ResidualValue,
            asset.UsefulLifeMonths);
        if (acquisitionIssue is not null) return Invalid(acquisitionIssue);
        var accountIssue = await FixedAssetShared.ValidateCategoryAccountsAsync(db, asset.AssetAccountId,
            asset.AccumulatedDepreciationAccountId, asset.DepreciationExpenseAccountId,
            asset.GainOnDisposalAccountId, asset.LossOnDisposalAccountId, ct);
        if (accountIssue is not null) return Invalid(accountIssue);
        var period = await CashBankPosting.FindPeriodAsync(db, capitalizationDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk tanggal kapitalisasi.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal tanggal kapitalisasi harus berstatus Open.");

        var userId = FixedAssetShared.CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        var newStatus = FixedAssetRules.DepreciableAmount(asset.AcquisitionCost, asset.ResidualValue) == 0m
            ? FixedAssetStatus.FullyDepreciated
            : FixedAssetStatus.Active;
        asset.CapitalizationDate = capitalizationDate;

        if (asset.SourceType == FixedAssetSourceType.PurchaseInvoice)
        {
            if (asset.PurchaseInvoice is null || asset.PurchaseInvoiceLine is null)
                return Conflict("Sumber faktur pembelian aset tidak lengkap.");
            if (request.CounterpartAccountId is not null)
                return Invalid("Akun lawan manual hanya boleh diisi untuk aset sumber Manual.");
            var invoice = await db.PurchaseInvoices.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == asset.PurchaseInvoiceId, ct);
            if (invoice is null) return Conflict("Faktur pembelian sumber tidak ditemukan.");
            if (invoice.Status != InvoiceStatus.Posted || invoice.JournalEntryId is null)
                return Conflict("Faktur pembelian sumber harus Posted dan memiliki jurnal untuk kapitalisasi.");
            var line = await db.PurchaseInvoiceLines.AsNoTracking().Include(x => x.Account)
                .FirstOrDefaultAsync(x => x.Id == asset.PurchaseInvoiceLineId, ct);
            if (line?.Account is null || line.Account.AccountType != AccountType.Asset)
                return Conflict("Baris faktur pembelian sumber bukan akun Aset.");
            if (line.AccountId != asset.AssetAccountId)
                return Conflict("Akun aset tidak sama dengan akun baris faktur pembelian.");
            var net = await LineNetAmountAsync(db, invoice.Id, line.Id, ct);
            var used = await CapitalizedLineAmountAsync(db, line.Id, ct);
            if (net is null) return Conflict("Nilai bersih baris faktur pembelian tidak ditemukan.");
            if (asset.AcquisitionCost > net.Value - used)
                return Conflict($"Harga perolehan melebihi sisa nilai baris faktur ({FixedAssetShared.FormatMoney(net.Value - used)}).");

            var claimed = await db.FixedAssets
                .Where(x => x.Id == id && x.Status == FixedAssetStatus.Draft && x.UpdatedAt == asset.UpdatedAt)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.CapitalizationDate, (DateOnly?)capitalizationDate)
                    .SetProperty(x => x.CapitalizationJournalId, (Guid?)invoice.JournalEntryId)
                    .SetProperty(x => x.CapitalizationCounterpartAccountId, (Guid?)null)
                    .SetProperty(x => x.Status, newStatus)
                    .SetProperty(x => x.CapitalizedBy, userId)
                    .SetProperty(x => x.CapitalizedAt, (DateTimeOffset?)now)
                    .SetProperty(x => x.UpdatedAt, now), ct);
            if (claimed == 0)
            {
                await transaction.RollbackAsync(ct);
                return Conflict("Aset sudah berubah atau telah dikapitalisasi. Muat ulang dan coba lagi.");
            }
            var schedules = FixedAssetShared.BuildSchedules(asset);
            if (schedules.Count > 0) db.DepreciationSchedules.AddRange(schedules);
            audit.Add(userId, "FixedAssetCapitalized", "FixedAsset", id.ToString(),
                $"Aset {asset.AssetCode} dikapitalisasi dari faktur {invoice.InvoiceNumber} tanpa jurnal pembelian kedua " +
                $"pada {capitalizationDate:yyyy-MM-dd}.", context);
            audit.Add(userId, "FixedAssetDepreciationGenerated", "FixedAsset", id.ToString(),
                $"Jadwal penyusutan {asset.AssetCode} dibuat ({schedules.Count} periode).", context);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (FixedAssetShared.IsScheduleConflict(ex))
            {
                await transaction.RollbackAsync(ct);
                return Conflict("Jadwal penyusutan bentrok. Muat ulang dan coba lagi.");
            }
        }
        else
        {
            var counterpartId = request.CounterpartAccountId ?? asset.CapitalizationCounterpartAccountId;
            if (counterpartId is not Guid counterpart)
                return Invalid("Akun lawan kapitalisasi manual wajib dipilih eksplisit.");
            var counterpartIssue = await FixedAssetShared.ValidateCounterpartAccountAsync(db, counterpart,
                asset.AssetAccountId, asset.AccumulatedDepreciationAccountId, ct);
            if (counterpartIssue is not null) return Invalid(counterpartIssue);

            var journalNumber = JournalRules.FormatNumber(capitalizationDate.Year,
                await CashBankPosting.AllocateJournalNumberAsync(db, capitalizationDate.Year, now, ct));
            var journal = CashBankPosting.BuildPostedJournal(journalNumber, capitalizationDate,
                $"Kapitalisasi aset {asset.AssetCode} - {asset.AssetName}", asset.AssetCode, period.Id, userId, now,
                [
                    (asset.AssetAccountId, asset.AcquisitionCost, 0m, (string?)"Aset tetap"),
                    (counterpart, 0m, asset.AcquisitionCost, "Akun lawan kapitalisasi")
                ]);
            db.JournalEntries.Add(journal);
            // ExecuteUpdate berjalan sebagai SQL langsung, sehingga jurnal harus sudah ada lebih
            // dulu agar FK FixedAssets.CapitalizationJournalId tidak dilanggar.
            await db.SaveChangesAsync(ct);
            var claimed = await db.FixedAssets
                .Where(x => x.Id == id && x.Status == FixedAssetStatus.Draft && x.UpdatedAt == asset.UpdatedAt)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.CapitalizationDate, (DateOnly?)capitalizationDate)
                    .SetProperty(x => x.CapitalizationJournalId, (Guid?)journal.Id)
                    .SetProperty(x => x.CapitalizationCounterpartAccountId, (Guid?)counterpart)
                    .SetProperty(x => x.Status, newStatus)
                    .SetProperty(x => x.CapitalizedBy, userId)
                    .SetProperty(x => x.CapitalizedAt, (DateTimeOffset?)now)
                    .SetProperty(x => x.UpdatedAt, now), ct);
            if (claimed == 0)
            {
                await transaction.RollbackAsync(ct);
                return Conflict("Aset sudah berubah atau telah dikapitalisasi. Muat ulang dan coba lagi.");
            }
            var schedules = FixedAssetShared.BuildSchedules(asset);
            if (schedules.Count > 0) db.DepreciationSchedules.AddRange(schedules);
            audit.Add(userId, "FixedAssetCapitalized", "FixedAsset", id.ToString(),
                $"Aset {asset.AssetCode} dikapitalisasi manual melalui jurnal {journalNumber} " +
                $"pada {capitalizationDate:yyyy-MM-dd}.", context);
            audit.Add(userId, "FixedAssetDepreciationGenerated", "FixedAsset", id.ToString(),
                $"Jadwal penyusutan {asset.AssetCode} dibuat ({schedules.Count} periode).", context);
            audit.Add(userId, "JournalCreated", "JournalEntry", journal.Id.ToString(),
                $"Jurnal {journalNumber} dibuat dari kapitalisasi aset {asset.AssetCode}.", context);
            audit.Add(userId, "JournalPosted", "JournalEntry", journal.Id.ToString(),
                $"Jurnal {journalNumber} diposting dari kapitalisasi aset {asset.AssetCode}.", context);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (CashBankPosting.IsJournalNumberConflict(ex))
            {
                await transaction.RollbackAsync(ct);
                return Conflict("Nomor jurnal bentrok. Silakan coba lagi.");
            }
            catch (DbUpdateException ex) when (FixedAssetShared.IsScheduleConflict(ex))
            {
                await transaction.RollbackAsync(ct);
                return Conflict("Jadwal penyusutan bentrok. Muat ulang dan coba lagi.");
            }
        }

        await transaction.CommitAsync(ct);
        var saved = await LoadAssetAsync(db, id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Aset tetap dikapitalisasi.",
            await MapDetailAsync(db, saved!, ct)));
    }

    // ---------- Reversal kapitalisasi manual ----------

    private static async Task<IResult> ReverseAsync(Guid id, FixedAssetReverseRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await FixedAssetShared.AcquireAssetLockAsync(db, id, ct);
        var asset = await LoadAssetAsync(db, id, ct);
        if (asset is null) return NotFoundResult();
        if (asset.SourceType != FixedAssetSourceType.Manual)
            return Conflict("Aset dari faktur pembelian tidak dapat di-reverse melalui modul aset. " +
                "Faktur pembelian yang sudah memiliki aset juga tidak dapat di-reverse.");
        if (asset.Status is not (FixedAssetStatus.Active or FixedAssetStatus.FullyDepreciated))
            return Conflict("Hanya aset aktif atau fully depreciated yang dapat di-reverse.");
        if (asset.Disposal is not null) return Conflict("Aset sudah memiliki disposal dan tidak dapat di-reverse.");
        if (await db.DepreciationSchedules.AsNoTracking().AnyAsync(x => x.AssetId == id &&
                x.Status == DepreciationScheduleStatus.Posted, ct))
            return Conflict("Aset sudah memiliki penyusutan terposting. Reversal kapitalisasi tidak diizinkan.");
        var original = await db.JournalEntries.AsNoTracking().Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.Id == asset.CapitalizationJournalId, ct);
        if (original is null || original.Status != JournalStatus.Posted)
            return Conflict("Jurnal kapitalisasi tidak berstatus Posted.");

        var reversalDate = request.ReversalDate ?? FixedAssetShared.Today;
        var period = await CashBankPosting.FindPeriodAsync(db, reversalDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk tanggal reversal.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal tanggal reversal harus berstatus Open.");

        var userId = FixedAssetShared.CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        try
        {
            var reversalNumber = JournalRules.FormatNumber(reversalDate.Year,
                await CashBankPosting.AllocateJournalNumberAsync(db, reversalDate.Year, now, ct));
            var reversal = CashBankPosting.BuildReversalJournal(reversalNumber, original, reversalDate,
                period.Id, userId, now);
            db.JournalEntries.Add(reversal);
            await db.SaveChangesAsync(ct);
            var claimed = await db.FixedAssets
                .Where(x => x.Id == id && x.UpdatedAt == asset.UpdatedAt &&
                    (x.Status == FixedAssetStatus.Active || x.Status == FixedAssetStatus.FullyDepreciated))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, FixedAssetStatus.Reversed)
                    .SetProperty(x => x.ReversalJournalId, (Guid?)reversal.Id)
                    .SetProperty(x => x.ReversedBy, userId)
                    .SetProperty(x => x.ReversedAt, (DateTimeOffset?)now)
                    .SetProperty(x => x.UpdatedAt, now), ct);
            if (claimed == 0)
            {
                await transaction.RollbackAsync(ct);
                return Conflict("Aset sudah berubah dan tidak dapat di-reverse. Muat ulang dan coba lagi.");
            }
            var claimedJournal = await db.JournalEntries
                .Where(x => x.Id == original.Id && x.Status == JournalStatus.Posted)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, JournalStatus.Reversed)
                    .SetProperty(x => x.ReversedBy, userId)
                    .SetProperty(x => x.ReversedAt, (DateTimeOffset?)now)
                    .SetProperty(x => x.UpdatedAt, now), ct);
            if (claimedJournal == 0)
            {
                await transaction.RollbackAsync(ct);
                return Conflict("Jurnal kapitalisasi sudah berubah atau tidak berstatus Posted.");
            }
            await db.DepreciationSchedules.Where(x => x.AssetId == id &&
                x.Status == DepreciationScheduleStatus.Unposted).ExecuteDeleteAsync(ct);
            audit.Add(userId, "FixedAssetReversed", "FixedAsset", id.ToString(),
                $"Kapitalisasi aset {asset.AssetCode} di-reverse melalui jurnal {reversalNumber}.", context);
            audit.Add(userId, "JournalReversed", "JournalEntry", original.Id.ToString(),
                $"Jurnal {original.JournalNumber} di-reverse oleh {reversalNumber}.", context);
            audit.Add(userId, "JournalCreated", "JournalEntry", reversal.Id.ToString(),
                $"Jurnal {reversalNumber} dibuat sebagai reversal kapitalisasi aset {asset.AssetCode}.", context);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (CashBankPosting.IsJournalNumberConflict(ex))
        {
            return Conflict("Nomor jurnal bentrok. Silakan coba lagi.");
        }
        var saved = await LoadAssetAsync(db, id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Kapitalisasi aset di-reverse.",
            await MapDetailAsync(db, saved!, ct)));
    }

    // ---------- Sumber baris faktur pembelian ----------

    private static async Task<IResult> PurchaseLinesAsync(FinoraDbContext db, string? search, Guid? invoiceId,
        int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.PurchaseInvoices.AsNoTracking().Where(x => x.Status == InvoiceStatus.Posted);
        if (invoiceId.HasValue) query = query.Where(x => x.Id == invoiceId.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.InvoiceNumber.Contains(term) ||
                (x.SupplierInvoiceReference != null && x.SupplierInvoiceReference.Contains(term)) ||
                x.Supplier!.Name.Contains(term));
        }
        var invoices = await query
            .OrderByDescending(x => x.InvoiceDate).ThenByDescending(x => x.InvoiceNumber)
            .Include(x => x.Supplier)
            .Include(x => x.Lines).ThenInclude(x => x.Account)
            .AsSplitQuery()
            .ToListAsync(ct);
        var lineIds = invoices.SelectMany(x => x.Lines).Select(x => x.Id).ToList();
        var usedRows = await db.FixedAssets.AsNoTracking()
            .Where(x => x.PurchaseInvoiceLineId != null && lineIds.Contains(x.PurchaseInvoiceLineId.Value) &&
                (x.Status == FixedAssetStatus.Active || x.Status == FixedAssetStatus.FullyDepreciated ||
                    x.Status == FixedAssetStatus.Disposed))
            .GroupBy(x => x.PurchaseInvoiceLineId!.Value)
            .Select(group => new { LineId = group.Key, Amount = group.Sum(x => x.AcquisitionCost) })
            .ToDictionaryAsync(x => x.LineId, x => x.Amount, ct);
        var items = new List<FixedAssetPurchaseLineDto>();
        foreach (var invoice in invoices)
        {
            var ordered = invoice.Lines.OrderBy(x => x.LineNumber).ToList();
            var nets = InvoiceRules.AllocateNetAmounts(ordered.Select(x => x.LineTotal).ToList(),
                invoice.DiscountAmount);
            for (var index = 0; index < ordered.Count; index++)
            {
                var line = ordered[index];
                if (line.Account is null || line.Account.AccountType != AccountType.Asset || !line.Account.IsActive)
                    continue;
                var capitalized = usedRows.GetValueOrDefault(line.Id);
                var remaining = nets[index] - capitalized;
                if (remaining <= 0m) continue;
                items.Add(new FixedAssetPurchaseLineDto(invoice.Id, invoice.InvoiceNumber,
                    invoice.Supplier?.Name ?? string.Empty, invoice.InvoiceDate, line.Id, line.LineNumber,
                    line.Description, line.LineTotal, nets[index], capitalized, remaining, line.AccountId,
                    line.Account.AccountCode, line.Account.AccountName));
            }
        }
        var total = items.Count;
        var pageItems = items.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return Results.Ok(new ApiResponse<object>(true, "Baris faktur pembelian yang dapat menjadi aset.",
            new FixedAssetPurchaseLineListDto(pageItems, total, page, pageSize)));
    }

    // ---------- Helper ----------

    private static async Task<FixedAsset?> LoadAssetAsync(FinoraDbContext db, Guid id, CancellationToken ct) =>
        await db.FixedAssets.AsNoTracking()
            .Include(x => x.Category)
            .Include(x => x.AssetAccount)
            .Include(x => x.AccumulatedDepreciationAccount)
            .Include(x => x.DepreciationExpenseAccount)
            .Include(x => x.GainOnDisposalAccount)
            .Include(x => x.LossOnDisposalAccount)
            .Include(x => x.PurchaseInvoice)
            .Include(x => x.PurchaseInvoiceLine)
            .Include(x => x.CapitalizationCounterpartAccount)
            .Include(x => x.CapitalizationJournal)
            .Include(x => x.ReversalJournal)
            .Include(x => x.DepreciationSchedules).ThenInclude(x => x.JournalEntry)
            .Include(x => x.Disposal).ThenInclude(x => x!.JournalEntry)
            .Include(x => x.Disposal).ThenInclude(x => x!.ProceedsAccount)
            .Include(x => x.Disposal).ThenInclude(x => x!.GainOnDisposalAccount)
            .Include(x => x.Disposal).ThenInclude(x => x!.LossOnDisposalAccount)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, ct);

    private static async Task<FixedAssetDetailDto> MapDetailAsync(FinoraDbContext db, FixedAsset asset,
        CancellationToken ct)
    {
        var posted = asset.DepreciationSchedules.Where(x => x.Status == DepreciationScheduleStatus.Posted)
            .OrderBy(x => x.PeriodDate).ToList();
        var accumulated = posted.Sum(x => x.DepreciationAmount);
        var names = await CashBankPosting.LoadUserNamesAsync(db,
            [asset.CreatedBy, asset.CapitalizedBy, asset.ReversedBy, asset.Disposal?.DisposedBy], ct);
        var schedules = asset.DepreciationSchedules.OrderBy(x => x.PeriodDate)
            .Select(x => FixedAssetShared.MapSchedule(x, asset,
                CashBankPosting.NameOf(names, x.PostedBy))).ToList();
        var disposal = asset.Disposal is null ? null : FixedAssetShared.MapDisposal(asset.Disposal, asset,
            CashBankPosting.NameOf(names, asset.Disposal.DisposedBy));

        int? lineNumber = null;
        decimal? lineNet = null;
        if (asset.PurchaseInvoiceId is Guid invoiceId && asset.PurchaseInvoiceLineId is Guid lineId)
        {
            lineNumber = asset.PurchaseInvoiceLine?.LineNumber;
            var invoiceDiscount = await db.PurchaseInvoices.AsNoTracking()
                .Where(x => x.Id == invoiceId).Select(x => (decimal?)x.DiscountAmount).FirstOrDefaultAsync(ct);
            var lines = await db.PurchaseInvoiceLines.AsNoTracking()
                .Where(x => x.PurchaseInvoiceId == invoiceId).OrderBy(x => x.LineNumber)
                .Select(x => new { x.Id, x.LineTotal }).ToListAsync(ct);
            if (invoiceDiscount.HasValue && lines.Count > 0)
            {
                var nets = InvoiceRules.AllocateNetAmounts(lines.Select(x => x.LineTotal).ToList(),
                    invoiceDiscount.Value);
                var index = lines.FindIndex(x => x.Id == lineId);
                if (index >= 0) lineNet = nets[index];
            }
        }

        return new FixedAssetDetailDto(asset.Id, asset.AssetCode, asset.AssetName, asset.CategoryId,
            asset.Category!.CategoryCode, asset.Category.CategoryName, asset.Description, asset.AcquisitionDate,
            asset.CapitalizationDate, asset.AcquisitionCost, asset.ResidualValue, asset.UsefulLifeMonths,
            asset.DepreciationMethod, asset.Status, asset.SourceType, FixedAssetShared.Ref(asset.AssetAccount!),
            FixedAssetShared.Ref(asset.AccumulatedDepreciationAccount!),
            FixedAssetShared.Ref(asset.DepreciationExpenseAccount!),
            asset.GainOnDisposalAccount is null ? null : FixedAssetShared.Ref(asset.GainOnDisposalAccount),
            asset.LossOnDisposalAccount is null ? null : FixedAssetShared.Ref(asset.LossOnDisposalAccount),
            asset.Location, asset.SerialNumber, asset.SupplierReference, asset.PurchaseInvoiceId,
            asset.PurchaseInvoice?.InvoiceNumber, asset.PurchaseInvoiceLineId, lineNumber, lineNet,
            asset.CapitalizationCounterpartAccountId, asset.CapitalizationCounterpartAccount?.AccountCode,
            asset.CapitalizationCounterpartAccount?.AccountName, asset.CapitalizationJournalId,
            asset.CapitalizationJournal?.JournalNumber, asset.ReversalJournalId,
            asset.ReversalJournal?.JournalNumber, accumulated,
            FixedAssetRules.NetBookValue(asset.AcquisitionCost, accumulated), posted.Count,
            asset.DepreciationSchedules.Count(x => x.Status == DepreciationScheduleStatus.Unposted), schedules,
            disposal, CashBankPosting.NameOf(names, asset.CreatedBy), asset.CreatedAt,
            CashBankPosting.NameOf(names, asset.CapitalizedBy), asset.CapitalizedAt,
            CashBankPosting.NameOf(names, asset.ReversedBy), asset.ReversedAt);
    }

    private static async Task<decimal?> LineNetAmountAsync(FinoraDbContext db, Guid invoiceId, Guid lineId,
        CancellationToken ct)
    {
        var discount = await db.PurchaseInvoices.AsNoTracking().Where(x => x.Id == invoiceId)
            .Select(x => (decimal?)x.DiscountAmount).FirstOrDefaultAsync(ct);
        if (!discount.HasValue) return null;
        var lines = await db.PurchaseInvoiceLines.AsNoTracking()
            .Where(x => x.PurchaseInvoiceId == invoiceId).OrderBy(x => x.LineNumber)
            .Select(x => new { x.Id, x.LineTotal }).ToListAsync(ct);
        if (lines.Count == 0) return null;
        var nets = InvoiceRules.AllocateNetAmounts(lines.Select(x => x.LineTotal).ToList(), discount.Value);
        var index = lines.FindIndex(x => x.Id == lineId);
        return index < 0 ? null : nets[index];
    }

    private static async Task<decimal> CapitalizedLineAmountAsync(FinoraDbContext db, Guid lineId,
        CancellationToken ct) =>
        await db.FixedAssets.AsNoTracking()
            .Where(x => x.PurchaseInvoiceLineId == lineId &&
                (x.Status == FixedAssetStatus.Active || x.Status == FixedAssetStatus.FullyDepreciated ||
                    x.Status == FixedAssetStatus.Disposed))
            .SumAsync(x => (decimal?)x.AcquisitionCost, ct) ?? 0m;
}
