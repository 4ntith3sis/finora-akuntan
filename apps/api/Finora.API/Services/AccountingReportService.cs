using Finora.API.Contracts;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Services;

/// <summary>
/// Laporan akuntansi bersama untuk General Ledger dan Trial Balance (Phase 4).
///
/// Kedua laporan dihitung dari baris jurnal yang SAMA melalui metode yang sama sehingga angka
/// GL dan TB selalu konsisten (Phase 4 §13):
/// - Sumber data: JournalEntries + JournalLines (Phase 3), tanpa tabel saldo baru.
/// - Filter status: hanya baris jurnal non-Draft (Posted). Jurnal original berstatus Reversed
///   TETAP dihitung bersama jurnal pembaliknya (keduanya non-Draft) sehingga reversal penuh
///   bersih nol tanpa logika reversal tambahan (Phase 4 §4).
/// - Matematika saldo: LedgerRules (saldo normal-signed), dipakai kedua laporan.
/// - Read-only: service ini tidak pernah menulis apa pun; tidak ada cache sehingga tidak ada
///   risiko saldo basi setelah posting/reversal.
/// </summary>
public sealed class AccountingReportService
{
    private readonly FinoraDbContext _db;

    public AccountingReportService(FinoraDbContext db) => _db = db;

    /// <summary>Rentang laporan efektif setelah resolver parameter + periode fiskal.</summary>
    public sealed record ReportRange(DateOnly? StartDate, DateOnly? EndDate, Guid? FiscalPeriodId,
        string? FiscalPeriodName);

    /// <summary>Agregasi mutasi satu akun pada suatu rentang (hasil GROUP BY di database).</summary>
    public readonly record struct AccountMovement(decimal Debit, decimal Credit, int TransactionCount);

    /// <summary>Halaman daftar akun ber saldo + total integritas seluruh rentang.</summary>
    public sealed record AccountsPage(List<LedgerAccountDto> Items, int Total, decimal TotalDebit, decimal TotalCredit);

    /// <summary>Halaman mutasi transaksi + saldo awal serta total mutasi akun.</summary>
    public sealed record TransactionPage(LedgerAccountInfoDto Account, List<LedgerTransactionDto> Items, int Total,
        decimal OpeningBalance, decimal TotalDebit, decimal TotalCredit);

    /// <summary>Hasil perhitungan Trial Balance: baris, total kolom, dan jumlah akun.</summary>
    public sealed record TrialBalanceData(List<TrialBalanceRowDto> Items, decimal TotalDebit, decimal TotalCredit,
        int AccountCount, int ZeroBalanceCount);

    // ---------- resolusi rentang (Phase 4 §7) ----------

    /// <summary>
    /// Rentang General Ledger: tanggal eksplisit menang; fiscalPeriodId mengisi sisi rentang
    /// yang kosong (transaksi di dalam periode, dengan saldo awal sebelum periode).
    /// </summary>
    public Task<(ReportRange? Range, string? Error)> ResolveLedgerRangeAsync(DateOnly? startDate, DateOnly? endDate,
        Guid? fiscalPeriodId, CancellationToken ct) =>
        ResolveRangeCoreAsync(startDate, endDate, fiscalPeriodId, periodFillsStart: true, ct);

    /// <summary>
    /// Rentang Trial Balance: saldo dihitung "hingga tanggal akhir" (kumulatif) sesuai §6.2.
    /// fiscalPeriodId menentukan TANGGAL LAPORAN (akhir periode) tanpa memotong saldo sebelum
    /// periode; startDate (jika diisi eksplisit) membatasi sisi awal sehingga saldo menjadi
    /// saldo mutasi dalam rentang. asOfDate adalah alias endDate (endDate menang bila keduanya ada).
    /// </summary>
    public Task<(ReportRange? Range, string? Error)> ResolveTrialBalanceRangeAsync(DateOnly? startDate,
        DateOnly? endDate, DateOnly? asOfDate, Guid? fiscalPeriodId, CancellationToken ct) =>
        ResolveRangeCoreAsync(startDate, endDate ?? asOfDate, fiscalPeriodId, periodFillsStart: false, ct);

    private async Task<(ReportRange? Range, string? Error)> ResolveRangeCoreAsync(DateOnly? startDate,
        DateOnly? endDate, Guid? fiscalPeriodId, bool periodFillsStart, CancellationToken ct)
    {
        FiscalPeriod? period = null;
        if (fiscalPeriodId is Guid periodId)
        {
            period = await _db.FiscalPeriods.AsNoTracking().FirstOrDefaultAsync(x => x.Id == periodId, ct);
            if (period is null) return (null, "Periode fiskal tidak ditemukan.");
        }
        var effectiveStart = startDate ?? (periodFillsStart ? period?.StartDate : null);
        var effectiveEnd = endDate ?? period?.EndDate;
        var issue = LedgerRules.ValidateRange(effectiveStart, effectiveEnd);
        return issue is null
            ? (new ReportRange(effectiveStart, effectiveEnd, period?.Id, period?.Name), null)
            : (null, issue);
    }

    public static ReportPeriodDto ToPeriodDto(ReportRange range) =>
        new(range.StartDate, range.EndDate, range.FiscalPeriodId, range.FiscalPeriodName,
            LedgerRules.FormatRangeLabel(range.StartDate, range.EndDate));

    // ---------- kumpulan baris jurnal yang masuk laporan ----------

    /// <summary>
    /// Baris jurnal yang masuk laporan: SEMUA status kecuali Draft (Phase 4 §4).
    /// Jurnal original berstatus Reversed ikut dihitung bersama jurnal pembaliknya yang Posted —
    /// keduanya non-Draft, sehingga tidak ada pengecualian status Reversed dan tidak ada
    /// double counting (jurnal pembalik sudah berdiri sendiri sebagai transaksi terbalik).
    /// </summary>
    private IQueryable<JournalLine> ReportLines(DateOnly? start, DateOnly? end, Guid? accountId = null)
    {
        var query = _db.JournalLines.AsNoTracking()
            .Where(line => line.JournalEntry!.Status != JournalStatus.Draft);
        if (start is DateOnly from) query = query.Where(line => line.JournalEntry!.JournalDate >= from);
        if (end is DateOnly to) query = query.Where(line => line.JournalEntry!.JournalDate <= to);
        if (accountId is Guid id) query = query.Where(line => line.AccountId == id);
        return query;
    }

    /// <summary>Baris mutasi satu akun dengan filter tampilan transaksi (search/nomor/referensi).</summary>
    private IQueryable<JournalLine> TransactionLines(Guid accountId, DateOnly? start, DateOnly? end, string? search,
        string? journalNumber, string? referenceNumber)
    {
        var query = ReportLines(start, end, accountId);
        if (!string.IsNullOrWhiteSpace(journalNumber))
        {
            var term = journalNumber.Trim();
            query = query.Where(line => line.JournalEntry!.JournalNumber.Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(referenceNumber))
        {
            var term = referenceNumber.Trim();
            query = query.Where(line => line.JournalEntry!.ReferenceNumber != null &&
                line.JournalEntry!.ReferenceNumber.Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(line =>
                line.JournalEntry!.JournalNumber.Contains(term) ||
                line.JournalEntry!.Description.Contains(term) ||
                (line.JournalEntry!.ReferenceNumber != null && line.JournalEntry!.ReferenceNumber.Contains(term)) ||
                (line.Description != null && line.Description.Contains(term)));
        }
        return query;
    }

    // ---------- agregasi (semua dihitung di database — tanpa N+1, tanpa tarik semua baris) ----------

    /// <summary>Mutasi per akun pada rentang (GROUP BY di database). Tanpa <paramref name="accountIds"/> = seluruh akun.</summary>
    public async Task<Dictionary<Guid, AccountMovement>> GetMovementsAsync(DateOnly? start, DateOnly? end,
        IReadOnlyCollection<Guid>? accountIds = null, CancellationToken ct = default,
        IReadOnlyCollection<Guid>? excludeJournalIds = null)
    {
        var query = ReportLines(start, end);
        if (accountIds is { Count: > 0 })
        {
            var ids = accountIds;
            query = query.Where(line => ids.Contains(line.AccountId));
        }
        if (excludeJournalIds is { Count: > 0 })
        {
            var excluded = excludeJournalIds;
            query = query.Where(line => !excluded.Contains(line.JournalEntryId));
        }
        var rows = await query
            .GroupBy(line => line.AccountId)
            .Select(group => new
            {
                AccountId = group.Key,
                Debit = group.Sum(x => x.Debit),
                Credit = group.Sum(x => x.Credit),
                Count = group.Count()
            })
            .ToListAsync(ct);
        var result = new Dictionary<Guid, AccountMovement>(rows.Count);
        foreach (var row in rows)
            result[row.AccountId] = new AccountMovement(row.Debit, row.Credit, row.Count);
        return result;
    }

    /// <summary>Saldo awal = mutasi Posted sebelum tanggal awal laporan (Phase 4 §5.3), per akun.</summary>
    public async Task<Dictionary<Guid, (decimal Debit, decimal Credit)>> GetOpeningMovementsAsync(
        IReadOnlyCollection<Guid> accountIds, DateOnly? start, CancellationToken ct)
    {
        var result = new Dictionary<Guid, (decimal Debit, decimal Credit)>();
        if (start is not DateOnly from || accountIds.Count == 0) return result;
        var ids = accountIds;
        var rows = await _db.JournalLines.AsNoTracking()
            .Where(line => line.JournalEntry!.Status != JournalStatus.Draft &&
                line.JournalEntry!.JournalDate < from && ids.Contains(line.AccountId))
            .GroupBy(line => line.AccountId)
            .Select(group => new
            {
                AccountId = group.Key,
                Debit = group.Sum(x => x.Debit),
                Credit = group.Sum(x => x.Credit)
            })
            .ToListAsync(ct);
        foreach (var row in rows)
            result[row.AccountId] = (row.Debit, row.Credit);
        return result;
    }

    /// <summary>Saldo awal satu akun.</summary>
    public async Task<(decimal Debit, decimal Credit)> GetOpeningMovementsAsync(Guid accountId, DateOnly? start,
        CancellationToken ct)
    {
        var map = await GetOpeningMovementsAsync(new[] { accountId }, start, ct);
        return map.TryGetValue(accountId, out var value) ? value : (0m, 0m);
    }

    /// <summary>Total mutasi debit/kredit SELURUH akun pada rentang (cek integritas: selisih harus 0).</summary>
    public async Task<(decimal Debit, decimal Credit)> SumMovementsAsync(DateOnly? start, DateOnly? end,
        CancellationToken ct)
    {
        var query = ReportLines(start, end);
        var debit = await query.SumAsync(x => (decimal?)x.Debit, ct) ?? 0m;
        var credit = await query.SumAsync(x => (decimal?)x.Credit, ct) ?? 0m;
        return (debit, credit);
    }

    // ---------- General Ledger ----------

    /// <summary>
    /// Halaman daftar akun dengan saldo awal, mutasi, dan saldo akhir pada rentang.
    /// Sorting deterministik: kode akun (default) atau nama akun, opsional menurun dengan prefix '-'.
    /// </summary>
    public async Task<AccountsPage> GetAccountsPageAsync(ReportRange range, string? search, int page, int pageSize,
        string? sort, CancellationToken ct)
    {
        var query = _db.Accounts.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(x => x.AccountCode.ToLower().Contains(term) ||
                x.AccountName.ToLower().Contains(term));
        }

        var trimmed = string.IsNullOrWhiteSpace(sort) ? null : sort.Trim().ToLowerInvariant();
        var descending = trimmed is not null && trimmed.StartsWith('-');
        var key = trimmed is null ? "code" : (descending ? trimmed[1..] : trimmed);
        IOrderedQueryable<Account> ordered = key switch
        {
            "name" => descending
                ? query.OrderByDescending(x => x.AccountName).ThenByDescending(x => x.AccountCode)
                : query.OrderBy(x => x.AccountName).ThenBy(x => x.AccountCode),
            "type" => descending
                ? query.OrderByDescending(x => x.AccountType).ThenByDescending(x => x.AccountCode)
                : query.OrderBy(x => x.AccountType).ThenBy(x => x.AccountCode),
            _ => descending
                ? query.OrderByDescending(x => x.AccountCode)
                : query.OrderBy(x => x.AccountCode),
        };

        var total = await ordered.CountAsync(ct);
        var accounts = await ordered.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var ids = accounts.Select(x => x.Id).ToList();
        var movements = await GetMovementsAsync(range.StartDate, range.EndDate, ids, ct);
        var openings = await GetOpeningMovementsAsync(ids, range.StartDate, ct);

        var items = new List<LedgerAccountDto>(accounts.Count);
        foreach (var account in accounts)
        {
            var movement = movements.GetValueOrDefault(account.Id);
            var opening = openings.GetValueOrDefault(account.Id);
            var openingBalance = LedgerRules.SignedBalance(account.NormalBalance, opening.Debit, opening.Credit);
            items.Add(new LedgerAccountDto(account.Id, account.AccountCode, account.AccountName, account.AccountType,
                account.NormalBalance, account.IsActive, account.IsHeader, openingBalance, movement.Debit,
                movement.Credit,
                LedgerRules.ClosingBalance(openingBalance, account.NormalBalance, movement.Debit, movement.Credit),
                movement.TransactionCount));
        }

        var (rangeDebit, rangeCredit) = await SumMovementsAsync(range.StartDate, range.EndDate, ct);
        return new AccountsPage(items, total, rangeDebit, rangeCredit);
    }

    /// <summary>Identitas akun untuk context laporan (null bila akun tidak ditemukan).</summary>
    public async Task<LedgerAccountInfoDto?> GetAccountInfoAsync(Guid accountId, CancellationToken ct)
    {
        var account = await _db.Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == accountId, ct);
        return account is null ? null : ToInfo(account);
    }

    /// <summary>
    /// Halaman mutasi transaksi satu akun dengan saldo berjalan (Phase 4 §5.1/§5.5).
    /// Urutan deterministik: JournalDate → JournalNumber → LineNumber (LineNumber unik per
    /// jurnal sehingga tidak perlu tie-breaker Guid). Saldo berjalan = saldo awal + mutasi
    /// sebelum baris pertama halaman + akumulasi dalam halaman (arah urutan menentukan tanda).
    /// </summary>
    public async Task<TransactionPage?> GetTransactionsAsync(Guid accountId, ReportRange range, string? search,
        string? journalNumber, string? referenceNumber, int page, int pageSize, bool descending, CancellationToken ct)
    {
        var account = await _db.Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == accountId, ct);
        if (account is null) return null;

        var lines = TransactionLines(accountId, range.StartDate, range.EndDate, search, journalNumber, referenceNumber);
        var total = await lines.CountAsync(ct);
        var opening = await GetOpeningMovementsAsync(accountId, range.StartDate, ct);
        var openingBalance = LedgerRules.SignedBalance(account.NormalBalance, opening.Debit, opening.Credit);
        if (total == 0)
            return new TransactionPage(ToInfo(account), [], 0, openingBalance, 0m, 0m);

        var totalDebit = await lines.SumAsync(x => (decimal?)x.Debit, ct) ?? 0m;
        var totalCredit = await lines.SumAsync(x => (decimal?)x.Credit, ct) ?? 0m;

        var ordered = OrderTransactions(lines, descending);
        var rows = await ordered.Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new RawTransaction(x.JournalEntryId, x.Id, x.JournalEntry!.JournalDate,
                x.JournalEntry!.JournalNumber, x.JournalEntry!.Description, x.JournalEntry!.ReferenceNumber,
                x.Description, x.Debit, x.Credit, x.JournalEntry!.Status, x.LineNumber))
            .ToListAsync(ct);
        if (rows.Count == 0)
            return new TransactionPage(ToInfo(account), [], total, openingBalance, totalDebit, totalCredit);

        // Mutasi sebelum baris pertama halaman dalam urutan kunci (JournalDate, JournalNumber, LineNumber).
        var priorDebit = 0m;
        var priorCredit = 0m;
        if (page > 1 || descending)
        {
            var first = rows[0];
            var before = lines.Where(x =>
                x.JournalEntry!.JournalDate < first.JournalDate ||
                (x.JournalEntry!.JournalDate == first.JournalDate &&
                    string.Compare(x.JournalEntry!.JournalNumber, first.JournalNumber) < 0) ||
                (x.JournalEntry!.JournalDate == first.JournalDate &&
                    x.JournalEntry!.JournalNumber == first.JournalNumber && x.LineNumber < first.LineNumber));
            priorDebit = await before.SumAsync(x => (decimal?)x.Debit, ct) ?? 0m;
            priorCredit = await before.SumAsync(x => (decimal?)x.Credit, ct) ?? 0m;
        }

        var running = openingBalance + LedgerRules.SignedBalance(account.NormalBalance, priorDebit, priorCredit);
        var items = new List<LedgerTransactionDto>(rows.Count);
        LedgerTransactionDto? previous = null;
        foreach (var row in rows)
        {
            // Baris pertama: + mutasinya sendiri. Setelah itu: ASC menambah mutasi baris berikut,
            // DESC mengurangi mutasi baris sebelumnya (baris berikut lebih awal secara kronologis).
            running = previous is null || !descending
                ? LedgerRules.NextRunningBalance(running, row.Debit, row.Credit, account.NormalBalance)
                : running - LedgerRules.SignedBalance(account.NormalBalance, previous.Debit, previous.Credit);
            previous = new LedgerTransactionDto(row.JournalId, row.LineId, row.JournalDate, row.JournalNumber,
                row.Description, row.ReferenceNumber, row.LineDescription, row.Debit, row.Credit, running,
                row.Status, row.LineNumber);
            items.Add(previous);
        }
        return new TransactionPage(ToInfo(account), items, total, openingBalance, totalDebit, totalCredit);
    }

    /// <summary>Ringkasan saldo satu akun: saldo awal, mutasi, saldo akhir, jumlah transaksi.</summary>
    public async Task<LedgerSummaryDto?> GetSummaryAsync(Guid accountId, ReportRange range, CancellationToken ct)
    {
        var account = await _db.Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == accountId, ct);
        if (account is null) return null;

        var movements = await GetMovementsAsync(range.StartDate, range.EndDate, new[] { accountId }, ct);
        var movement = movements.TryGetValue(accountId, out var value) ? value : default;
        var opening = await GetOpeningMovementsAsync(accountId, range.StartDate, ct);
        var openingBalance = LedgerRules.SignedBalance(account.NormalBalance, opening.Debit, opening.Credit);
        return new LedgerSummaryDto(ToInfo(account), openingBalance, movement.Debit, movement.Credit,
            movement.Debit - movement.Credit,
            LedgerRules.ClosingBalance(openingBalance, account.NormalBalance, movement.Debit, movement.Credit),
            movement.TransactionCount, ToPeriodDto(range));
    }

    // ---------- Trial Balance ----------

    /// <summary>
    /// Baris Trial Balance: satu baris per akun transaksional (non-header) dengan saldo mutasi
    /// pada rentang laporan, disajikan pada kolom Debit/Kredit sesuai saldo signed (Phase 4 §6.3).
    /// Akun dengan saldo nol dihitung terpisah (zeroBalanceCount) dan disertakan hanya bila
    /// includeZeroBalance = true. Tidak ada pembulatan/penyeimbangan otomatis (Phase 4 §6.4).
    /// </summary>
    public async Task<TrialBalanceData> GetTrialBalanceAsync(ReportRange range, AccountType? accountType,
        bool includeZeroBalance, CancellationToken ct)
    {
        var query = _db.Accounts.AsNoTracking().Where(x => !x.IsHeader);
        if (accountType.HasValue) query = query.Where(x => x.AccountType == accountType.Value);
        var accounts = await query.OrderBy(x => x.AccountCode).ToListAsync(ct);
        var movements = await GetMovementsAsync(range.StartDate, range.EndDate, accounts.Select(x => x.Id).ToList(), ct);

        var rows = new List<TrialBalanceRowDto>(accounts.Count);
        var totalDebit = 0m;
        var totalCredit = 0m;
        var zeroCount = 0;
        foreach (var account in accounts)
        {
            var movement = movements.TryGetValue(account.Id, out var value) ? value : default;
            var signed = LedgerRules.SignedBalance(account.NormalBalance, movement.Debit, movement.Credit);
            if (signed == 0m)
            {
                zeroCount++;
                if (!includeZeroBalance) continue;
            }
            var (debitColumn, creditColumn) = LedgerRules.PresentationColumns(account.NormalBalance, signed);
            totalDebit += debitColumn;
            totalCredit += creditColumn;
            rows.Add(new TrialBalanceRowDto(account.Id, account.AccountCode, account.AccountName, account.AccountType,
                account.NormalBalance, debitColumn, creditColumn, signed));
        }
        return new TrialBalanceData(rows, totalDebit, totalCredit, rows.Count, zeroCount);
    }

    // ---------- utilitas internal ----------

    private static LedgerAccountInfoDto ToInfo(Account account) =>
        new(account.Id, account.AccountCode, account.AccountName, account.AccountType, account.NormalBalance,
            account.IsActive, account.IsHeader);

    private static IOrderedQueryable<JournalLine> OrderTransactions(IQueryable<JournalLine> lines, bool descending) =>
        descending
            ? lines.OrderByDescending(x => x.JournalEntry!.JournalDate)
                .ThenByDescending(x => x.JournalEntry!.JournalNumber)
                .ThenByDescending(x => x.LineNumber)
            : lines.OrderBy(x => x.JournalEntry!.JournalDate)
                .ThenBy(x => x.JournalEntry!.JournalNumber)
                .ThenBy(x => x.LineNumber);

    private sealed record RawTransaction(Guid JournalId, Guid LineId, DateOnly JournalDate, string JournalNumber,
        string Description, string? ReferenceNumber, string? LineDescription, decimal Debit, decimal Credit,
        JournalStatus Status, int LineNumber);
}
