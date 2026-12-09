using System.Text;
using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;

namespace Finora.API.Endpoints;

/// <summary>
/// Trial Balance / Neraca Saldo (Phase 4 §6 dan §8.2): saldo seluruh akun transaksional pada
/// tanggal/rentang laporan, total debit/kredit, selisih, dan status keseimbangan.
/// Semua endpoint READ-ONLY dengan policy Authenticated; laporan tidak pernah memodifikasi
/// data jurnal dan tidak pernah menyeimbangkan secara otomatis (Phase 4 §6.4).
/// </summary>
public static class TrialBalanceEndpoints
{
    public static void MapTrialBalanceEndpoints(this WebApplication app)
    {
        var trial = app.MapGroup("/api/v1/trial-balance").RequireAuthorization("Authenticated");

        trial.MapGet("", GetTrialBalanceAsync);
        trial.MapGet("/summary", GetSummaryAsync);
        trial.MapGet("/export", ExportCsvAsync);
    }

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    /// <summary>
    /// Baris Trial Balance + total kolom + selisih + status keseimbangan.
    /// includeZeroBalance (default false) menyertakan akun bersaldo nol; accountType menyaring
    /// tipe akun. Tanpa pagination: satu baris per akun, dibatasi ukuran COA.
    /// </summary>
    private static async Task<IResult> GetTrialBalanceAsync(AccountingReportService reports, DateOnly? startDate,
        DateOnly? endDate, DateOnly? asOfDate, Guid? fiscalPeriodId, AccountType? accountType,
        bool includeZeroBalance = false, CancellationToken ct = default)
    {
        var (range, error) = await reports.ResolveTrialBalanceRangeAsync(startDate, endDate, asOfDate,
            fiscalPeriodId, ct);
        if (error is not null) return Invalid(error);

        var data = await reports.GetTrialBalanceAsync(range!, accountType, includeZeroBalance, ct);
        var difference = data.TotalDebit - data.TotalCredit;
        return Results.Ok(new ApiResponse<object>(true, "Trial Balance.", new
        {
            items = data.Items,
            totalDebit = data.TotalDebit,
            totalCredit = data.TotalCredit,
            difference,
            isBalanced = difference == 0m,
            accountCount = data.AccountCount,
            zeroBalanceCount = data.ZeroBalanceCount,
            period = AccountingReportService.ToPeriodDto(range!),
            includeZeroBalance,
            accountType
        }));
    }

    /// <summary>Ringkasan Trial Balance tanpa baris (total, selisih, status keseimbangan, periode).</summary>
    private static async Task<IResult> GetSummaryAsync(AccountingReportService reports, DateOnly? startDate,
        DateOnly? endDate, DateOnly? asOfDate, Guid? fiscalPeriodId, AccountType? accountType,
        bool includeZeroBalance = false, CancellationToken ct = default)
    {
        var (range, error) = await reports.ResolveTrialBalanceRangeAsync(startDate, endDate, asOfDate,
            fiscalPeriodId, ct);
        if (error is not null) return Invalid(error);

        var data = await reports.GetTrialBalanceAsync(range!, accountType, includeZeroBalance, ct);
        var difference = data.TotalDebit - data.TotalCredit;
        return Results.Ok(new ApiResponse<object>(true, "Ringkasan Trial Balance.", new TrialBalanceSummaryDto(
            data.TotalDebit, data.TotalCredit, difference, difference == 0m, data.AccountCount,
            data.ZeroBalanceCount, AccountingReportService.ToPeriodDto(range!))));
    }

    /// <summary>
    /// Ekspor CSV Trial Balance dengan filter yang sama dengan tampilan. Tanpa pagination:
    /// satu baris per akun (dibatasi ukuran COA, bukan transaksi yang dapat tumbuh besar).
    /// Encoding UTF-8 dengan BOM; otorisasi tetap dijaga policy Authenticated (Phase 4 §10).
    /// </summary>
    private static async Task<IResult> ExportCsvAsync(AccountingReportService reports, DateOnly? startDate,
        DateOnly? endDate, DateOnly? asOfDate, Guid? fiscalPeriodId, AccountType? accountType,
        bool includeZeroBalance = false, CancellationToken ct = default)
    {
        var (range, error) = await reports.ResolveTrialBalanceRangeAsync(startDate, endDate, asOfDate,
            fiscalPeriodId, ct);
        if (error is not null) return Invalid(error);

        var data = await reports.GetTrialBalanceAsync(range!, accountType, includeZeroBalance, ct);
        var difference = data.TotalDebit - data.TotalCredit;
        var csv = new StringBuilder();
        csv.Append(ReportCsv.Row("Kode Akun", "Nama Akun", "Tipe Akun", "Saldo Normal", "Debit", "Kredit")).Append('\n');
        foreach (var row in data.Items)
        {
            csv.Append(ReportCsv.Row(row.AccountCode, row.AccountName, row.AccountType.ToString(),
                row.NormalBalance.ToString(), ReportCsv.Amount(row.DebitBalance),
                ReportCsv.Amount(row.CreditBalance))).Append('\n');
        }
        csv.Append(ReportCsv.Row("TOTAL", null, null, null, ReportCsv.Amount(data.TotalDebit),
            ReportCsv.Amount(data.TotalCredit))).Append('\n');
        csv.Append(ReportCsv.Row("Selisih",
            $"{ReportCsv.Amount(difference)} — {(difference == 0m ? "Seimbang" : "TIDAK SEIMBANG — periksa integritas data")}"))
            .Append('\n');
        csv.Append(ReportCsv.Row(null, null,
            $"Rentang: {LedgerRules.FormatRangeLabel(range!.StartDate, range.EndDate)}",
            range.FiscalPeriodName is null ? null : $"Periode: {range.FiscalPeriodName}",
            $"Akun ditampilkan: {data.Items.Count}",
            data.ZeroBalanceCount > 0 ? $"Tanpa saldo: {data.ZeroBalanceCount}" : null)).Append('\n');

        var fileName = $"trial-balance_{range.StartDate?.ToString("yyyy-MM-dd") ?? "awal"}_" +
            $"{range.EndDate?.ToString("yyyy-MM-dd") ?? "akhir"}.csv";
        return ReportCsv.File(csv.ToString(), fileName);
    }
}
