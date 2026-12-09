using System.Security.Claims;
using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Endpoint tutup tahun fiskal Phase 10. Penutupan tahunan terpisah dari penutupan bulanan:
/// hanya di sini akun pendapatan/beban ditutup ke akun laba ditahan yang dikonfigurasi dan
/// jurnal penutup dibuat. Pembukaan kembali membalik jurnal penutup melalui reversal resmi.
/// </summary>
public static class YearEndEndpoints
{
    public static void MapYearEndEndpoints(this WebApplication app)
    {
        var yearEnd = app.MapGroup("/api/v1/year-end").RequireAuthorization("Authenticated");
        yearEnd.MapGet("", DashboardAsync);
        yearEnd.MapGet("/history", HistoryAsync);
        yearEnd.MapGet("/settings", SettingsAsync);
        yearEnd.MapGet("/{fiscalYearId:guid}", DetailAsync);
        yearEnd.MapGet("/{fiscalYearId:guid}/validations", ValidationsAsync);
        yearEnd.MapGet("/{fiscalYearId:guid}/report", ReportAsync);
        yearEnd.MapPut("/settings", SaveSettingsAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
        yearEnd.MapPost("/{fiscalYearId:guid}/start", StartAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        yearEnd.MapPost("/{fiscalYearId:guid}/validate", ValidateAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        yearEnd.MapPost("/{fiscalYearId:guid}/submit", SubmitAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        yearEnd.MapPost("/{fiscalYearId:guid}/approve", ApproveAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
        yearEnd.MapPost("/{fiscalYearId:guid}/close", CloseAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
        yearEnd.MapPost("/{fiscalYearId:guid}/reopen", ReopenAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static IResult Ok(string message, object? data) => Results.Ok(new ApiResponse<object>(true, message, data));
    private static IResult Fail(int status, string message) => status switch
    {
        400 => Results.BadRequest(new ApiResponse<object>(false, message, null)),
        403 => Results.Json(new ApiResponse<object>(false, message, null), statusCode: 403),
        404 => Results.NotFound(new ApiResponse<object>(false, message, null)),
        _ => Results.Conflict(new ApiResponse<object>(false, message, null))
    };

    private static async Task<IResult> ExecuteAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (PeriodEndOperationException ex)
        {
            return Fail(ex.StatusCode, ex.Message);
        }
        catch (DbUpdateException)
        {
            return Fail(409, "Operasi tutup tahun bertentangan dengan perubahan lain. Muat ulang data dan coba lagi.");
        }
    }

    private static Guid? CurrentUserId(HttpContext context) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static YearEndProfitDto MapProfit(PeriodEndValidationService.ProfitComputation profit) =>
        new(profit.Revenue, profit.Expense, profit.NetProfit, profit.Lines.Count(x => x.AccountType == AccountType.Revenue),
            profit.Lines.Count(x => x.AccountType == AccountType.Expense));

    private static async Task<IResult> DashboardAsync(FinoraDbContext db, PeriodEndOperations operations,
        PeriodEndValidationService validator, int? year, string? search, int page = 1, int pageSize = 50,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.FiscalPeriods.AsNoTracking().Where(x => x.PeriodType == FiscalPeriodType.Annual);
        if (year.HasValue)
        {
            var start = new DateOnly(year.Value, 1, 1);
            var end = new DateOnly(year.Value, 12, 31);
            query = query.Where(x => x.StartDate <= end && x.EndDate >= start);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.Name.Contains(term));
        }
        var total = await query.CountAsync(ct);
        var periods = await query.OrderByDescending(x => x.StartDate).Skip((page - 1) * pageSize)
            .Take(pageSize).ToListAsync(ct);
        var ids = periods.Select(x => x.Id).ToList();
        var workflows = await db.PeriodEndWorkflows.AsNoTracking()
            .Where(x => ids.Contains(x.FiscalPeriodId)).ToDictionaryAsync(x => x.FiscalPeriodId, ct);
        var validationIds = workflows.Values.Where(x => x.LastValidationId != null)
            .Select(x => x.LastValidationId!.Value).Distinct().ToList();
        var validations = await db.PeriodEndValidations.AsNoTracking()
            .Where(x => validationIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var closings = await db.PeriodEndClosings.AsNoTracking()
            .Where(x => ids.Contains(x.FiscalPeriodId) && x.IsActive).ToListAsync(ct);
        var items = new List<YearEndDashboardItemDto>();
        foreach (var period in periods)
        {
            var workflow = workflows.GetValueOrDefault(period.Id);
            var latest = workflow?.LastValidationId is Guid id ? validations.GetValueOrDefault(id) : null;
            var stale = latest is not null && await operations.IsStaleAsync(latest, period, true, ct);
            var closing = closings.FirstOrDefault(x => x.FiscalPeriodId == period.Id &&
                x.ClosingType == ClosingType.YearEnd);
            var profit = await validator.ComputeProfitAsync(period, ct);
            items.Add(new YearEndDashboardItemDto(PeriodEndOperations.MapPeriod(period),
                workflow?.Status ?? PeriodEndStatus.NotStarted, period.Status == FiscalPeriodStatus.Closed,
                closing is not null, closing?.Status, closing?.ClosedAt, latest?.OverallStatus, stale,
                MapProfit(profit)));
        }
        return Ok("Dashboard tutup tahun.", new YearEndDashboardResponse(items,
            await operations.GetYearEndSettingAsync(ct)));
    }

    private static async Task<IResult> DetailAsync(Guid fiscalYearId, FinoraDbContext db,
        PeriodEndOperations operations, PeriodEndValidationService validator, CancellationToken ct)
    {
        var period = await db.FiscalPeriods.AsNoTracking().FirstOrDefaultAsync(x => x.Id == fiscalYearId, ct);
        if (period is null) return Fail(404, "Tahun fiskal tidak ditemukan.");
        if (period.PeriodType != FiscalPeriodType.Annual)
            return Fail(400, "Periode ini bukan tahun fiskal tahunan.");
        var workflow = await db.PeriodEndWorkflows.AsNoTracking()
            .FirstOrDefaultAsync(x => x.FiscalPeriodId == fiscalYearId, ct);
        var validations = await db.PeriodEndValidations.AsNoTracking()
            .Where(x => x.FiscalPeriodId == fiscalYearId).OrderByDescending(x => x.RunAt).Take(20).ToListAsync(ct);
        var latest = workflow?.LastValidationId is Guid lastId
            ? validations.FirstOrDefault(x => x.Id == lastId) ??
                await db.PeriodEndValidations.AsNoTracking().Include(x => x.Items)
                    .FirstOrDefaultAsync(x => x.Id == lastId, ct)
            : validations.FirstOrDefault();
        if (latest is not null && latest.Items.Count == 0)
            latest.Items = await db.PeriodEndChecklistResults.AsNoTracking()
                .Where(x => x.ValidationId == latest.Id).ToListAsync(ct);
        var stale = latest is not null && await operations.IsStaleAsync(latest, period, true, ct);
        var closings = await db.PeriodEndClosings.AsNoTracking().Include(x => x.FiscalPeriod)
            .Include(x => x.ClosingJournal).Include(x => x.ReversalJournal)
            .Where(x => x.FiscalPeriodId == fiscalYearId && x.ClosingType == ClosingType.YearEnd)
            .OrderByDescending(x => x.ClosedAt).ToListAsync(ct);
        var summaries = new List<PeriodEndValidationSummaryDto>();
        foreach (var validation in validations)
            summaries.Add(await operations.MapValidationSummaryAsync(validation, validation.Id == latest?.Id && stale, ct));
        var closingDtos = new List<PeriodEndClosingDto>();
        foreach (var closing in closings) closingDtos.Add(await operations.MapClosingAsync(closing, ct));
        var detail = new YearEndDetailResponse(PeriodEndOperations.MapPeriod(period),
            await operations.MapWorkflowAsync(workflow, ct), await operations.GetYearEndSettingAsync(ct),
            MapProfit(await validator.ComputeProfitAsync(period, ct)), stale,
            latest is null ? null : await operations.MapValidationAsync(latest, stale, ct), summaries, closingDtos,
            closingDtos.FirstOrDefault(x => x.IsActive));
        return Ok("Detail tutup tahun.", detail);
    }

    private static async Task<IResult> ValidationsAsync(Guid fiscalYearId, FinoraDbContext db,
        PeriodEndOperations operations, CancellationToken ct)
    {
        var period = await db.FiscalPeriods.AsNoTracking().FirstOrDefaultAsync(x => x.Id == fiscalYearId, ct);
        if (period is null) return Fail(404, "Tahun fiskal tidak ditemukan.");
        if (period.PeriodType != FiscalPeriodType.Annual)
            return Fail(400, "Periode ini bukan tahun fiskal tahunan.");
        var rows = await db.PeriodEndValidations.AsNoTracking()
            .Where(x => x.FiscalPeriodId == fiscalYearId).OrderByDescending(x => x.RunAt).Take(100).ToListAsync(ct);
        var list = new List<PeriodEndValidationSummaryDto>();
        foreach (var row in rows) list.Add(await operations.MapValidationSummaryAsync(row, false, ct));
        return Ok("Riwayat validasi tutup tahun.", list);
    }

    private static async Task<IResult> SettingsAsync(PeriodEndOperations operations, CancellationToken ct) =>
        Ok("Konfigurasi akun penutup tahunan.", await operations.GetYearEndSettingAsync(ct));

    private static async Task<IResult> SaveSettingsAsync(YearEndSettingRequest request,
        PeriodEndOperations operations, HttpContext context, CancellationToken ct) => await ExecuteAsync(async () =>
    {
        var setting = await operations.SaveYearEndSettingAsync(request.RetainedEarningsAccountId,
            CurrentUserId(context), context, ct);
        return Ok("Konfigurasi akun penutup disimpan.", setting);
    });

    private static async Task<IResult> StartAsync(Guid fiscalYearId, PeriodEndOperations operations,
        HttpContext context, CancellationToken ct) => await ExecuteAsync(async () =>
    {
        var workflow = await operations.StartAsync(fiscalYearId, CurrentUserId(context), context, ct);
        return Ok("Tutup tahun dimulai.", await operations.MapWorkflowAsync(workflow, ct));
    });

    private static async Task<IResult> ValidateAsync(Guid fiscalYearId, PeriodEndOperations operations,
        HttpContext context, CancellationToken ct) => await ExecuteAsync(async () =>
    {
        var (validation, _) = await operations.ValidateAsync(fiscalYearId, CurrentUserId(context), context, ct);
        return Ok("Validasi tutup tahun selesai.", await operations.MapValidationAsync(validation, false, ct));
    });

    private static async Task<IResult> SubmitAsync(Guid fiscalYearId, PeriodEndOperations operations,
        HttpContext context, CancellationToken ct) => await ExecuteAsync(async () =>
    {
        var workflow = await operations.SubmitAsync(fiscalYearId, CurrentUserId(context), context, ct);
        return Ok("Tutup tahun diajukan untuk review.", await operations.MapWorkflowAsync(workflow, ct));
    });

    private static async Task<IResult> ApproveAsync(Guid fiscalYearId, PeriodEndOperations operations,
        HttpContext context, CancellationToken ct) => await ExecuteAsync(async () =>
    {
        var workflow = await operations.ApproveAsync(fiscalYearId, CurrentUserId(context), context, ct);
        return Ok("Tutup tahun disetujui.", await operations.MapWorkflowAsync(workflow, ct));
    });

    private static async Task<IResult> CloseAsync(Guid fiscalYearId, PeriodEndOperations operations,
        HttpContext context, CancellationToken ct) => await ExecuteAsync(async () =>
    {
        var closing = await operations.CloseYearEndAsync(fiscalYearId, CurrentUserId(context), context, ct);
        return Ok("Tahun fiskal ditutup.", await operations.MapClosingAsync(closing, ct));
    });

    private static async Task<IResult> ReopenAsync(Guid fiscalYearId, PeriodEndReopenRequest request,
        PeriodEndOperations operations, HttpContext context, CancellationToken ct) => await ExecuteAsync(async () =>
    {
        var closing = await operations.ReopenYearEndAsync(fiscalYearId, request.Reason, CurrentUserId(context),
            context, ct);
        return Ok("Tahun fiskal dibuka kembali.", await operations.MapClosingAsync(closing, ct));
    });

    private static async Task<IResult> HistoryAsync(FinoraDbContext db, PeriodEndOperations operations,
        ClosingRecordStatus? status, int? year, int page = 1, int pageSize = 50, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.PeriodEndClosings.AsNoTracking().Include(x => x.FiscalPeriod)
            .Include(x => x.ClosingJournal).Include(x => x.ReversalJournal)
            .Where(x => x.ClosingType == ClosingType.YearEnd);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        if (year.HasValue)
            query = query.Where(x => x.FiscalPeriod!.StartDate.Year == year.Value ||
                x.FiscalPeriod.EndDate.Year == year.Value);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.ClosedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);
        var list = new List<PeriodEndClosingDto>();
        foreach (var row in rows) list.Add(await operations.MapClosingAsync(row, ct));
        return Ok("Riwayat tutup tahun.", new PeriodEndHistoryResponse(list, total));
    }

    private static async Task<IResult> ReportAsync(Guid fiscalYearId, FinoraDbContext db,
        PeriodEndOperations operations, PeriodEndValidationService validator, CancellationToken ct)
    {
        var period = await db.FiscalPeriods.AsNoTracking().FirstOrDefaultAsync(x => x.Id == fiscalYearId, ct);
        if (period is null) return Fail(404, "Tahun fiskal tidak ditemukan.");
        if (period.PeriodType != FiscalPeriodType.Annual)
            return Fail(400, "Periode ini bukan tahun fiskal tahunan.");
        var closing = await db.PeriodEndClosings.AsNoTracking().Include(x => x.FiscalPeriod)
            .Include(x => x.ClosingJournal).Include(x => x.ReversalJournal)
            .Where(x => x.FiscalPeriodId == fiscalYearId && x.ClosingType == ClosingType.YearEnd)
            .OrderByDescending(x => x.ClosedAt).FirstOrDefaultAsync(ct);
        PeriodEndValidation? final = null;
        if (closing?.FinalValidationId is Guid finalId)
            final = await db.PeriodEndValidations.AsNoTracking().Include(x => x.Items)
                .FirstOrDefaultAsync(x => x.Id == finalId, ct);
        var history = await db.PeriodEndClosings.AsNoTracking().Include(x => x.FiscalPeriod)
            .Include(x => x.ClosingJournal).Include(x => x.ReversalJournal)
            .Where(x => x.FiscalPeriodId == fiscalYearId && x.ClosingType == ClosingType.YearEnd)
            .OrderByDescending(x => x.ClosedAt).ToListAsync(ct);
        var historyDtos = new List<PeriodEndClosingDto>();
        foreach (var row in history) historyDtos.Add(await operations.MapClosingAsync(row, ct));
        return Ok("Laporan tutup tahun.", new YearEndReportResponse(PeriodEndOperations.MapPeriod(period),
            await operations.GetYearEndSettingAsync(ct), MapProfit(await validator.ComputeProfitAsync(period, ct)),
            closing is null ? null : await operations.MapClosingAsync(closing, ct),
            closing is null || final is null ? null : await operations.MapValidationAsync(final, false, ct),
            final?.Items.OrderBy(x => x.SortOrder).Select(x => new PeriodEndChecklistItemDto(x.AreaCode,
                x.AreaName, x.Status, x.IsBlocker, x.ActualValue, x.ExpectedValue, x.Difference, x.Message,
                x.Reference, x.SortOrder, x.EvaluatedAt)).ToList() ?? [],
            closing?.ClosingJournal is null ? null : PeriodEndOperations.ToJournalRef(closing.ClosingJournal),
            closing?.ReversalJournal is null ? null : PeriodEndOperations.ToJournalRef(closing.ReversalJournal),
            historyDtos));
    }
}
