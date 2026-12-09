using System.Security.Claims;
using System.Text;
using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Financial Statements (Phase 5 §11): Laporan Posisi Keuangan, Laporan Laba Rugi, dan CALK.
/// Endpoint laporan berupa GET READ-ONLY dengan policy Authenticated (Administrator, Accountant,
/// Viewer boleh membaca); pengelolaan catatan CALK memakai AccountingWriter + CSRF + audit log.
/// Seluruh angka diturunkan dari data jurnal Posted melalui <see cref="FinancialStatementService"/>.
/// </summary>
public static class FinancialStatementEndpoints
{
    public static void MapFinancialStatementEndpoints(this WebApplication app)
    {
        var statements = app.MapGroup("/api/v1/financial-statements").RequireAuthorization("Authenticated");

        statements.MapGet("/financial-position", GetFinancialPositionAsync);
        statements.MapGet("/financial-position/export", ExportPositionAsync);
        statements.MapGet("/income-statement", GetIncomeStatementAsync);
        statements.MapGet("/income-statement/export", ExportIncomeAsync);

        statements.MapGet("/notes", GetNotesAsync);
        statements.MapGet("/notes/{id:guid}", GetNoteAsync);
        statements.MapPost("/notes", CreateNoteAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        statements.MapPut("/notes/{id:guid}", UpdateNoteAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        statements.MapDelete("/notes/{id:guid}", DeleteNoteAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static Guid? CurrentUserId(HttpContext context) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    // ---------- Laporan Posisi Keuangan ----------

    private static async Task<IResult> GetFinancialPositionAsync(FinancialStatementService statements,
        DateOnly? asOfDate, Guid? fiscalPeriodId, CancellationToken ct)
    {
        var (range, error) = await statements.ResolvePositionRangeAsync(asOfDate, fiscalPeriodId, ct);
        if (error is not null) return Invalid(error);
        var response = await statements.GetFinancialPositionAsync(range!, ct);
        return Results.Ok(new ApiResponse<object>(true, "Laporan Posisi Keuangan.", response));
    }

    private static async Task<IResult> ExportPositionAsync(FinancialStatementService statements,
        DateOnly? asOfDate, Guid? fiscalPeriodId, CancellationToken ct)
    {
        var (range, error) = await statements.ResolvePositionRangeAsync(asOfDate, fiscalPeriodId, ct);
        if (error is not null) return Invalid(error);
        var report = await statements.GetFinancialPositionAsync(range!, ct);

        var csv = new StringBuilder();
        csv.Append(ReportCsv.Row("Bagian", "Kelompok", "Kode Akun", "Nama Akun", "Nilai")).Append('\n');
        foreach (var section in report.Sections)
        foreach (var group in section.Groups)
        foreach (var line in group.Lines)
        {
            csv.Append(ReportCsv.Row(section.Title, group.Title, line.AccountCode, line.AccountName,
                ReportCsv.Amount(line.Amount))).Append('\n');
        }
        csv.Append(ReportCsv.Row("TOTAL ASET", null, null, null, ReportCsv.Amount(report.TotalAsset))).Append('\n');
        csv.Append(ReportCsv.Row("TOTAL LIABILITAS", null, null, null, ReportCsv.Amount(report.TotalLiability))).Append('\n');
        csv.Append(ReportCsv.Row("TOTAL EKUITAS", null, null, null, ReportCsv.Amount(report.TotalEquity))).Append('\n');
        csv.Append(ReportCsv.Row("Laba/Rugi Periode Berjalan", null, null, null,
            ReportCsv.Amount(report.CurrentPeriodProfit))).Append('\n');
        csv.Append(ReportCsv.Row("Selisih",
            $"{ReportCsv.Amount(report.Difference)} — {(report.IsBalanced ? "Seimbang" : "TIDAK SEIMBANG — periksa integritas data")}"))
            .Append('\n');
        csv.Append(ReportCsv.Row(null, null,
            $"Tanggal laporan: {LedgerRules.FormatRangeLabel(null, report.AsOfDate)}",
            report.FiscalPeriodName is null ? null : $"Periode: {report.FiscalPeriodName}",
            "Laporan Posisi Keuangan")).Append('\n');

        var asOfPart = report.AsOfDate is DateOnly value ? value.ToString("yyyy-MM-dd") : "akhir";
        return ReportCsv.File(csv.ToString(), $"financial-position_{asOfPart}.csv");
    }

    // ---------- Laporan Laba Rugi ----------

    private static async Task<IResult> GetIncomeStatementAsync(FinancialStatementService statements,
        DateOnly? startDate, DateOnly? endDate, Guid? fiscalPeriodId, CancellationToken ct)
    {
        var (range, error) = await statements.ResolveIncomeRangeAsync(startDate, endDate, fiscalPeriodId, ct);
        if (error is not null) return Invalid(error);
        var response = await statements.GetIncomeStatementAsync(range!, ct);
        return Results.Ok(new ApiResponse<object>(true, "Laporan Laba Rugi.", response));
    }

    private static async Task<IResult> ExportIncomeAsync(FinancialStatementService statements,
        DateOnly? startDate, DateOnly? endDate, Guid? fiscalPeriodId, CancellationToken ct)
    {
        var (range, error) = await statements.ResolveIncomeRangeAsync(startDate, endDate, fiscalPeriodId, ct);
        if (error is not null) return Invalid(error);
        var report = await statements.GetIncomeStatementAsync(range!, ct);

        var csv = new StringBuilder();
        csv.Append(ReportCsv.Row("Bagian", "Kelompok", "Kode Akun", "Nama Akun", "Nilai")).Append('\n');
        foreach (var section in report.Sections)
        {
            foreach (var group in section.Groups)
            foreach (var line in group.Lines)
            {
                csv.Append(ReportCsv.Row(section.Title, group.Title, line.AccountCode, line.AccountName,
                    ReportCsv.Amount(line.Amount))).Append('\n');
            }
            csv.Append(ReportCsv.Row($"TOTAL {section.Title}", null, null, null,
                ReportCsv.Amount(section.Total))).Append('\n');
        }
        csv.Append(ReportCsv.Row("Laba/Rugi Periode Berjalan",
            $"{ReportCsv.Amount(report.Profit)} — {(report.IsProfit ? "Laba" : "Rugi")}", null, null, null))
            .Append('\n');
        csv.Append(ReportCsv.Row(null, null,
            $"Periode: {LedgerRules.FormatRangeLabel(report.StartDate, report.EndDate)}",
            report.FiscalPeriodName is null ? null : $"Periode fiskal: {report.FiscalPeriodName}",
            "Laporan Laba Rugi")).Append('\n');

        var startPart = report.StartDate is DateOnly start ? start.ToString("yyyy-MM-dd") : "awal";
        var endPart = report.EndDate is DateOnly end ? end.ToString("yyyy-MM-dd") : "akhir";
        return ReportCsv.File(csv.ToString(), $"income-statement_{startPart}_{endPart}.csv");
    }

    // ---------- CALK ----------

    private static async Task<IResult> GetNotesAsync(FinancialStatementService statements, DateOnly? reportDate,
        Guid? fiscalPeriodId, CancellationToken ct)
    {
        var (range, error) = await statements.ResolveNotesRangeAsync(reportDate, fiscalPeriodId, ct);
        if (error is not null) return Invalid(error);
        var response = await statements.GetNotesAsync(range!, ct);
        return Results.Ok(new ApiResponse<object>(true, "Catatan atas Laporan Keuangan.", response));
    }

    private static async Task<IResult> GetNoteAsync(Guid id, FinancialStatementService statements,
        FinoraDbContext db, CancellationToken ct)
    {
        var note = await db.FinancialNotes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return note is null
            ? Results.NotFound(new ApiResponse<object>(false, "Catatan tidak ditemukan.", null))
            : Results.Ok(new ApiResponse<object>(true, "Catatan CALK.",
                FinancialStatementService.ToDto(note)));
    }

    private static async Task<IResult> CreateNoteAsync(FinancialStatementService statements, FinoraDbContext db,
        FinancialNoteRequest request, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var userId = CurrentUserId(context);
        var (note, error) = statements.PrepareCreate(request?.Title, request?.Content, userId);
        if (error is not null) return Invalid(error);

        audit.Add(userId, "FinancialNoteCreated", "FinancialNote", note!.Id.ToString(),
            $"Catatan CALK dibuat: {note.Title}.", context);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/financial-statements/notes/{note.Id}",
            new ApiResponse<object>(true, "Catatan CALK dibuat.", FinancialStatementService.ToDto(note)));
    }

    private static async Task<IResult> UpdateNoteAsync(Guid id, FinancialStatementService statements,
        FinoraDbContext db, FinancialNoteRequest request, AuditWriter audit, HttpContext context,
        CancellationToken ct)
    {
        var userId = CurrentUserId(context);
        var (note, error) = statements.PrepareUpdate(id, request?.Title, request?.Content, userId);
        if (error is not null)
            return FinancialStatementService.IsNotFound(error)
                ? Results.NotFound(new ApiResponse<object>(false, error, null))
                : Invalid(error);

        audit.Add(userId, "FinancialNoteUpdated", "FinancialNote", note!.Id.ToString(),
            $"Catatan CALK diperbarui: {note.Title}.", context);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Catatan CALK diperbarui.",
            FinancialStatementService.ToDto(note)));
    }

    private static async Task<IResult> DeleteNoteAsync(Guid id, FinancialStatementService statements,
        FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var userId = CurrentUserId(context);
        var note = statements.PrepareDelete(id);
        if (note is null)
            return Results.NotFound(new ApiResponse<object>(false, "Catatan tidak ditemukan.", null));

        audit.Add(userId, "FinancialNoteDeleted", "FinancialNote", note.Id.ToString(),
            $"Catatan CALK dihapus: {note.Title}.", context);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Catatan CALK dihapus.", new { id = note.Id }));
    }
}
