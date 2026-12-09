using Finora.API.Contracts;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Finora.API.Services;

/// <summary>
/// Integrasi jurnal untuk transaksi kas &amp; bank (Phase 6 §8): reservasi nomor, validasi
/// akun &amp; periode fiskal, serta pembangunan jurnal 2 baris yang akan diposting atomik
/// bersama transaksi operasionalnya. Semua pemanggilan berada di dalam transaksi database
/// milik endpoint — method di sini tidak pernah berkomitmen sendiri.
/// </summary>
internal static class CashBankPosting
{
    /// <summary>
    /// Periode fiskal yang menaungi tanggal. Bila beberapa periode menumpuk (mis. bulanan dan
    /// tahunan), periode dengan rentang tersempit menang — konsisten dengan Phase 3 (§8.1).
    /// </summary>
    public static async Task<FiscalPeriod?> FindPeriodAsync(FinoraDbContext db, DateOnly date, CancellationToken ct)
    {
        var periods = await db.FiscalPeriods.AsNoTracking()
            .Where(x => x.StartDate <= date && date <= x.EndDate)
            .ToListAsync(ct);
        return periods.Count == 0
            ? null
            : periods.OrderBy(x => x.EndDate.DayNumber - x.StartDate.DayNumber).First();
    }

    /// <summary>Akun COA layak dipakai transaksi: ada, aktif, non-header, dan opsional wajib Aset.</summary>
    public static async Task<string?> ValidateUsableAccountAsync(FinoraDbContext db, Guid accountId,
        bool requireAsset, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == accountId, ct);
        if (account is null) return "Akun COA tidak ditemukan.";
        if (!account.IsActive) return $"Akun {account.AccountCode} tidak aktif.";
        if (account.IsHeader) return $"Akun {account.AccountCode} adalah akun header dan tidak dapat digunakan.";
        if (requireAsset && account.AccountType != AccountType.Asset)
            return $"Akun {account.AccountCode} harus bertipe Aset.";
        return null;
    }

    /// <summary>
    /// Nomor jurnal JV tahunan (tabel JournalSequences): INSERT ... ON CONFLICT DO NOTHING
    /// lalu UPDATE +1 (row lock) — pola identik dengan Phase 3. Panggil di dalam transaksi
    /// pemanggil bersama penyimpanan jurnalnya.
    /// </summary>
    public static async Task<int> AllocateJournalNumberAsync(FinoraDbContext db, int year, DateTimeOffset now,
        CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "JournalSequences" ("Year", "LastNumber", "UpdatedAt") VALUES ({year}, 0, {now})
            ON CONFLICT ("Year") DO NOTHING
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "JournalSequences" SET "LastNumber" = "LastNumber" + 1, "UpdatedAt" = {now}
            WHERE "Year" = {year}
            """, ct);
        return await db.JournalSequences.AsNoTracking().Where(x => x.Year == year)
            .Select(x => x.LastNumber).SingleAsync(ct);
    }

    /// <summary>
    /// Nomor transaksi {prefix}-{tahun}-{urut 6 digit} (tabel TransactionSequences): INSERT ...
    /// ON CONFLICT DO NOTHING lalu UPDATE +1 (row lock) sehingga permintaan bersamaan selalu
    /// mendapat nomor berbeda dan tidak bergantung pada jumlah row (§7.6). Panggil di dalam
    /// transaksi pemanggil.
    /// </summary>
    public static async Task<int> AllocateTransactionNumberAsync(FinoraDbContext db, string prefix, int year,
        DateTimeOffset now, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TransactionSequences" ("Year", "Prefix", "LastNumber", "UpdatedAt")
            VALUES ({year}, {prefix}, 0, {now})
            ON CONFLICT ("Year", "Prefix") DO NOTHING
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "TransactionSequences" SET "LastNumber" = "LastNumber" + 1, "UpdatedAt" = {now}
            WHERE "Year" = {year} AND "Prefix" = {prefix}
            """, ct);
        return await db.TransactionSequences.AsNoTracking()
            .Where(x => x.Year == year && x.Prefix == prefix)
            .Select(x => x.LastNumber).SingleAsync(ct);
    }

    /// <summary>
    /// Jurnal 2 baris siap Posted (Debit <paramref name="debitAccountId"/>, Credit
    /// <paramref name="creditAccountId"/>). Sudah seimbang &gt; 0 sehingga memenuhi
    /// CK_JournalEntries_PostedBalanced; pemanggil tetap wajib memvalidasi periode &amp; akun
    /// lebih dulu melalui <see cref="ValidateForPostingAsync"/>.
    /// </summary>
    public static JournalEntry BuildPostedJournal(string journalNumber, DateOnly date, string description,
        string? referenceNumber, decimal amount, Guid debitAccountId, Guid creditAccountId, Guid fiscalPeriodId,
        Guid? userId, DateTimeOffset now) =>
        BuildPostedJournal(journalNumber, date, description, referenceNumber, fiscalPeriodId, userId, now,
        [
            (debitAccountId, amount, 0m, (string?)null),
            (creditAccountId, 0m, amount, (string?)null)
        ]);

    /// <summary>
    /// Jurnal multi-baris siap Posted untuk faktur (Phase 8). Total debit/kredit dihitung
    /// dari baris di backend, bukan dari klien. Baris nol/negatif harus sudah disaring
    /// pemanggil; method ini menolak total tidak seimbang agar tidak melanggar constraint.
    /// </summary>
    public static JournalEntry BuildPostedJournal(string journalNumber, DateOnly date, string description,
        string? referenceNumber, Guid fiscalPeriodId, Guid? userId, DateTimeOffset now,
        IReadOnlyList<(Guid AccountId, decimal Debit, decimal Credit, string? Description)> lines)
    {
        if (lines.Count < 2) throw new ArgumentException("Jurnal minimal memiliki dua baris.", nameof(lines));
        var totalDebit = lines.Sum(line => line.Debit);
        var totalCredit = lines.Sum(line => line.Credit);
        if (totalDebit <= 0m || totalDebit != totalCredit)
            throw new ArgumentException("Total jurnal harus positif dan seimbang.", nameof(lines));

        return new JournalEntry
        {
            Id = Guid.NewGuid(),
            JournalNumber = journalNumber,
            JournalDate = date,
            Description = description.Length > 500 ? description[..500] : description,
            ReferenceNumber = referenceNumber,
            Status = JournalStatus.Posted,
            TotalDebit = totalDebit,
            TotalCredit = totalCredit,
            FiscalPeriodId = fiscalPeriodId,
            CreatedBy = userId,
            PostedBy = userId,
            PostedAt = now,
            Lines = lines.Select((line, index) => new JournalLine
            {
                Id = Guid.NewGuid(),
                AccountId = line.AccountId,
                Description = line.Description,
                Debit = line.Debit,
                Credit = line.Credit,
                LineNumber = index + 1
            }).ToList()
        };
    }

    /// <summary>
    /// Jurnal reversal siap Posted dari jurnal original: baris ditukar, ReversalOf dijaga
    /// unique index Phase 3 — menjamin reversal ganda selalu ditolak. Periode wajib sudah
    /// divalidasi Open oleh pemanggil.
    /// </summary>
    public static JournalEntry BuildReversalJournal(string journalNumber, JournalEntry original, DateOnly date,
        Guid fiscalPeriodId, Guid? userId, DateTimeOffset now)
    {
        var description = $"Reversal dari {original.JournalNumber}: {original.Description}";
        return new JournalEntry
        {
            Id = Guid.NewGuid(),
            JournalNumber = journalNumber,
            JournalDate = date,
            Description = description.Length > 500 ? description[..500] : description,
            ReferenceNumber = null,
            Status = JournalStatus.Posted,
            TotalDebit = original.TotalDebit,
            TotalCredit = original.TotalCredit,
            FiscalPeriodId = fiscalPeriodId,
            CreatedBy = userId,
            PostedBy = userId,
            PostedAt = now,
            ReversalOfJournalId = original.Id,
            Lines = original.Lines.OrderBy(l => l.LineNumber).Select(l => new JournalLine
            {
                Id = Guid.NewGuid(),
                AccountId = l.AccountId,
                Description = l.Description,
                Debit = l.Credit,
                Credit = l.Debit,
                LineNumber = l.LineNumber
            }).ToList()
        };
    }

    /// <summary>Menangkap nomor jurnal bentrok (permintaan bersamaan) sebagai pesan 409 yang aman.</summary>
    public static bool IsJournalNumberConflict(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_JournalEntries_JournalNumber"
        };

    /// <summary>Menangkap nomor transaksi bentrok sebagai pesan 409 yang aman.</summary>
    public static bool IsTransactionNumberConflict(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_CashTransactions_TransactionNumber"
            or "IX_BankTransactions_TransactionNumber"
        };

    /// <summary>Kumpulkan nama lengkap pengguna untuk DTO (satu query, tanpa N+1).</summary>
    public static async Task<Dictionary<Guid, string>> LoadUserNamesAsync(FinoraDbContext db,
        IEnumerable<Guid?> userIds, CancellationToken ct)
    {
        var ids = userIds.Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
        if (ids.Count == 0) return [];
        return await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }

    public static string? NameOf(Dictionary<Guid, string> names, Guid? userId) =>
        userId.HasValue && names.TryGetValue(userId.Value, out var name) ? name : null;

    // ---------- Saldo kartu kas/bank (selalu berbasis jurnal Posted, §4.1) ----------

    /// <summary>Rentang efektif kartu saldo yang dikirim kembali ke klien agar tampilan transparan.</summary>
    public sealed record BalanceRange(DateOnly Start, DateOnly End);

    /// <summary>
    /// Awal tahun fiskal berjalan menurut bulan awal tahun fiskal perusahaan (default Januari).
    /// Contoh: bulan awal 7 dan hari ini Mar 2026 → 2025-07-01.
    /// </summary>
    public static DateOnly FiscalYearStart(DateOnly today, int fiscalYearStartMonth) =>
        new(today.Year >= fiscalYearStartMonth ? today.Year : today.Year - 1, fiscalYearStartMonth, 1);

    /// <summary>
    /// Saldo GL per akun pada rentang TANPA N+1: dua agregasi batch (mutasi + saldo awal) untuk
    /// seluruh akun sekaligus. Default rentang = tahun fiskal berjalan sampai hari ini.
    /// Mengembalikan <c>Error</c> bila rentang tidak valid (tanggal akhir sebelum tanggal awal).
    /// </summary>
    public static async Task<(Dictionary<Guid, AccountBalanceDto> Balances, BalanceRange Range, string? Error)>
        LoadBalancesAsync(FinoraDbContext db, AccountingReportService reports, IReadOnlyCollection<Account> accounts,
            DateOnly? startDate, DateOnly? endDate, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var company = await db.Companies.AsNoTracking().FirstOrDefaultAsync(ct);
        var start = startDate ?? FiscalYearStart(today, company?.FiscalYearStartMonth ?? 1);
        var end = endDate ?? today;
        if (end < start)
            return ([], new BalanceRange(start, end), "Tanggal akhir saldo harus setelah atau sama dengan tanggal awal.");
        if (accounts.Count == 0)
        {
            return (new Dictionary<Guid, AccountBalanceDto>(), new BalanceRange(start, end), null);
        }

        var ids = accounts.Select(x => x.Id).ToList();
        var movements = await reports.GetMovementsAsync(start, end, ids, ct);
        var openings = await reports.GetOpeningMovementsAsync(ids, start, ct);
        var result = new Dictionary<Guid, AccountBalanceDto>(ids.Count);
        foreach (var account in accounts)
        {
            var opening = openings.TryGetValue(account.Id, out var value) ? value : (Debit: 0m, Credit: 0m);
            var openingBalance = LedgerRules.SignedBalance(account.NormalBalance, opening.Debit, opening.Credit);
            var movement = movements.TryGetValue(account.Id, out var movementValue) ? movementValue : default;
            result[account.Id] = new AccountBalanceDto(openingBalance, movement.Debit, movement.Credit,
                LedgerRules.ClosingBalance(openingBalance, account.NormalBalance, movement.Debit, movement.Credit));
        }
        return (result, new BalanceRange(start, end), null);
    }
}
