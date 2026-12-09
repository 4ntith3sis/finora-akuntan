using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Laporan subledger (Phase 7 §9–§10): aging AR/AP dengan ReportDate eksplisit, dan
/// rekonsiliasi subledger ↔ General Ledger. Seluruh angka dihitung di database
/// (GROUP BY / agregasi bersyarat — tanpa memuat seluruh transaksi ke memori, §16).
/// Rekonsiliasi TIDAK pernah mengubah angka: selisih ditampilkan apa adanya (§9.3);
/// peninjauannya tercatat sebagai AR/APReconciliationReviewed (§14).
/// </summary>
public static class ArApReportEndpoints
{
    public static void MapArApReportEndpoints(this WebApplication app)
    {
        var reports = app.MapGroup("/api/v1/reports").RequireAuthorization("Authenticated");
        reports.MapGet("/ar-aging", ArAgingAsync);
        reports.MapGet("/ap-aging", ApAgingAsync);
        reports.MapGet("/ar-reconciliation", ArReconciliationAsync);
        reports.MapGet("/ap-reconciliation", ApReconciliationAsync);
    }

    private static DateOnly DefaultReportDate => DateOnly.FromDateTime(DateTime.UtcNow);

    // ---------- Aging (§10) ----------

    private static Task<IResult> ArAgingAsync(FinoraDbContext db, DateOnly? reportDate, Guid? customerId,
        int page = 1, int pageSize = 50, CancellationToken ct = default) =>
        AgingAsync(db, "AR", reportDate, customerId, page, pageSize, ct);

    private static Task<IResult> ApAgingAsync(FinoraDbContext db, DateOnly? reportDate, Guid? supplierId,
        int page = 1, int pageSize = 50, CancellationToken ct = default) =>
        AgingAsync(db, "AP", reportDate, supplierId, page, pageSize, ct);

    /// <summary>
    /// Aging per pelanggan/pemasok. Hanya transaksi berjalan dengan outstanding &gt; 0;
    /// kategori = batas -30/-60/-90 hari dari ReportDate (jatuh tempo tepat pada ReportDate
    /// masih "Belum Jatuh Tempo"). Totals dihitung atas SELURUH hasil filter (bukan halaman).
    /// </summary>
    private static async Task<IResult> AgingAsync(FinoraDbContext db, string kind, DateOnly? reportDate,
        Guid? partyId, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        // ReportDate eksplisit dari pengguna; default hari ini selalu diekspresikan kembali (§10.2).
        var report = reportDate ?? DefaultReportDate;
        var b30 = report.AddDays(-30);
        var b60 = report.AddDays(-60);
        var b90 = report.AddDays(-90);

        var isAr = kind == "AR";
        IQueryable<Receivable> receivableQuery = null!;
        IQueryable<Payable> payableQuery = null!;
        var hasParty = partyId.HasValue;

        if (isAr)
        {
            var query = db.Receivables.AsNoTracking()
                .Where(x => (x.Status == SubledgerStatus.Open || x.Status == SubledgerStatus.PartiallyPaid) &&
                    x.OutstandingAmount > 0m);
            if (hasParty) query = query.Where(x => x.CustomerId == partyId!.Value);
            receivableQuery = query;
        }
        else
        {
            var query = db.Payables.AsNoTracking()
                .Where(x => (x.Status == SubledgerStatus.Open || x.Status == SubledgerStatus.PartiallyPaid) &&
                    x.OutstandingAmount > 0m);
            if (hasParty) query = query.Where(x => x.SupplierId == partyId!.Value);
            payableQuery = query;
        }

        AgingTotalsDto totals;
        List<AgingRowDto> items;
        if (isAr)
        {
            var raw = receivableQuery;
            var totalsRow = await raw.GroupBy(_ => 1).Select(g => new AgingRawTotals(
                g.Count(),
                g.Sum(x => x.OutstandingAmount),
                g.Sum(x => x.DueDate >= report ? x.OutstandingAmount : 0m),
                g.Sum(x => x.DueDate >= b30 && x.DueDate < report ? x.OutstandingAmount : 0m),
                g.Sum(x => x.DueDate >= b60 && x.DueDate < b30 ? x.OutstandingAmount : 0m),
                g.Sum(x => x.DueDate >= b90 && x.DueDate < b60 ? x.OutstandingAmount : 0m),
                g.Sum(x => x.DueDate < b90 ? x.OutstandingAmount : 0m))).FirstOrDefaultAsync(ct);
            totals = ToTotals(totalsRow);
            items = await raw
                .GroupBy(x => new { x.CustomerId, Code = x.Customer!.CustomerCode, Name = x.Customer!.Name })
                .OrderBy(g => g.Key.Code)
                .Skip((page - 1) * pageSize).Take(pageSize)
                .Select(g => new AgingRowDto(
                    g.Key.CustomerId,
                    g.Key.Code,
                    g.Key.Name,
                    g.Sum(x => x.DueDate >= report ? x.OutstandingAmount : 0m),
                    g.Sum(x => x.DueDate >= b30 && x.DueDate < report ? x.OutstandingAmount : 0m),
                    g.Sum(x => x.DueDate >= b60 && x.DueDate < b30 ? x.OutstandingAmount : 0m),
                    g.Sum(x => x.DueDate >= b90 && x.DueDate < b60 ? x.OutstandingAmount : 0m),
                    g.Sum(x => x.DueDate < b90 ? x.OutstandingAmount : 0m),
                    g.Sum(x => x.OutstandingAmount),
                    g.Sum(x => x.DueDate < report ? x.OutstandingAmount : 0m),
                    g.Count()))
                .ToListAsync(ct);
        }
        else
        {
            var raw = payableQuery;
            var totalsRow = await raw.GroupBy(_ => 1).Select(g => new AgingRawTotals(
                g.Count(),
                g.Sum(x => x.OutstandingAmount),
                g.Sum(x => x.DueDate >= report ? x.OutstandingAmount : 0m),
                g.Sum(x => x.DueDate >= b30 && x.DueDate < report ? x.OutstandingAmount : 0m),
                g.Sum(x => x.DueDate >= b60 && x.DueDate < b30 ? x.OutstandingAmount : 0m),
                g.Sum(x => x.DueDate >= b90 && x.DueDate < b60 ? x.OutstandingAmount : 0m),
                g.Sum(x => x.DueDate < b90 ? x.OutstandingAmount : 0m))).FirstOrDefaultAsync(ct);
            totals = ToTotals(totalsRow);
            items = await raw
                .GroupBy(x => new { x.SupplierId, Code = x.Supplier!.SupplierCode, Name = x.Supplier!.Name })
                .OrderBy(g => g.Key.Code)
                .Skip((page - 1) * pageSize).Take(pageSize)
                .Select(g => new AgingRowDto(
                    g.Key.SupplierId,
                    g.Key.Code,
                    g.Key.Name,
                    g.Sum(x => x.DueDate >= report ? x.OutstandingAmount : 0m),
                    g.Sum(x => x.DueDate >= b30 && x.DueDate < report ? x.OutstandingAmount : 0m),
                    g.Sum(x => x.DueDate >= b60 && x.DueDate < b30 ? x.OutstandingAmount : 0m),
                    g.Sum(x => x.DueDate >= b90 && x.DueDate < b60 ? x.OutstandingAmount : 0m),
                    g.Sum(x => x.DueDate < b90 ? x.OutstandingAmount : 0m),
                    g.Sum(x => x.OutstandingAmount),
                    g.Sum(x => x.DueDate < report ? x.OutstandingAmount : 0m),
                    g.Count()))
                .ToListAsync(ct);
        }

        // Pagination konsisten dengan daftar lain (§11.6): total = jumlah pihak (group),
        // bukan jumlah transaksi — totals tetap mencakup SELURUH hasil filter.
        var total = isAr
            ? await receivableQuery.GroupBy(x => x.CustomerId).CountAsync(ct)
            : await payableQuery.GroupBy(x => x.SupplierId).CountAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, $"Laporan aging {kind}.",
            new { kind, reportDate = report, partyId, items, totals, page, pageSize, total }));
    }

    /// <summary>Agregasi mentah satu laporan aging (diproyeksikan langsung dari GROUP BY di database).</summary>
    private sealed record AgingRawTotals(int ItemCount, decimal Total, decimal NotDue,
        decimal Days1To30, decimal Days31To60, decimal Days61To90, decimal Over90);

    private static AgingTotalsDto ToTotals(AgingRawTotals? row) => row is null
        ? new AgingTotalsDto(0, 0m, 0m, 0m, 0m, 0m, 0m, 0m)
        : new AgingTotalsDto(row.ItemCount, row.NotDue, row.Days1To30, row.Days31To60, row.Days61To90,
            row.Over90, row.Total, row.Total - row.NotDue);

    // ---------- Rekonsiliasi subledger ↔ GL (§9) ----------

    private static async Task<IResult> ArReconciliationAsync(FinoraDbContext db,
        AccountingReportService reports, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var result = await BuildReconciliationAsync(db, reports, isAr: true, ct);
        audit.Add(CurrentUserId(context), "ARReconciliationReviewed", "ReconciliationReport", null,
            $"Rekonsiliasi AR ditinjau: subledger Rp{result.Totals.TotalOutstanding:N2}, " +
            $"GL Rp{result.Totals.TotalGlBalance:N2}, selisih Rp{result.Totals.TotalDifference:N2}.",
            context);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Rekonsiliasi AR.", result));
    }

    private static async Task<IResult> ApReconciliationAsync(FinoraDbContext db,
        AccountingReportService reports, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var result = await BuildReconciliationAsync(db, reports, isAr: false, ct);
        audit.Add(CurrentUserId(context), "APReconciliationReviewed", "ReconciliationReport", null,
            $"Rekonsiliasi AP ditinjau: subledger Rp{result.Totals.TotalOutstanding:N2}, " +
            $"GL Rp{result.Totals.TotalGlBalance:N2}, selisih Rp{result.Totals.TotalDifference:N2}.",
            context);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Rekonsiliasi AP.", result));
    }

    private static Guid? CurrentUserId(HttpContext context) =>
        Guid.TryParse(context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,
            out var id) ? id : null;

    /// <summary>
    /// Rekonsiliasi KEADAAN-SAADINI (tanpa tanggal): total outstanding subledger per akun
    /// vs saldo GL akun tersebut dari seluruh jurnal non-Draft. Set akun = akun piutang/utang
    /// yang direferensikan transaksi subledger ∪ pemetaan akun pada pelanggan/pemasok.
    /// Selisih = Subledger − GL, ditampilkan apa adanya — tidak pernah disesuaikan (§9.3).
    /// </summary>
    private static async Task<ReconciliationReportDto> BuildReconciliationAsync(FinoraDbContext db,
        AccountingReportService reports, bool isAr, CancellationToken ct)
    {
        var kind = isAr ? "AR" : "AP";
        List<Guid> accountIds;
        if (isAr)
        {
            var fromTransactions = await db.Receivables.AsNoTracking()
                .Select(x => x.ReceivableAccountId).Distinct().ToListAsync(ct);
            var fromCustomers = await db.Customers.AsNoTracking()
                .Where(x => x.ReceivableAccountId != null)
                .Select(x => x.ReceivableAccountId!.Value).Distinct().ToListAsync(ct);
            accountIds = fromTransactions.Concat(fromCustomers).Distinct().ToList();
        }
        else
        {
            var fromTransactions = await db.Payables.AsNoTracking()
                .Select(x => x.PayableAccountId).Distinct().ToListAsync(ct);
            var fromSuppliers = await db.Suppliers.AsNoTracking()
                .Where(x => x.PayableAccountId != null)
                .Select(x => x.PayableAccountId!.Value).Distinct().ToListAsync(ct);
            accountIds = fromTransactions.Concat(fromSuppliers).Distinct().ToList();
        }

        if (accountIds.Count == 0)
        {
            return new ReconciliationReportDto(kind, [],
                new ReconciliationTotalsDto(0, 0m, 0m, 0m));
        }

        // Sisi GL: mutasi seluruh jurnal non-Draft pada akun subledger (start/end null = tanpa batas).
        var movements = await reports.GetMovementsAsync(null, null, accountIds, ct);

        // Sisi subledger: outstanding tersimpan (Draft & Reversed gugur — keduanya tanpa saldo).
        // Tabel subledger mengikuti jenis laporan: Receivables untuk AR, Payables untuk AP.
        Dictionary<Guid, (decimal Outstanding, int Count)> subledger;
        if (isAr)
        {
            subledger = await db.Receivables.AsNoTracking()
                .Where(x => accountIds.Contains(x.ReceivableAccountId) &&
                    x.Status != SubledgerStatus.Draft && x.Status != SubledgerStatus.Reversed)
                .GroupBy(x => x.ReceivableAccountId)
                .Select(g => new { AccountId = g.Key, Outstanding = g.Sum(x => x.OutstandingAmount), Count = g.Count() })
                .ToDictionaryAsync(x => x.AccountId, x => (x.Outstanding, x.Count), ct);
        }
        else
        {
            subledger = await db.Payables.AsNoTracking()
                .Where(x => accountIds.Contains(x.PayableAccountId) &&
                    x.Status != SubledgerStatus.Draft && x.Status != SubledgerStatus.Reversed)
                .GroupBy(x => x.PayableAccountId)
                .Select(g => new { AccountId = g.Key, Outstanding = g.Sum(x => x.OutstandingAmount), Count = g.Count() })
                .ToDictionaryAsync(x => x.AccountId, x => (x.Outstanding, x.Count), ct);
        }

        var accounts = await db.Accounts.AsNoTracking()
            .Where(x => accountIds.Contains(x.Id))
            .OrderBy(x => x.AccountCode)
            .Select(x => new { x.Id, x.AccountCode, x.AccountName, x.NormalBalance })
            .ToListAsync(ct);

        var rows = new List<ReconciliationAccountDto>(accounts.Count);
        foreach (var account in accounts)
        {
            var movement = movements.TryGetValue(account.Id, out var value)
                ? value
                : default(AccountingReportService.AccountMovement);
            var glBalance = LedgerRules.SignedBalance(account.NormalBalance, movement.Debit, movement.Credit);
            var outstanding = subledger.TryGetValue(account.Id, out var sub) ? sub.Outstanding : 0m;
            var count = subledger.TryGetValue(account.Id, out var sub2) ? sub2.Count : 0;
            rows.Add(new ReconciliationAccountDto(account.Id, account.AccountCode, account.AccountName,
                outstanding, glBalance, outstanding - glBalance, count));
        }

        var totals = new ReconciliationTotalsDto(rows.Count,
            rows.Sum(x => x.SubledgerOutstanding),
            rows.Sum(x => x.GlBalance),
            rows.Sum(x => x.Difference));
        return new ReconciliationReportDto(kind, rows, totals);
    }
}
