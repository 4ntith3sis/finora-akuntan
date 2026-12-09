using System.Text;
using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;

namespace Finora.API.Endpoints;

/// <summary>
/// General Ledger (Phase 4 §5 dan §8.1): daftar akun ber saldo, identitas akun, ringkasan saldo,
/// serta mutasi transaksi per akun dengan saldo awal dan saldo berjalan.
/// Semua endpoint READ-ONLY dengan policy Authenticated (Administrator, Accountant, Viewer);
/// tidak ada satu pun endpoint yang mengubah jurnal (Phase 4 §11).
/// </summary>
public static class GeneralLedgerEndpoints
{
    /// <summary>Batas baris ekspor CSV agar tetap aman tanpa pagination (Phase 4 §10).</summary>
    private const int ExportRowLimit = 10000;

    public static void MapGeneralLedgerEndpoints(this WebApplication app)
    {
        var ledger = app.MapGroup("/api/v1/general-ledger").RequireAuthorization("Authenticated");

        ledger.MapGet("/accounts", ListAccountsAsync);
        ledger.MapGet("/accounts/{accountId:guid}", GetAccountAsync);
        ledger.MapGet("/accounts/{accountId:guid}/transactions", GetTransactionsAsync);
        ledger.MapGet("/accounts/{accountId:guid}/transactions/export", ExportTransactionsAsync);
        ledger.MapGet("/accounts/{accountId:guid}/summary", GetSummaryAsync);
    }

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static IResult AccountNotFound() =>
        Results.NotFound(new ApiResponse<object>(false, "Akun tidak ditemukan.", null));

    /// <summary>
    /// Daftar akun dengan saldo awal, mutasi debit/kredit, dan saldo akhir pada rentang laporan.
    /// totalDebit/totalCredit adalah total SELURUH akun pada rentang (bukan hanya halaman ini)
    /// sehingga difference = 0 selalu menjadi cek integritas data yang valid.
    /// </summary>
    private static async Task<IResult> ListAccountsAsync(AccountingReportService reports, DateOnly? startDate,
        DateOnly? endDate, Guid? fiscalPeriodId, string? search, int page = 1, int pageSize = 20,
        string? sort = null, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var (range, error) = await reports.ResolveLedgerRangeAsync(startDate, endDate, fiscalPeriodId, ct);
        if (error is not null) return Invalid(error);

        var result = await reports.GetAccountsPageAsync(range!, search, page, pageSize, sort, ct);
        return Results.Ok(new ApiResponse<object>(true, "Daftar akun General Ledger.", new
        {
            items = result.Items,
            total = result.Total,
            page,
            pageSize,
            period = AccountingReportService.ToPeriodDto(range!),
            totalDebit = result.TotalDebit,
            totalCredit = result.TotalCredit,
            difference = result.TotalDebit - result.TotalCredit
        }));
    }

    /// <summary>Identitas akun untuk context laporan (tanpa saldo — lihat /summary untuk saldo).</summary>
    private static async Task<IResult> GetAccountAsync(Guid accountId, AccountingReportService reports,
        CancellationToken ct)
    {
        var account = await reports.GetAccountInfoAsync(accountId, ct);
        return account is null
            ? AccountNotFound()
            : Results.Ok(new ApiResponse<object>(true, "Detail akun ledger.", account));
    }

    /// <summary>
    /// Mutasi transaksi satu akun dengan saldo awal, total mutasi, dan saldo berjalan per baris.
    /// Urutan: JournalDate → JournalNumber → LineNumber (deterministik, Phase 4 §5.5).
    /// sort: "date" (default, menaik) atau "-date" (menurun) — saldo berjalan selalu dihitung
    /// secara kronologis sehingga tetap bermakna pada kedua arah.
    /// </summary>
    private static async Task<IResult> GetTransactionsAsync(Guid accountId, AccountingReportService reports,
        DateOnly? startDate, DateOnly? endDate, Guid? fiscalPeriodId, string? search, string? journalNumber,
        string? referenceNumber, int page = 1, int pageSize = 20, string? sort = null,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var (range, error) = await reports.ResolveLedgerRangeAsync(startDate, endDate, fiscalPeriodId, ct);
        if (error is not null) return Invalid(error);

        var descending = sort is not null && sort.Trim().StartsWith('-');
        var result = await reports.GetTransactionsAsync(accountId, range!, search, journalNumber, referenceNumber,
            page, pageSize, descending, ct);
        if (result is null) return AccountNotFound();

        var closing = LedgerRules.ClosingBalance(result.OpeningBalance, result.Account.NormalBalance,
            result.TotalDebit, result.TotalCredit);
        return Results.Ok(new ApiResponse<object>(true, "Mutasi transaksi General Ledger.", new
        {
            items = result.Items,
            total = result.Total,
            page,
            pageSize,
            account = result.Account,
            period = AccountingReportService.ToPeriodDto(range!),
            openingBalance = result.OpeningBalance,
            totalDebit = result.TotalDebit,
            totalCredit = result.TotalCredit,
            difference = result.TotalDebit - result.TotalCredit,
            closingBalance = closing
        }));
    }

    /// <summary>Ringkasan saldo satu akun: saldo awal, mutasi, saldo akhir, jumlah transaksi.</summary>
    private static async Task<IResult> GetSummaryAsync(Guid accountId, AccountingReportService reports,
        DateOnly? startDate, DateOnly? endDate, Guid? fiscalPeriodId, CancellationToken ct = default)
    {
        var (range, error) = await reports.ResolveLedgerRangeAsync(startDate, endDate, fiscalPeriodId, ct);
        if (error is not null) return Invalid(error);

        var summary = await reports.GetSummaryAsync(accountId, range!, ct);
        return summary is null
            ? AccountNotFound()
            : Results.Ok(new ApiResponse<object>(true, "Ringkasan saldo akun.", summary));
    }

    /// <summary>
    /// Ekspor CSV mutasi akun dengan filter yang sama dengan tampilan (tanpa pagination,
    /// dibatasi <see cref="ExportRowLimit"/> baris). Encoding UTF-8 dengan BOM agar kompatibel
    /// spreadsheet; otorisasi tetap dijaga policy Authenticated (Phase 4 §10).
    /// </summary>
    private static async Task<IResult> ExportTransactionsAsync(Guid accountId, AccountingReportService reports,
        DateOnly? startDate, DateOnly? endDate, Guid? fiscalPeriodId, string? search, string? journalNumber,
        string? referenceNumber, string? sort = null, CancellationToken ct = default)
    {
        var (range, error) = await reports.ResolveLedgerRangeAsync(startDate, endDate, fiscalPeriodId, ct);
        if (error is not null) return Invalid(error);

        var descending = sort is not null && sort.Trim().StartsWith('-');
        var result = await reports.GetTransactionsAsync(accountId, range!, search, journalNumber, referenceNumber,
            1, ExportRowLimit, descending, ct);
        if (result is null) return AccountNotFound();

        var closing = LedgerRules.ClosingBalance(result.OpeningBalance, result.Account.NormalBalance,
            result.TotalDebit, result.TotalCredit);
        var csv = new StringBuilder();
        csv.Append(ReportCsv.Row("Tanggal", "No. Jurnal", "Deskripsi", "No. Referensi", "Deskripsi Baris",
            "Debit", "Kredit", "Saldo Berjalan", "Status", "ID Jurnal")).Append('\n');
        csv.Append(ReportCsv.Row(range!.StartDate?.ToString("yyyy-MM-dd"), null, "Saldo Awal", null, null, null,
            null, ReportCsv.Amount(result.OpeningBalance), null, null)).Append('\n');
        foreach (var row in result.Items)
        {
            csv.Append(ReportCsv.Row(row.JournalDate.ToString("yyyy-MM-dd"), row.JournalNumber, row.Description,
                row.ReferenceNumber, row.LineDescription, ReportCsv.Amount(row.Debit),
                ReportCsv.Amount(row.Credit), ReportCsv.Amount(row.RunningBalance), row.Status.ToString(),
                row.JournalId.ToString())).Append('\n');
        }
        if (result.Total > result.Items.Count)
        {
            csv.Append(ReportCsv.Row(
                $"Dipotong: menampilkan {result.Items.Count} dari {result.Total} baris (batas export {ExportRowLimit})"))
                .Append('\n');
        }
        csv.Append(ReportCsv.Row(null, null, "Saldo Akhir", null, null, ReportCsv.Amount(result.TotalDebit),
            ReportCsv.Amount(result.TotalCredit), ReportCsv.Amount(closing), null, null)).Append('\n');
        csv.Append(ReportCsv.Row(null, null,
            $"Rentang: {LedgerRules.FormatRangeLabel(range.StartDate, range.EndDate)}",
            range.FiscalPeriodName is null ? null : $"Periode: {range.FiscalPeriodName}")).Append('\n');

        var fileName = $"general-ledger_{ReportCsv.SafeFileNamePart(result.Account.AccountCode)}_" +
            $"{range.StartDate?.ToString("yyyy-MM-dd") ?? "awal"}_{range.EndDate?.ToString("yyyy-MM-dd") ?? "akhir"}.csv";
        return ReportCsv.File(csv.ToString(), fileName);
    }
}
