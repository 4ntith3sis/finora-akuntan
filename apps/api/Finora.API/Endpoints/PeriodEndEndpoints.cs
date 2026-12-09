using System.Security.Claims;
using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Endpoint tutup buku bulanan Phase 10. Semua status dan hasil validasi berasal dari
/// backend; client hanya memicu aksi. Penutupan dan pembukaan kembali memakai transaksi
/// database + lock periode sehingga aman terhadap posting bersamaan.
/// </summary>
public static class PeriodEndEndpoints
{
    public static void MapPeriodEndEndpoints(this WebApplication app)
    {
        var periodEnd = app.MapGroup("/api/v1/period-end").RequireAuthorization("Authenticated");
        periodEnd.MapGet("", DashboardAsync);
        periodEnd.MapGet("/history", HistoryAsync);
        periodEnd.MapGet("/reopenings", ReopeningsAsync);
        periodEnd.MapGet("/history/{closingId:guid}", ClosingDetailAsync);
        periodEnd.MapGet("/{periodId:guid}", DetailAsync);
        periodEnd.MapGet("/{periodId:guid}/checklist", ChecklistAsync);
        periodEnd.MapGet("/{periodId:guid}/validations", ValidationsAsync);
        periodEnd.MapGet("/{periodId:guid}/adjustments", AdjustmentsAsync);
        periodEnd.MapGet("/{periodId:guid}/report", ReportAsync);

        periodEnd.MapPost("/{periodId:guid}/start", StartAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        periodEnd.MapPost("/{periodId:guid}/validate", ValidateAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        periodEnd.MapPost("/{periodId:guid}/submit", SubmitAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        periodEnd.MapPost("/{periodId:guid}/adjustments", CreateAdjustmentAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        periodEnd.MapPost("/{periodId:guid}/approve", ApproveAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
        periodEnd.MapPost("/{periodId:guid}/close", CloseAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
        periodEnd.MapPost("/{periodId:guid}/reopen", ReopenAsync)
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
            return Fail(409, "Operasi tutup buku bertentangan dengan perubahan lain. Muat ulang data dan coba lagi.");
        }
    }

    private static Guid? CurrentUserId(HttpContext context) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static async Task<IResult> DashboardAsync(FinoraDbContext db, PeriodEndOperations operations,
        int? year, PeriodEndStatus? status, string? search, int page = 1, int pageSize = 50,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.FiscalPeriods.AsNoTracking().Where(x => x.PeriodType == FiscalPeriodType.Monthly);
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
        // Filter status di query database, bukan setelah pagination, agar total dan halaman
        // konsisten saat pengguna memilih status workflow tertentu.
        if (status.HasValue)
        {
            if (status.Value == PeriodEndStatus.NotStarted)
                query = query.Where(p => !db.PeriodEndWorkflows.Any(w =>
                    w.FiscalPeriodId == p.Id && w.Status != PeriodEndStatus.NotStarted));
            else
            {
                var wanted = status.Value;
                query = query.Where(p => db.PeriodEndWorkflows.Any(w =>
                    w.FiscalPeriodId == p.Id && w.Status == wanted));
            }
        }
        var total = await query.CountAsync(ct);
        var periods = await query.OrderByDescending(x => x.StartDate).ThenByDescending(x => x.Name)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var ids = periods.Select(x => x.Id).ToList();
        var workflows = await db.PeriodEndWorkflows.AsNoTracking()
            .Where(x => ids.Contains(x.FiscalPeriodId)).ToDictionaryAsync(x => x.FiscalPeriodId, ct);
        var validationIds = workflows.Values.Where(x => x.LastValidationId != null)
            .Select(x => x.LastValidationId!.Value).Distinct().ToList();
        var validations = await db.PeriodEndValidations.AsNoTracking()
            .Where(x => validationIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var closings = await db.PeriodEndClosings.AsNoTracking()
            .Where(x => ids.Contains(x.FiscalPeriodId) && x.IsActive).ToListAsync(ct);
        var items = new List<PeriodEndDashboardItemDto>(periods.Count);
        foreach (var period in periods)
        {
            var workflow = workflows.GetValueOrDefault(period.Id);
            var latest = workflow?.LastValidationId is Guid id ? validations.GetValueOrDefault(id) : null;
            var stale = latest is not null && await operations.IsStaleAsync(latest, period, false, ct);
            var closing = closings.FirstOrDefault(x => x.FiscalPeriodId == period.Id);
            var workflowStatus = workflow?.Status ?? PeriodEndStatus.NotStarted;
            items.Add(new PeriodEndDashboardItemDto(PeriodEndOperations.MapPeriod(period), workflowStatus,
                latest?.Id, latest?.OverallStatus, latest?.RunAt, stale, period.Status == FiscalPeriodStatus.Closed,
                workflow?.ClosedAt ?? closing?.ClosedAt, closing?.Id, closing?.ClosingType));
        }
        return Ok("Dashboard tutup buku.", new PeriodEndDashboardResponse(items, total));
    }

    private static async Task<IResult> DetailAsync(Guid periodId, FinoraDbContext db,
        PeriodEndOperations operations, CancellationToken ct)
    {
        var period = await db.FiscalPeriods.AsNoTracking().FirstOrDefaultAsync(x => x.Id == periodId, ct);
        if (period is null) return Fail(404, "Periode fiskal tidak ditemukan.");
        var workflow = await db.PeriodEndWorkflows.AsNoTracking()
            .FirstOrDefaultAsync(x => x.FiscalPeriodId == periodId, ct);
        var validations = await db.PeriodEndValidations.AsNoTracking()
            .Where(x => x.FiscalPeriodId == periodId).OrderByDescending(x => x.RunAt).Take(20).ToListAsync(ct);
        var latest = workflow?.LastValidationId is Guid lastId
            ? validations.FirstOrDefault(x => x.Id == lastId) ??
                await db.PeriodEndValidations.AsNoTracking().Include(x => x.Items)
                    .FirstOrDefaultAsync(x => x.Id == lastId, ct)
            : validations.FirstOrDefault();
        if (latest is not null && latest.Items.Count == 0)
            latest.Items = await db.PeriodEndChecklistResults.AsNoTracking()
                .Where(x => x.ValidationId == latest.Id).ToListAsync(ct);
        var stale = latest is not null && await operations.IsStaleAsync(latest, period,
            period.PeriodType == FiscalPeriodType.Annual, ct);
        var closings = await db.PeriodEndClosings.AsNoTracking().Include(x => x.FiscalPeriod)
            .Include(x => x.ClosingJournal).Include(x => x.ReversalJournal)
            .Where(x => x.FiscalPeriodId == periodId).OrderByDescending(x => x.ClosedAt).ToListAsync(ct);
        var adjustments = await db.PeriodEndAdjustments.AsNoTracking().Include(x => x.JournalEntry)
            .Where(x => x.FiscalPeriodId == periodId).OrderByDescending(x => x.CreatedAt).ToListAsync(ct);
        var summaries = new List<PeriodEndValidationSummaryDto>();
        foreach (var validation in validations)
            summaries.Add(await operations.MapValidationSummaryAsync(validation, validation.Id == latest?.Id && stale, ct));
        var detail = new PeriodEndDetailResponse(PeriodEndOperations.MapPeriod(period),
            await operations.MapWorkflowAsync(workflow, ct), stale,
            latest is null ? null : await operations.MapValidationAsync(latest, stale, ct), summaries,
            await MapClosingsAsync(operations, closings, ct),
            await MapAdjustmentsAsync(operations, adjustments, ct));
        return Ok("Detail tutup buku.", detail);
    }

    private static async Task<IResult> ChecklistAsync(Guid periodId, FinoraDbContext db,
        PeriodEndOperations operations, CancellationToken ct)
    {
        var period = await db.FiscalPeriods.AsNoTracking().FirstOrDefaultAsync(x => x.Id == periodId, ct);
        if (period is null) return Fail(404, "Periode fiskal tidak ditemukan.");
        var workflow = await db.PeriodEndWorkflows.AsNoTracking()
            .FirstOrDefaultAsync(x => x.FiscalPeriodId == periodId, ct);
        var latest = workflow?.LastValidationId is Guid id
            ? await db.PeriodEndValidations.AsNoTracking().Include(x => x.Items)
                .FirstOrDefaultAsync(x => x.Id == id, ct)
            : await db.PeriodEndValidations.AsNoTracking().Include(x => x.Items)
                .Where(x => x.FiscalPeriodId == periodId).OrderByDescending(x => x.RunAt).FirstOrDefaultAsync(ct);
        var stale = latest is not null && await operations.IsStaleAsync(latest, period,
            period.PeriodType == FiscalPeriodType.Annual, ct);
        return Ok("Checklist tutup buku.", new PeriodEndChecklistResponse(PeriodEndOperations.MapPeriod(period),
            await operations.MapWorkflowAsync(workflow, ct),
            latest is null ? null : await operations.MapValidationAsync(latest, stale, ct), stale));
    }

    private static async Task<IResult> ValidationsAsync(Guid periodId, FinoraDbContext db,
        PeriodEndOperations operations, CancellationToken ct)
    {
        var period = await db.FiscalPeriods.AsNoTracking().FirstOrDefaultAsync(x => x.Id == periodId, ct);
        if (period is null) return Fail(404, "Periode fiskal tidak ditemukan.");
        var rows = await db.PeriodEndValidations.AsNoTracking()
            .Where(x => x.FiscalPeriodId == periodId).OrderByDescending(x => x.RunAt).Take(100).ToListAsync(ct);
        var list = new List<PeriodEndValidationSummaryDto>();
        foreach (var row in rows)
            list.Add(await operations.MapValidationSummaryAsync(row, false, ct));
        return Ok("Riwayat validasi.", list);
    }

    private static async Task<IResult> AdjustmentsAsync(Guid periodId, FinoraDbContext db,
        PeriodEndOperations operations, CancellationToken ct)
    {
        var period = await db.FiscalPeriods.AsNoTracking().FirstOrDefaultAsync(x => x.Id == periodId, ct);
        if (period is null) return Fail(404, "Periode fiskal tidak ditemukan.");
        var rows = await db.PeriodEndAdjustments.AsNoTracking().Include(x => x.JournalEntry)
            .Where(x => x.FiscalPeriodId == periodId).OrderByDescending(x => x.CreatedAt).ToListAsync(ct);
        return Ok("Jurnal penyesuaian.", await MapAdjustmentsAsync(operations, rows, ct));
    }

    private static async Task<IResult> StartAsync(Guid periodId, PeriodEndOperations operations,
        HttpContext context, CancellationToken ct) => await ExecuteAsync(async () =>
    {
        var workflow = await operations.StartAsync(periodId, CurrentUserId(context), context, ct);
        return Ok("Tutup buku dimulai.", await operations.MapWorkflowAsync(workflow, ct));
    });

    private static async Task<IResult> ValidateAsync(Guid periodId, PeriodEndOperations operations,
        HttpContext context, CancellationToken ct) => await ExecuteAsync(async () =>
    {
        var (validation, _) = await operations.ValidateAsync(periodId, CurrentUserId(context), context, ct);
        return Ok("Validasi tutup buku selesai.", await operations.MapValidationAsync(validation, false, ct));
    });

    private static async Task<IResult> SubmitAsync(Guid periodId, PeriodEndOperations operations,
        HttpContext context, CancellationToken ct) => await ExecuteAsync(async () =>
    {
        var workflow = await operations.SubmitAsync(periodId, CurrentUserId(context), context, ct);
        return Ok("Tutup buku diajukan untuk review.", await operations.MapWorkflowAsync(workflow, ct));
    });

    private static async Task<IResult> ApproveAsync(Guid periodId, PeriodEndOperations operations,
        HttpContext context, CancellationToken ct) => await ExecuteAsync(async () =>
    {
        var workflow = await operations.ApproveAsync(periodId, CurrentUserId(context), context, ct);
        return Ok("Tutup buku disetujui.", await operations.MapWorkflowAsync(workflow, ct));
    });

    private static async Task<IResult> CloseAsync(Guid periodId, PeriodEndOperations operations,
        HttpContext context, CancellationToken ct) => await ExecuteAsync(async () =>
    {
        var closing = await operations.ClosePeriodAsync(periodId, CurrentUserId(context), context, ct);
        return Ok("Periode ditutup.", await operations.MapClosingAsync(closing, ct));
    });

    private static async Task<IResult> ReopenAsync(Guid periodId, PeriodEndReopenRequest request,
        PeriodEndOperations operations, HttpContext context, CancellationToken ct) => await ExecuteAsync(async () =>
    {
        var closing = await operations.ReopenPeriodAsync(periodId, request.Reason, CurrentUserId(context), context, ct);
        return Ok("Periode dibuka kembali.", await operations.MapClosingAsync(closing, ct));
    });

    private static async Task<IResult> CreateAdjustmentAsync(Guid periodId, PeriodEndAdjustmentRequest request,
        PeriodEndOperations operations, HttpContext context, CancellationToken ct) => await ExecuteAsync(async () =>
    {
        var adjustment = await operations.CreateAdjustmentAsync(periodId, request, CurrentUserId(context), context, ct);
        return Results.Created($"/api/v1/period-end/{periodId}/adjustments",
            new ApiResponse<object>(true, "Jurnal penyesuaian dibuat sebagai Draft.",
                await operations.MapAdjustmentAsync(adjustment, ct)));
    });

    private static async Task<IResult> HistoryAsync(FinoraDbContext db, PeriodEndOperations operations,
        ClosingType? type, ClosingRecordStatus? status, int? year, int page = 1, int pageSize = 50,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.PeriodEndClosings.AsNoTracking().Include(x => x.FiscalPeriod)
            .Include(x => x.ClosingJournal).Include(x => x.ReversalJournal).AsQueryable();
        if (type.HasValue) query = query.Where(x => x.ClosingType == type.Value);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        if (year.HasValue)
            query = query.Where(x => x.FiscalPeriod!.StartDate.Year == year.Value ||
                x.FiscalPeriod.EndDate.Year == year.Value);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.ClosedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);
        return Ok("Riwayat penutupan.", new PeriodEndHistoryResponse(
            await MapClosingsAsync(operations, rows, ct), total));
    }

    private static async Task<IResult> ReopeningsAsync(FinoraDbContext db, PeriodEndOperations operations,
        int page = 1, int pageSize = 50, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.PeriodEndClosings.AsNoTracking().Include(x => x.FiscalPeriod)
            .Include(x => x.ClosingJournal).Include(x => x.ReversalJournal)
            .Where(x => x.Status == ClosingRecordStatus.Reopened);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.ReopenedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);
        return Ok("Laporan pembukaan kembali.", new PeriodEndHistoryResponse(
            await MapClosingsAsync(operations, rows, ct), total));
    }

    private static async Task<IResult> ClosingDetailAsync(Guid closingId, FinoraDbContext db,
        PeriodEndOperations operations, CancellationToken ct)
    {
        var closing = await db.PeriodEndClosings.AsNoTracking().Include(x => x.FiscalPeriod)
            .Include(x => x.ClosingJournal).Include(x => x.ReversalJournal)
            .FirstOrDefaultAsync(x => x.Id == closingId, ct);
        if (closing is null) return Fail(404, "Riwayat penutupan tidak ditemukan.");
        return Ok("Detail penutupan.", await BuildReportAsync(db, operations, closing, ct));
    }

    private static async Task<IResult> ReportAsync(Guid periodId, FinoraDbContext db,
        PeriodEndOperations operations, CancellationToken ct)
    {
        var closing = await db.PeriodEndClosings.AsNoTracking().Include(x => x.FiscalPeriod)
            .Include(x => x.ClosingJournal).Include(x => x.ReversalJournal)
            .Where(x => x.FiscalPeriodId == periodId).OrderByDescending(x => x.ClosedAt)
            .FirstOrDefaultAsync(ct);
        if (closing is null) return Fail(404, "Laporan penutupan belum tersedia.");
        return Ok("Laporan penutupan.", await BuildReportAsync(db, operations, closing, ct));
    }

    private static async Task<PeriodEndReportResponse> BuildReportAsync(FinoraDbContext db,
        PeriodEndOperations operations, PeriodEndClosing closing, CancellationToken ct)
    {
        var period = closing.FiscalPeriod ?? await db.FiscalPeriods.AsNoTracking()
            .FirstAsync(x => x.Id == closing.FiscalPeriodId, ct);
        PeriodEndValidation? final = closing.FinalValidationId is Guid id
            ? await db.PeriodEndValidations.AsNoTracking().Include(x => x.Items)
                .FirstOrDefaultAsync(x => x.Id == id, ct)
            : null;
        var adjustments = await db.PeriodEndAdjustments.AsNoTracking().Include(x => x.JournalEntry)
            .Where(x => x.FiscalPeriodId == period.Id).OrderBy(x => x.CreatedAt).ToListAsync(ct);
        var journals = new List<PeriodEndJournalRefDto>();
        if (closing.ClosingJournal is not null) journals.Add(PeriodEndOperations.ToJournalRef(closing.ClosingJournal)!);
        if (closing.ReversalJournal is not null) journals.Add(PeriodEndOperations.ToJournalRef(closing.ReversalJournal)!);
        journals.AddRange((await MapAdjustmentsAsync(operations, adjustments, ct)).Select(x =>
            new PeriodEndJournalRefDto(x.JournalEntryId, x.JournalNumber, x.JournalDate, x.Description, x.Status,
                x.TotalDebit, x.TotalCredit)));
        return new PeriodEndReportResponse(PeriodEndOperations.MapPeriod(period),
            await operations.MapClosingAsync(closing, ct),
            final is null
                ? new PeriodEndValidationDto(Guid.Empty, period.Id, closing.ClosingType == ClosingType.YearEnd, true,
                    PeriodValidationOverallStatus.Passed, 0, 0, 0, string.Empty, null, null,
                    closing.ClosedAt, false, [])
                : await operations.MapValidationAsync(final, false, ct),
            final?.Items.OrderBy(x => x.SortOrder).Select(x => new PeriodEndChecklistItemDto(x.AreaCode,
                x.AreaName, x.Status, x.IsBlocker, x.ActualValue, x.ExpectedValue, x.Difference, x.Message,
                x.Reference, x.SortOrder, x.EvaluatedAt)).ToList() ?? [],
            await MapAdjustmentsAsync(operations, adjustments, ct), journals);
    }

    private static async Task<List<PeriodEndClosingDto>> MapClosingsAsync(PeriodEndOperations operations,
        IEnumerable<PeriodEndClosing> closings, CancellationToken ct)
    {
        var list = new List<PeriodEndClosingDto>();
        foreach (var closing in closings) list.Add(await operations.MapClosingAsync(closing, ct));
        return list;
    }

    private static async Task<List<PeriodEndAdjustmentDto>> MapAdjustmentsAsync(PeriodEndOperations operations,
        IEnumerable<PeriodEndAdjustment> adjustments, CancellationToken ct)
    {
        var list = new List<PeriodEndAdjustmentDto>();
        foreach (var adjustment in adjustments) list.Add(await operations.MapAdjustmentAsync(adjustment, ct));
        return list;
    }
}
