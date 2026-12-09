using Finora.API.Contracts;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Services;

/// <summary>
/// Layanan perhitungan Financial Statements (Phase 5). Semua angka diturunkan dari
/// agregasi <see cref="AccountingReportService"/> yang sama dengan General Ledger dan
/// Trial Balance (filter inklusi <c>Status &lt;&gt; Draft</c>, SQL-side aggregates) sehingga
/// laporan keuangan mustahil berbeda angka dari neraca saldo (§4, §16).
/// READ-ONLY untuk data laporan; satu-satunya tulisan adalah catatan naratif CALK
/// yang dikelola lewat <c>FinancialNotes</c> dengan audit log.
/// </summary>
public sealed class FinancialStatementService(FinoraDbContext db, AccountingReportService reports)
{
    /// <summary>Rentang Laporan Posisi Keuangan: point-in-time hingga tanggal laporan.</summary>
    public sealed record PositionRange(DateOnly? AsOfDate, Guid? FiscalPeriodId, string? FiscalPeriodName);

    /// <summary>Rentang Laporan Laba Rugi: periode berjalan (tanggal mulai–akhir).</summary>
    public sealed record IncomeRange(DateOnly? StartDate, DateOnly? EndDate, Guid? FiscalPeriodId, string? FiscalPeriodName);

    /// <summary>Rentang CALK: tanggal laporan (kumulatif hingga tanggal) beserta metadatanya.</summary>
    public sealed record NotesRange(DateOnly? ReportDate, Guid? FiscalPeriodId, string? FiscalPeriodName);

    // ---------- resolusi rentang (§10) ----------

    /// <summary>
    /// Rentang Posisi Keuangan: <c>asOfDate</c> eksplisit menang; <c>fiscalPeriodId</c> mengisi
    /// tanggal laporan yang kosong dengan akhir periode (kumulatif "hingga").
    /// </summary>
    public async Task<(PositionRange? Range, string? Error)> ResolvePositionRangeAsync(DateOnly? asOfDate,
        Guid? fiscalPeriodId, CancellationToken ct)
    {
        var (period, error) = await FindPeriodAsync(fiscalPeriodId, ct);
        if (error is not null) return (null, error);
        return (new PositionRange(asOfDate ?? period?.EndDate, period?.Id, period?.Name), null);
    }

    /// <summary>
    /// Rentang Laba Rugi: tanggal eksplisit menang; <c>fiscalPeriodId</c> mengisi sisi rentang
    /// yang kosong dengan rentang penuh periode tersebut (laporan bersifat period-based).
    /// </summary>
    public async Task<(IncomeRange? Range, string? Error)> ResolveIncomeRangeAsync(DateOnly? startDate,
        DateOnly? endDate, Guid? fiscalPeriodId, CancellationToken ct)
    {
        var (period, error) = await FindPeriodAsync(fiscalPeriodId, ct);
        if (error is not null) return (null, error);
        var start = startDate ?? period?.StartDate;
        var end = endDate ?? period?.EndDate;
        var issue = LedgerRules.ValidateRange(start, end);
        return issue is null
            ? (new IncomeRange(start, end, period?.Id, period?.Name), null)
            : (null, issue);
    }

    /// <summary>Rentang CALK: <c>reportDate</c> eksplisit menang; periode mengisi akhir periode.</summary>
    public async Task<(NotesRange? Range, string? Error)> ResolveNotesRangeAsync(DateOnly? reportDate,
        Guid? fiscalPeriodId, CancellationToken ct)
    {
        var (period, error) = await FindPeriodAsync(fiscalPeriodId, ct);
        if (error is not null) return (null, error);
        return (new NotesRange(reportDate ?? period?.EndDate, period?.Id, period?.Name), null);
    }

    private async Task<(FiscalPeriod? Period, string? Error)> FindPeriodAsync(Guid? fiscalPeriodId, CancellationToken ct)
    {
        if (fiscalPeriodId is not Guid id) return (null, null);
        var period = await db.FiscalPeriods.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return period is null ? (null, "Periode fiskal tidak ditemukan.") : (period, null);
    }

    // ---------- Laporan Posisi Keuangan (§6) ----------

    /// <summary>
    /// Posisi keuangan point-in-time: saldo seluruh akun non-Draft hingga tanggal laporan.
    /// Laba/rugi periode berjalan = Σ pendapatan − Σ beban hingga tanggal yang sama, masuk ke
    /// bagian ekuitas (Phase 5 belum memiliki penutupan periode — §6.3, tanpa double counting).
    /// </summary>
    public async Task<FinancialPositionResponse> GetFinancialPositionAsync(PositionRange range, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking().ToListAsync(ct);
        var movements = await reports.GetMovementsAsync(null, range.AsOfDate, ct: ct);

        var signedByAccount = new Dictionary<Guid, decimal>(accounts.Count);
        decimal totalAsset = 0m, totalLiability = 0m, totalEquity = 0m, revenue = 0m, expense = 0m;
        foreach (var account in accounts.Where(x => !x.IsHeader))
        {
            var movement = movements.GetValueOrDefault(account.Id);
            var signed = LedgerRules.SignedBalance(account.NormalBalance, movement.Debit, movement.Credit);
            signedByAccount[account.Id] = signed;
            switch (account.AccountType)
            {
                case AccountType.Asset: totalAsset += signed; break;
                case AccountType.Liability: totalLiability += signed; break;
                case AccountType.Equity: totalEquity += signed; break;
                case AccountType.Revenue: revenue += signed; break;
                case AccountType.Expense: expense += signed; break;
            }
        }

        var profit = StatementRules.Profit(revenue, expense);
        var totalEquityWithProfit = totalEquity + profit;
        var difference = StatementRules.EquationDifference(totalAsset, totalLiability, totalEquityWithProfit);

        var byId = accounts.ToDictionary(x => x.Id);
        var profitLine = new StatementLineDto(null, string.Empty, "Laba/Rugi Periode Berjalan", profit);
        var sections = new List<StatementSectionDto>
        {
            BuildSection("ASET", accounts, byId, AccountType.Asset, signedByAccount),
            BuildSection("LIABILITAS", accounts, byId, AccountType.Liability, signedByAccount),
            BuildSection("EKUITAS", accounts, byId, AccountType.Equity, signedByAccount, profitLine),
        };

        return new FinancialPositionResponse(range.AsOfDate, range.FiscalPeriodId, range.FiscalPeriodName,
            LedgerRules.FormatRangeLabel(null, range.AsOfDate), sections, totalAsset, totalLiability,
            totalEquityWithProfit, profit, difference, StatementRules.IsBalanced(difference));
    }

    // ---------- Laporan Laba Rugi (§7) ----------

    public async Task<IncomeStatementResponse> GetIncomeStatementAsync(IncomeRange range, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking().ToListAsync(ct);
        var movements = await reports.GetMovementsAsync(range.StartDate, range.EndDate, ct: ct);

        var signedByAccount = new Dictionary<Guid, decimal>(accounts.Count);
        decimal totalRevenue = 0m, totalExpense = 0m;
        foreach (var account in accounts.Where(x => !x.IsHeader && x.AccountType is AccountType.Revenue or AccountType.Expense))
        {
            var movement = movements.GetValueOrDefault(account.Id);
            var signed = LedgerRules.SignedBalance(account.NormalBalance, movement.Debit, movement.Credit);
            signedByAccount[account.Id] = signed;
            if (account.AccountType == AccountType.Revenue) totalRevenue += signed;
            else totalExpense += signed;
        }

        var profit = StatementRules.Profit(totalRevenue, totalExpense);
        var byId = accounts.ToDictionary(x => x.Id);
        var sections = new List<StatementSectionDto>
        {
            BuildSection("PENDAPATAN", accounts, byId, AccountType.Revenue, signedByAccount),
            BuildSection("BEBAN", accounts, byId, AccountType.Expense, signedByAccount),
        };

        return new IncomeStatementResponse(range.StartDate, range.EndDate, range.FiscalPeriodId,
            range.FiscalPeriodName, LedgerRules.FormatRangeLabel(range.StartDate, range.EndDate), sections,
            totalRevenue, totalExpense, profit, StatementRules.IsProfit(profit));
    }

    // ---------- CALK (§8) ----------

    /// <summary>
    /// Dokumen CALK: profil perusahaan dari Phase 2, fakta penyusunan laporan, rincian saldo
    /// non-nol yang diturunkan langsung dari data Posted, plus catatan naratif dikelola pengguna.
    /// Tidak ada satu pun angka finansial yang di-hardcode.
    /// </summary>
    public async Task<NotesResponse> GetNotesAsync(NotesRange range, CancellationToken ct)
    {
        var company = await db.Companies.AsNoTracking().SingleOrDefaultAsync(ct);
        var accounts = await db.Accounts.AsNoTracking().Where(x => !x.IsHeader)
            .OrderBy(x => x.AccountCode).ToListAsync(ct);
        var movements = await reports.GetMovementsAsync(null, range.ReportDate, ct: ct);

        var details = new List<StatementAccountDetailDto>(accounts.Count);
        foreach (var account in accounts)
        {
            var movement = movements.GetValueOrDefault(account.Id);
            var signed = LedgerRules.SignedBalance(account.NormalBalance, movement.Debit, movement.Credit);
            if (signed == 0m) continue;
            details.Add(new StatementAccountDetailDto(account.Id, account.AccountCode, account.AccountName,
                account.AccountType, account.NormalBalance, signed));
        }

        var notes = await db.FinancialNotes.AsNoTracking()
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Title)
            .Select(x => new FinancialNoteDto(x.Id, x.Title, x.Content, x.CreatedAt, x.UpdatedAt, x.CreatedBy, x.UpdatedBy))
            .ToListAsync(ct);

        var basis = new StatementBasisDto(
            Metode: "Double-entry",
            Dasar: "Akrual",
            MataUang: company?.CurrencyCode ?? "IDR",
            SumberData: "Jurnal berstatus Posted (termasuk pasangan reversal); Draft tidak dihitung");

        return new NotesResponse(company is null ? null : CompanyResponse.From(company), range.ReportDate,
            range.FiscalPeriodId, range.FiscalPeriodName,
            LedgerRules.FormatRangeLabel(null, range.ReportDate), basis, details, notes);
    }

    // ---------- pengelolaan catatan CALK (§8.3: staging atomik bersama audit log) ----------

    /// <summary>
    /// Menyiapkan (staging, tanpa SaveChanges) catatan baru agar endpoint dapat menyimpan
    /// perubahan + entri audit log dalam satu <c>SaveChangesAsync</c> atomik — mengikuti
    /// pola <see cref="AuditWriter.Add"/> yang dipakai seluruh endpoint tulis Finora.
    /// </summary>
    public (FinancialNote? Note, string? Error) PrepareCreate(string? title, string? content, Guid? userId)
    {
        var issue = ValidateNote(title, content);
        if (issue is not null) return (null, issue);

        var note = new FinancialNote
        {
            Id = Guid.NewGuid(),
            Title = title!.Trim(),
            Content = content!.Trim(),
            CreatedBy = userId,
            UpdatedBy = userId
        };
        db.FinancialNotes.Add(note);
        return (note, null);
    }

    /// <summary>Menyiapkan perubahan catatan yang ada; error "tidak ditemukan" bila id tak ada.</summary>
    public (FinancialNote? Note, string? Error) PrepareUpdate(Guid id, string? title, string? content, Guid? userId)
    {
        var issue = ValidateNote(title, content);
        if (issue is not null) return (null, issue);

        var note = db.FinancialNotes.FirstOrDefault(x => x.Id == id);
        if (note is null) return (null, "Catatan tidak ditemukan.");

        note.Title = title!.Trim();
        note.Content = content!.Trim();
        note.UpdatedBy = userId;
        return (note, null);
    }

    /// <summary>Menyiapkan penghapusan catatan; null bila tidak ditemukan.</summary>
    public FinancialNote? PrepareDelete(Guid id)
    {
        var note = db.FinancialNotes.FirstOrDefault(x => x.Id == id);
        if (note is not null) db.FinancialNotes.Remove(note);
        return note;
    }

    /// <summary>Apakah error berarti "tidak ditemukan" (404) — selain itu validasi (400).</summary>
    public static bool IsNotFound(string? error) => error == "Catatan tidak ditemukan.";

    private static string? ValidateNote(string? title, string? content)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Trim().Length > 200)
            return "Judul catatan wajib diisi dan maksimal 200 karakter.";
        if (string.IsNullOrWhiteSpace(content) || content.Trim().Length > 4000)
            return "Isi catatan wajib diisi dan maksimal 4000 karakter.";
        return null;
    }

    /// <summary>DTO catatan — dipakai endpoint setelah SaveChanges agar timestamp sudah terisi.</summary>
    public static FinancialNoteDto ToDto(FinancialNote note) =>
        new(note.Id, note.Title, note.Content, note.CreatedAt, note.UpdatedAt, note.CreatedBy, note.UpdatedBy);

    // ---------- penyusunan bagian laporan ----------

    /// <summary>
    /// Menyusun satu bagian laporan: akun non-header bertipe sesuai, dikelompokkan di bawah
    /// header interim terdekat (mis. "ASET LANCAR"); anak langsung akar tampil tanpa subjudul.
    /// <paramref name="extraLine"/> menyisipkan baris turunan (Laba/Rugi Periode Berjalan).
    /// </summary>
    private static StatementSectionDto BuildSection(string title, List<Account> accounts,
        Dictionary<Guid, Account> byId, AccountType type, IReadOnlyDictionary<Guid, decimal> signedByAccount,
        StatementLineDto? extraLine = null)
    {
        var groups = new List<StatementGroupDto>();
        var byHeader = new Dictionary<Guid, StatementGroupDto>();
        var direct = new List<StatementLineDto>();

        var ordered = accounts
            .Where(x => !x.IsHeader && x.AccountType == type)
            .OrderBy(x => x.DisplayOrder)
            .ThenBy(x => x.AccountCode, StringComparer.Ordinal);

        foreach (var account in ordered)
        {
            var line = new StatementLineDto(account.Id, account.AccountCode, account.AccountName,
                signedByAccount.GetValueOrDefault(account.Id));
            var header = FindGroupHeader(account, byId);
            if (header is null)
            {
                direct.Add(line);
                continue;
            }
            if (!byHeader.TryGetValue(header.Id, out var group))
            {
                group = new StatementGroupDto(header.AccountName, new List<StatementLineDto>(), 0m);
                byHeader[header.Id] = group;
                groups.Add(group);
            }
            group.Lines.Add(line);
        }

        // Baris turunan (Laba/Rugi Periode Berjalan) menempel pada kelompok langsung bila ada,
        // atau kelompok pertama bila seluruh akun bagian terkelompok.
        if (extraLine is not null)
        {
            if (direct.Count > 0 || groups.Count == 0) direct.Add(extraLine);
            else groups[0].Lines.Add(extraLine);
        }
        if (direct.Count > 0)
            groups.Add(new StatementGroupDto(null, direct, direct.Sum(x => x.Amount)));

        // Total tiap kelompok dihitung ulang dari barisnya setelah semua baris masuk,
        // karena StatementGroupDto adalah record immutable (Total tidak bisa di-set di tempat).
        groups = groups
            .Select(g => new StatementGroupDto(g.Title, g.Lines, g.Lines.Sum(l => l.Amount)))
            .ToList();

        // Total bagian dihitung ulang dari seluruh baris agar selalu = jumlah kelompok.
        var total = groups.Sum(x => x.Lines.Sum(line => line.Amount));
        return new StatementSectionDto(title, groups, total);
    }

    /// <summary>
    /// Header interim terdekat untuk pengelompokan: bila induk langsung adalah header akar
    /// (mis. "1 ASET") atau tidak ada, akun tampil langsung di bawah bagian.
    /// </summary>
    private static Account? FindGroupHeader(Account account, IReadOnlyDictionary<Guid, Account> byId)
    {
        var current = account;
        var guard = 0;
        while (current.ParentAccountId is Guid parentId && guard++ < 32)
        {
            if (!byId.TryGetValue(parentId, out var parent)) return null;
            if (parent.IsHeader)
                return parent.ParentAccountId is null ? null : parent;
            current = parent;
        }
        return null;
    }
}
