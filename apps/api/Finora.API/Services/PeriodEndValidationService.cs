using System.Security.Cryptography;
using System.Text;
using Finora.API.Contracts;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Services;

/// <summary>
/// Mesin validasi tutup buku milik backend (Phase 10). Seluruh angka, status, dan pesan
/// dihasilkan di server dari data akuntansi yang sama dengan GL/TB/laporan keuangan.
/// Client tidak pernah mengirim hasil validasi. Method <see cref="ComputeAsync"/> hanya
/// membaca; penyimpanan snapshot dilakukan endpoint di dalam transaksi penutupan.
/// </summary>
public sealed class PeriodEndValidationService(FinoraDbContext db, AccountingReportService reports,
    FinancialStatementService statements)
{
    public sealed record DraftItem(string AreaCode, string AreaName, PeriodChecklistStatus Status, bool IsBlocker,
        string ActualValue, string ExpectedValue, decimal? Difference, string Message, string? Reference,
        int SortOrder);

    public sealed record ValidationRun(PeriodValidationOverallStatus OverallStatus, List<DraftItem> Items,
        string DataHash);

    public sealed record ProfitLine(Guid AccountId, string AccountCode, string AccountName, AccountType AccountType,
        decimal SignedBalance);

    public sealed record ProfitComputation(decimal Revenue, decimal Expense, decimal NetProfit, List<ProfitLine> Lines);

    public async Task<ValidationRun> ComputeAsync(FiscalPeriod period, bool isYearEnd, CancellationToken ct)
    {
        var items = new List<DraftItem>
        {
            await GeneralJournalAsync(period, ct),
            await CashBankAsync(period, ct),
            await ReceivableAsync(period, ct),
            await PayableAsync(period, ct),
            await SalesPurchaseAsync(period, ct),
            await FixedAssetsAsync(period, ct),
            await TrialBalanceAsync(period, ct),
            await FinancialStatementsAsync(period, ct)
        };

        if (isYearEnd)
        {
            items.Add(await MonthlyClosedAsync(period, ct));
            items.Add(await ClosingAccountAsync(ct));
        }

        var overall = PeriodEndRules.Overall(items.Select(x => (x.Status, x.IsBlocker)));
        var hashInput = string.Join("\n", items.Select(x =>
            $"{x.AreaCode}|{x.Status}|{x.ActualValue}|{x.Difference}|{x.Reference}"));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput))).ToLowerInvariant();
        return new ValidationRun(overall, items, hash);
    }

    private async Task<DraftItem> GeneralJournalAsync(FiscalPeriod period, CancellationToken ct)
    {
        var journals = await db.JournalEntries.AsNoTracking()
            .Where(x => x.JournalDate >= period.StartDate && x.JournalDate <= period.EndDate)
            .Select(x => new { x.Id, x.JournalNumber, x.Status, x.TotalDebit, x.TotalCredit })
            .ToListAsync(ct);
        var lineTotals = await db.JournalLines.AsNoTracking()
            .Where(x => x.JournalEntry!.JournalDate >= period.StartDate && x.JournalEntry!.JournalDate <= period.EndDate)
            .GroupBy(x => x.JournalEntryId)
            .Select(g => new { JournalId = g.Key, Debit = g.Sum(x => x.Debit), Credit = g.Sum(x => x.Credit) })
            .ToDictionaryAsync(x => x.JournalId, x => (x.Debit, x.Credit), ct);

        var unbalanced = new List<string>();
        var unbalancedAmount = 0m;
        foreach (var journal in journals.Where(x => x.Status != JournalStatus.Draft))
        {
            var lines = lineTotals.GetValueOrDefault(journal.Id);
            var difference = Math.Abs(journal.TotalDebit - journal.TotalCredit) +
                Math.Abs(lines.Debit - lines.Credit);
            if (difference != 0m)
            {
                unbalanced.Add(journal.JournalNumber);
                unbalancedAmount += difference;
            }
        }

        var draftCount = journals.Count(x => x.Status == JournalStatus.Draft);
        var postedCount = journals.Count(x => x.Status != JournalStatus.Draft);
        if (unbalanced.Count > 0)
            return Item("A", "Jurnal Umum", PeriodChecklistStatus.Failed, true,
                $"{unbalanced.Count} jurnal tidak seimbang dari {postedCount} jurnal non-Draft",
                "0 jurnal tidak seimbang", unbalancedAmount,
                "Terdapat jurnal non-Draft yang total debit/kredit atau barisnya tidak seimbang.",
                Reference(unbalanced), 1);
        if (draftCount > 0)
            return Item("A", "Jurnal Umum", PeriodChecklistStatus.Warning, false,
                $"{postedCount} jurnal non-Draft; {draftCount} jurnal masih Draft", "Semua jurnal sudah Posted atau Reversed", null,
                "Jurnal Draft tidak memblokir penutupan, tetapi jurnal penyesuaian harus diposting sebelum laporan final.",
                null, 1);
        return Item("A", "Jurnal Umum", PeriodChecklistStatus.Passed, true,
            $"{postedCount} jurnal non-Draft seimbang", "Semua jurnal seimbang", 0m,
            "Tidak ada jurnal tidak seimbang pada periode ini.", null, 1);
    }

    private async Task<DraftItem> CashBankAsync(FiscalPeriod period, CancellationToken ct)
    {
        var reconciliations = await db.BankReconciliations.AsNoTracking()
            .Where(x => x.PeriodStart <= period.EndDate && x.PeriodEnd >= period.StartDate)
            .Select(x => new { x.Id, x.BankAccountId, x.OpeningBalance, x.ClosingBalance, x.Status })
            .ToListAsync(ct);
        var movements = await db.StatementLines.AsNoTracking()
            .Where(x => x.Reconciliation!.PeriodStart <= period.EndDate &&
                x.Reconciliation.PeriodEnd >= period.StartDate)
            .GroupBy(x => x.ReconciliationId)
            .Select(g => new { ReconciliationId = g.Key, Debit = g.Sum(x => x.Debit), Credit = g.Sum(x => x.Credit) })
            .ToDictionaryAsync(x => x.ReconciliationId, x => x.Credit - x.Debit, ct);

        var completed = reconciliations.Where(x => x.Status == ReconciliationStatus.Completed).ToList();
        var inconsistent = completed.Where(x =>
        {
            var movement = movements.GetValueOrDefault(x.Id);
            return x.OpeningBalance + movement != x.ClosingBalance;
        }).ToList();
        var incomplete = reconciliations.Count(x => x.Status != ReconciliationStatus.Completed);
        if (inconsistent.Count > 0)
            return Item("B", "Kas & Bank / Rekonsiliasi Bank", PeriodChecklistStatus.Failed, true,
                $"{inconsistent.Count} rekonsiliasi selesai tidak konsisten", "0 rekonsiliasi tidak konsisten",
                inconsistent.Count, "Saldo statement tidak sama dengan saldo awal ditambah mutasi baris statement.",
                Reference(inconsistent.Select(x => x.Id.ToString("N")[..8])), 2);
        if (incomplete > 0)
            return Item("B", "Kas & Bank / Rekonsiliasi Bank", PeriodChecklistStatus.Warning, false,
                $"{reconciliations.Count - incomplete} selesai; {incomplete} belum selesai",
                "Semua rekonsiliasi yang relevan selesai", incomplete,
                "Rekonsiliasi yang belum selesai perlu ditinjau sebelum laporan final.", null, 2);
        return Item("B", "Kas & Bank / Rekonsiliasi Bank", PeriodChecklistStatus.Passed, true,
            $"{reconciliations.Count} rekonsiliasi relevan selesai/valid", "Tidak ada selisih rekonsiliasi", 0m,
            reconciliations.Count == 0
                ? "Tidak ada rekonsiliasi bank pada periode ini."
                : "Semua rekonsiliasi bank pada periode ini konsisten.", null, 2);
    }

    private async Task<DraftItem> ReceivableAsync(FiscalPeriod period, CancellationToken ct)
    {
        var rows = await db.Receivables.AsNoTracking()
            .Where(x => x.TransactionDate <= period.EndDate)
            .Select(x => new { x.ReceivableNumber, x.ReceivableAccountId, x.Status, x.OutstandingAmount })
            .ToListAsync(ct);
        var mappings = await db.Customers.AsNoTracking().Where(x => x.ReceivableAccountId != null)
            .Select(x => x.ReceivableAccountId!.Value).Distinct().ToListAsync(ct);
        var accountIds = rows.Select(x => x.ReceivableAccountId).Concat(mappings).Distinct().ToList();
        if (accountIds.Count == 0)
            return Item("C", "Piutang Usaha (AR)", PeriodChecklistStatus.Passed, true, "Tidak ada akun piutang",
                "Subledger AR = Buku Besar", 0m, "Tidak ada subledger piutang yang perlu direkonsiliasi.", null, 3);

        var movements = await reports.GetMovementsAsync(null, period.EndDate, accountIds, ct);
        var accounts = await db.Accounts.AsNoTracking().Where(x => accountIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var subledger = rows
            .Where(x => x.Status != SubledgerStatus.Draft && x.Status != SubledgerStatus.Reversed)
            .GroupBy(x => x.ReceivableAccountId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.OutstandingAmount));
        var draftCount = rows.Count(x => x.Status == SubledgerStatus.Draft);
        var reversedWithOutstanding = rows
            .Where(x => x.Status == SubledgerStatus.Reversed && x.OutstandingAmount != 0m)
            .Select(x => x.ReceivableNumber).ToList();

        var differences = new List<(string Code, decimal Difference)>();
        foreach (var accountId in accountIds)
        {
            if (!accounts.TryGetValue(accountId, out var account)) continue;
            var movement = movements.GetValueOrDefault(accountId);
            var gl = LedgerRules.SignedBalance(account.NormalBalance, movement.Debit, movement.Credit);
            var difference = subledger.GetValueOrDefault(accountId) - gl;
            if (difference != 0m) differences.Add((account.AccountCode, difference));
        }
        if (reversedWithOutstanding.Count > 0)
            return Item("C", "Piutang Usaha (AR)", PeriodChecklistStatus.Failed, true,
                $"{reversedWithOutstanding.Count} AR Reversed masih memiliki outstanding",
                "AR Reversed memiliki outstanding nol", reversedWithOutstanding.Count,
                "Piutang yang sudah reversed tidak boleh memiliki outstanding; koreksi data sebelum penutupan.",
                Reference(reversedWithOutstanding), 3);
        if (differences.Count > 0)
            return Item("C", "Piutang Usaha (AR)", PeriodChecklistStatus.Failed, true,
                $"{differences.Count} akun berselisih", "Subledger AR = Buku Besar",
                differences.Sum(x => Math.Abs(x.Difference)),
                "Total outstanding subledger piutang tidak sama dengan saldo buku besar akun piutang.",
                Reference(differences.Select(x => x.Code)), 3);
        if (draftCount > 0)
            return Item("C", "Piutang Usaha (AR)", PeriodChecklistStatus.Warning, false,
                $"{subledger.Count} akun cocok; {draftCount} AR Draft", "Subledger AR = Buku Besar; tidak ada Draft",
                draftCount, "Terdapat piutang Draft yang belum diposting; draft tidak memengaruhi Buku Besar tetapi perlu ditinjau.",
                null, 3);
        return Item("C", "Piutang Usaha (AR)", PeriodChecklistStatus.Passed, true,
            $"{subledger.Count} akun piutang cocok", "Subledger AR = Buku Besar", 0m,
            "Outstanding piutang sama dengan saldo buku besar per akhir periode.", null, 3);
    }

    private async Task<DraftItem> PayableAsync(FiscalPeriod period, CancellationToken ct)
    {
        var rows = await db.Payables.AsNoTracking()
            .Where(x => x.TransactionDate <= period.EndDate)
            .Select(x => new { x.PayableNumber, x.PayableAccountId, x.Status, x.OutstandingAmount })
            .ToListAsync(ct);
        var mappings = await db.Suppliers.AsNoTracking().Where(x => x.PayableAccountId != null)
            .Select(x => x.PayableAccountId!.Value).Distinct().ToListAsync(ct);
        var accountIds = rows.Select(x => x.PayableAccountId).Concat(mappings).Distinct().ToList();
        if (accountIds.Count == 0)
            return Item("D", "Utang Usaha (AP)", PeriodChecklistStatus.Passed, true, "Tidak ada akun utang",
                "Subledger AP = Buku Besar", 0m, "Tidak ada subledger utang yang perlu direkonsiliasi.", null, 4);

        var movements = await reports.GetMovementsAsync(null, period.EndDate, accountIds, ct);
        var accounts = await db.Accounts.AsNoTracking().Where(x => accountIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var subledger = rows
            .Where(x => x.Status != SubledgerStatus.Draft && x.Status != SubledgerStatus.Reversed)
            .GroupBy(x => x.PayableAccountId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.OutstandingAmount));
        var draftCount = rows.Count(x => x.Status == SubledgerStatus.Draft);
        var reversedWithOutstanding = rows
            .Where(x => x.Status == SubledgerStatus.Reversed && x.OutstandingAmount != 0m)
            .Select(x => x.PayableNumber).ToList();

        var differences = new List<(string Code, decimal Difference)>();
        foreach (var accountId in accountIds)
        {
            if (!accounts.TryGetValue(accountId, out var account)) continue;
            var movement = movements.GetValueOrDefault(accountId);
            var gl = LedgerRules.SignedBalance(account.NormalBalance, movement.Debit, movement.Credit);
            var difference = subledger.GetValueOrDefault(accountId) - gl;
            if (difference != 0m) differences.Add((account.AccountCode, difference));
        }
        if (reversedWithOutstanding.Count > 0)
            return Item("D", "Utang Usaha (AP)", PeriodChecklistStatus.Failed, true,
                $"{reversedWithOutstanding.Count} AP Reversed masih memiliki outstanding",
                "AP Reversed memiliki outstanding nol", reversedWithOutstanding.Count,
                "Utang yang sudah reversed tidak boleh memiliki outstanding; koreksi data sebelum penutupan.",
                Reference(reversedWithOutstanding), 4);
        if (differences.Count > 0)
            return Item("D", "Utang Usaha (AP)", PeriodChecklistStatus.Failed, true,
                $"{differences.Count} akun berselisih", "Subledger AP = Buku Besar",
                differences.Sum(x => Math.Abs(x.Difference)),
                "Total outstanding subledger utang tidak sama dengan saldo buku besar akun utang.",
                Reference(differences.Select(x => x.Code)), 4);
        if (draftCount > 0)
            return Item("D", "Utang Usaha (AP)", PeriodChecklistStatus.Warning, false,
                $"{subledger.Count} akun cocok; {draftCount} AP Draft", "Subledger AP = Buku Besar; tidak ada Draft",
                draftCount, "Terdapat utang Draft yang belum diposting; draft tidak memengaruhi Buku Besar tetapi perlu ditinjau.",
                null, 4);
        return Item("D", "Utang Usaha (AP)", PeriodChecklistStatus.Passed, true,
            $"{subledger.Count} akun utang cocok", "Subledger AP = Buku Besar", 0m,
            "Outstanding utang sama dengan saldo buku besar per akhir periode.", null, 4);
    }

    private async Task<DraftItem> SalesPurchaseAsync(FiscalPeriod period, CancellationToken ct)
    {
        var sales = await db.SalesInvoices.AsNoTracking()
            .Where(x => x.InvoiceDate >= period.StartDate && x.InvoiceDate <= period.EndDate)
            .Select(x => new { x.InvoiceNumber, x.Status, x.TotalAmount, x.ReceivableId, x.JournalEntryId })
            .ToListAsync(ct);
        var purchases = await db.PurchaseInvoices.AsNoTracking()
            .Where(x => x.InvoiceDate >= period.StartDate && x.InvoiceDate <= period.EndDate)
            .Select(x => new { x.InvoiceNumber, x.Status, x.TotalAmount, x.PayableId, x.JournalEntryId })
            .ToListAsync(ct);

        var salesDraft = sales.Count(x => x.Status == InvoiceStatus.Draft);
        var purchaseDraft = purchases.Count(x => x.Status == InvoiceStatus.Draft);
        var brokenSales = sales.Where(x => x.Status == InvoiceStatus.Posted &&
            (x.ReceivableId is null || x.JournalEntryId is null)).Select(x => x.InvoiceNumber).ToList();
        var brokenPurchases = purchases.Where(x => x.Status == InvoiceStatus.Posted &&
            (x.PayableId is null || x.JournalEntryId is null)).Select(x => x.InvoiceNumber).ToList();
        var broken = brokenSales.Concat(brokenPurchases).ToList();
        if (broken.Count > 0)
            return Item("E", "Penjualan & Pembelian", PeriodChecklistStatus.Failed, true,
                $"{broken.Count} faktur Posted tanpa subledger/jurnal", "Semua faktur Posted terhubung lengkap", broken.Count,
                "Faktur Posted wajib memiliki subledger dan jurnal Posted yang terhubung.", Reference(broken), 5);
        if (salesDraft + purchaseDraft > 0)
            return Item("E", "Penjualan & Pembelian", PeriodChecklistStatus.Warning, false,
                $"{sales.Count + purchases.Count} faktur; {salesDraft + purchaseDraft} Draft",
                "Semua faktur periode sudah Posted atau Reversed", salesDraft + purchaseDraft,
                "Faktur Draft tidak memblokir penutupan tetapi belum memengaruhi laporan.", null, 5);
        return Item("E", "Penjualan & Pembelian", PeriodChecklistStatus.Passed, true,
            $"{sales.Count + purchases.Count} faktur terhubung lengkap", "Semua faktur Posted terhubung lengkap", 0m,
            "Tidak ada faktur Posted yang kehilangan subledger atau jurnal.", null, 5);
    }

    private async Task<DraftItem> FixedAssetsAsync(FiscalPeriod period, CancellationToken ct)
    {
        var assets = await db.FixedAssets.AsNoTracking()
            .Where(x => x.AcquisitionDate <= period.EndDate)
            .Select(x => new
            {
                x.Id, x.AssetCode, x.Status, x.AcquisitionDate, x.CapitalizationDate,
                x.CapitalizationJournalId, x.AcquisitionCost, x.ResidualValue,
                x.AssetAccountId, x.AccumulatedDepreciationAccountId,
                DisposalDate = x.Disposal == null ? (DateOnly?)null : x.Disposal.DisposalDate
            })
            .ToListAsync(ct);
        var schedules = await db.DepreciationSchedules.AsNoTracking()
            .Where(x => x.PeriodDate >= period.StartDate && x.PeriodDate <= period.EndDate)
            .Select(x => new { x.AssetId, x.PeriodDate, x.Status, x.JournalEntryId })
            .ToListAsync(ct);
        var disposals = await db.FixedAssetDisposals.AsNoTracking()
            .Where(x => x.DisposalDate >= period.StartDate && x.DisposalDate <= period.EndDate)
            .Select(x => new { x.AssetId, x.DisposalDate, x.JournalEntryId })
            .ToListAsync(ct);
        var lateSchedules = await db.DepreciationSchedules.AsNoTracking()
            .Where(x => x.Asset!.Disposal != null && x.PeriodDate > x.Asset.Disposal.DisposalDate)
            .Select(x => new { x.Asset!.AssetCode, x.PeriodDate })
            .ToListAsync(ct);

        var brokenSchedules = schedules.Count(x => x.Status == DepreciationScheduleStatus.Posted && x.JournalEntryId is null);
        var brokenCapitalizations = assets.Count(x => x.Status != FixedAssetStatus.Draft &&
            x.CapitalizationDate is not null && x.CapitalizationJournalId is null);
        var brokenDisposals = disposals.Count(x => x.JournalEntryId == Guid.Empty);
        var pendingCapitalizations = assets.Count(x => x.Status == FixedAssetStatus.Draft);
        var pendingSchedules = schedules.Count(x => x.Status == DepreciationScheduleStatus.Unposted);

        var registerAssets = assets.Where(x => x.CapitalizationDate is not null &&
            x.CapitalizationDate <= period.EndDate && x.Status != FixedAssetStatus.Draft &&
            x.Status != FixedAssetStatus.Reversed && (x.DisposalDate is null || x.DisposalDate > period.EndDate)).ToList();
        var accumulated = await FixedAssetShared.LoadAccumulatedAsync(db, registerAssets.Select(x => x.Id).ToList(),
            period.EndDate, ct);
        var overDepreciated = registerAssets.Where(x =>
            accumulated.GetValueOrDefault(x.Id) > x.AcquisitionCost - x.ResidualValue).ToList();
        var accountIds = registerAssets.SelectMany(x => new[] { x.AssetAccountId, x.AccumulatedDepreciationAccountId })
            .Distinct().ToList();
        var accounts = accountIds.Count == 0
            ? new Dictionary<Guid, Account>()
            : await db.Accounts.AsNoTracking().Where(x => accountIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
        var movements = accountIds.Count == 0
            ? new Dictionary<Guid, AccountingReportService.AccountMovement>()
            : await reports.GetMovementsAsync(null, period.EndDate, accountIds, ct);
        var registerCostByAccount = registerAssets.GroupBy(x => x.AssetAccountId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.AcquisitionCost));
        var registerAccumulatedByAccount = registerAssets.GroupBy(x => x.AccumulatedDepreciationAccountId)
            .ToDictionary(g => g.Key, g => g.Sum(x => accumulated.GetValueOrDefault(x.Id)));
        var reconciliation = new List<(string Code, decimal Difference)>();
        foreach (var (accountId, registerCost) in registerCostByAccount)
        {
            if (!accounts.TryGetValue(accountId, out var account)) continue;
            var movement = movements.GetValueOrDefault(accountId);
            var glCost = movement.Debit - movement.Credit;
            var difference = registerCost - glCost;
            if (difference != 0m) reconciliation.Add((account.AccountCode, difference));
        }
        foreach (var (accountId, registerAccumulated) in registerAccumulatedByAccount)
        {
            if (!accounts.TryGetValue(accountId, out var account)) continue;
            var movement = movements.GetValueOrDefault(accountId);
            // Akumulasi penyusutan adalah akun kontra aset: saldo normalnya credit meskipun
            // AccountType = Asset. Bandingkan dengan sisi credit, bukan NormalBalance akun.
            var glAccumulated = movement.Credit - movement.Debit;
            var difference = registerAccumulated - glAccumulated;
            if (difference != 0m) reconciliation.Add((account.AccountCode, difference));
        }

        var problems = new List<string>();
        var references = new List<string>();
        if (brokenSchedules + brokenCapitalizations + brokenDisposals > 0)
        {
            problems.Add($"{brokenSchedules + brokenCapitalizations + brokenDisposals} data aset tanpa jurnal");
            references.AddRange(assets.Where(x => x.CapitalizationDate is not null && x.CapitalizationJournalId is null)
                .Select(x => x.AssetCode));
        }
        if (lateSchedules.Count > 0)
        {
            problems.Add($"{lateSchedules.Count} jadwal penyusutan setelah tanggal pelepasan");
            references.AddRange(lateSchedules.Select(x => x.AssetCode));
        }
        if (overDepreciated.Count > 0)
        {
            problems.Add($"{overDepreciated.Count} aset melampaui nilai tersusutkan");
            references.AddRange(overDepreciated.Select(x => x.AssetCode));
        }
        if (reconciliation.Count > 0)
        {
            problems.Add($"{reconciliation.Count} akun GL tidak cocok dengan register");
            references.AddRange(reconciliation.Select(x => x.Code));
        }
        if (problems.Count > 0)
            return Item("F", "Aset Tetap", PeriodChecklistStatus.Failed, true,
                $"{string.Join("; ", problems)}",
                "Register aset = Buku Besar; penyusutan berhenti setelah pelepasan",
                reconciliation.Count > 0 ? reconciliation.Sum(x => Math.Abs(x.Difference)) : problems.Count,
                "Kapitalisasi/penyusutan/pelepasan wajib memiliki jurnal, penyusutan tidak boleh melewati tanggal pelepasan, " +
                "nilai akumulasi tidak boleh melebihi nilai tersusutkan, dan register aset harus sama dengan Buku Besar.",
                Reference(references), 6);
        if (pendingCapitalizations + pendingSchedules > 0)
            return Item("F", "Aset Tetap", PeriodChecklistStatus.Warning, false,
                $"{pendingCapitalizations} aset Draft; {pendingSchedules} jadwal penyusutan belum Posted",
                "Tidak ada transaksi aset tertunda", pendingCapitalizations + pendingSchedules,
                "Data aset yang masih Draft/belum diposting perlu ditinjau sebelum penutupan.", null, 6);
        return Item("F", "Aset Tetap", PeriodChecklistStatus.Passed, true,
            $"{registerAssets.Count} aset aktif dan {schedules.Count} jadwal penyusutan valid; register = Buku Besar",
            "Semua transaksi aset memiliki jurnal dan register sama dengan Buku Besar", 0m,
            "Tidak ada transaksi aset tetap yang kehilangan jurnal dan register aset sama dengan Buku Besar.",
            null, 6);
    }

    private async Task<DraftItem> TrialBalanceAsync(FiscalPeriod period, CancellationToken ct)
    {
        var tb = await reports.GetTrialBalanceAsync(
            new AccountingReportService.ReportRange(null, period.EndDate, period.Id, period.Name), null, false, ct);
        var difference = tb.TotalDebit - tb.TotalCredit;
        return difference == 0m
            ? Item("G", "Neraca Saldo", PeriodChecklistStatus.Passed, true,
                $"Debit {tb.TotalDebit:N2} = Kredit {tb.TotalCredit:N2}", "Selisih 0", 0m,
                "Neraca saldo seimbang per akhir periode.", null, 7)
            : Item("G", "Neraca Saldo", PeriodChecklistStatus.Failed, true,
                $"Debit {tb.TotalDebit:N2}; Kredit {tb.TotalCredit:N2}", "Selisih 0", difference,
                "Neraca saldo tidak seimbang. Periksa jurnal sebelum menutup periode.", null, 7);
    }

    private async Task<DraftItem> FinancialStatementsAsync(FiscalPeriod period, CancellationToken ct)
    {
        var position = await statements.GetFinancialPositionAsync(
            new FinancialStatementService.PositionRange(period.EndDate, period.Id, period.Name), ct);
        var income = await statements.GetIncomeStatementAsync(
            new FinancialStatementService.IncomeRange(period.StartDate, period.EndDate, period.Id, period.Name), ct);
        return position.Difference == 0m
            ? Item("H", "Laporan Keuangan", PeriodChecklistStatus.Passed, true,
                $"Aset = Liabilitas + Ekuitas; laba {income.Profit:N2}", "Persamaan dasar akuntansi seimbang", 0m,
                "Laporan posisi keuangan seimbang dan laporan laba rugi dapat dihitung.", null, 8)
            : Item("H", "Laporan Keuangan", PeriodChecklistStatus.Failed, true,
                $"Aset {position.TotalAsset:N2}; Liabilitas+Ekuitas {position.TotalLiability + position.TotalEquity:N2}",
                "Persamaan dasar akuntansi seimbang", position.Difference,
                "Laporan posisi keuangan tidak seimbang. Jangan menutup periode sebelum diperbaiki.", null, 8);
    }

    private async Task<DraftItem> MonthlyClosedAsync(FiscalPeriod annual, CancellationToken ct)
    {
        var monthly = await db.FiscalPeriods.AsNoTracking()
            .Where(x => x.PeriodType == FiscalPeriodType.Monthly &&
                x.StartDate >= annual.StartDate && x.EndDate <= annual.EndDate)
            .Select(x => new { x.Name, x.Status })
            .ToListAsync(ct);
        var open = monthly.Where(x => x.Status != FiscalPeriodStatus.Closed).Select(x => x.Name).ToList();
        return open.Count == 0
            ? Item("Y", "Periode Bulanan", PeriodChecklistStatus.Passed, true,
                $"{monthly.Count} periode bulanan ditutup", "Semua periode bulanan ditutup", 0m,
                "Seluruh periode bulanan dalam tahun fiskal sudah ditutup.", null, 9)
            : Item("Y", "Periode Bulanan", PeriodChecklistStatus.Failed, true,
                $"{open.Count} periode bulanan belum ditutup", "Semua periode bulanan ditutup", open.Count,
                "Tutup seluruh periode bulanan sebelum menutup tahun fiskal.", Reference(open), 9);
    }

    private async Task<DraftItem> ClosingAccountAsync(CancellationToken ct)
    {
        var setting = await db.YearEndClosingSettings.AsNoTracking()
            .Include(x => x.RetainedEarningsAccount).FirstOrDefaultAsync(ct);
        var error = setting is null ? "Akun penutup belum dikonfigurasi." : PeriodEndRules.ValidateClosingAccount(setting.RetainedEarningsAccount);
        return error is null
            ? Item("Z", "Akun Penutup Tahunan", PeriodChecklistStatus.Passed, true,
                $"{setting!.RetainedEarningsAccount!.AccountCode} — {setting.RetainedEarningsAccount.AccountName}",
                "Akun Ekuitas aktif non-header", 0m, "Konfigurasi akun laba ditahan valid.", null, 10)
            : Item("Z", "Akun Penutup Tahunan", PeriodChecklistStatus.Failed, true,
                "Belum valid", "Akun Ekuitas aktif non-header", null,
                error ?? "Konfigurasi akun penutup tidak valid.", null, 10);
    }

    /// <summary>Menghitung pendapatan, beban, dan laba/rugi aktual untuk satu tahun fiskal.</summary>
    public async Task<ProfitComputation> ComputeProfitAsync(FiscalPeriod annual, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking()
            .Where(x => !x.IsHeader && x.AccountType == AccountType.Revenue || !x.IsHeader && x.AccountType == AccountType.Expense)
            .OrderBy(x => x.AccountCode).ToListAsync(ct);
        // Jurnal penutup dan reversal-nya tidak ikut dihitung sebagai laba/rugi berjalan.
        // Dengan begitu laporan tutup tahun tetap menampilkan laba/rugi yang benar setelah
        // tahun ditutup, maupun setelah tahun dibuka kembali.
        var closingJournalIds = await db.PeriodEndClosings.AsNoTracking()
            .Where(x => x.FiscalPeriodId == annual.Id)
            .Select(x => x.ClosingJournalId).Where(x => x != null).Select(x => x!.Value).ToListAsync(ct);
        var reversalJournalIds = await db.PeriodEndClosings.AsNoTracking()
            .Where(x => x.FiscalPeriodId == annual.Id)
            .Select(x => x.ReversalJournalId).Where(x => x != null).Select(x => x!.Value).ToListAsync(ct);
        closingJournalIds = closingJournalIds.Concat(reversalJournalIds).Distinct().ToList();
        var movements = await reports.GetMovementsAsync(annual.StartDate, annual.EndDate,
            accounts.Select(x => x.Id).ToList(), ct, closingJournalIds);
        var lines = new List<ProfitLine>();
        decimal revenue = 0m, expense = 0m;
        foreach (var account in accounts)
        {
            var movement = movements.GetValueOrDefault(account.Id);
            var signed = LedgerRules.SignedBalance(account.NormalBalance, movement.Debit, movement.Credit);
            if (signed == 0m) continue;
            lines.Add(new ProfitLine(account.Id, account.AccountCode, account.AccountName, account.AccountType, signed));
            if (account.AccountType == AccountType.Revenue) revenue += signed;
            else expense += signed;
        }
        return new ProfitComputation(revenue, expense, revenue - expense, lines);
    }

    private static DraftItem Item(string code, string name, PeriodChecklistStatus status, bool blocker, string actual,
        string expected, decimal? difference, string message, string? reference, int order) =>
        new(code, name, status, blocker, actual, expected, difference, message, reference, order);

    private static string? Reference(IEnumerable<string> values)
    {
        var list = values.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().Take(20).ToList();
        return list.Count == 0 ? null : string.Join(", ", list);
    }
}
