using System.Security.Claims;
using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Finora.API.Endpoints;

public static class JournalEndpoints
{
    public static void MapJournalEndpoints(this WebApplication app)
    {
        var journals = app.MapGroup("/api/v1/journals").RequireAuthorization("Authenticated");

        journals.MapGet("", ListJournalsAsync);
        journals.MapGet("/next-number", NextNumberAsync);
        journals.MapGet("/{id:guid}", GetJournalAsync);
        journals.MapGet("/{id:guid}/audit-history", AuditHistoryAsync).RequireAuthorization("Administrator");

        journals.MapPost("", CreateJournalAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        journals.MapPut("/{id:guid}", UpdateJournalAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        journals.MapDelete("/{id:guid}", DeleteJournalAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        journals.MapPost("/{id:guid}/post", PostJournalAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        journals.MapPost("/{id:guid}/reverse", ReverseJournalAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static Guid? CurrentUserId(HttpContext context) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static IResult JournalNotFound() =>
        Results.NotFound(new ApiResponse<object>(false, "Jurnal tidak ditemukan.", null));

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static IResult StatusConflict(JournalStatus status, string action) => Results.Conflict(
        new ApiResponse<object>(false, status == JournalStatus.Posted
            ? $"Jurnal berstatus Posted tidak dapat {action}. Gunakan reversal untuk koreksi."
            : $"Jurnal berstatus Reversed tidak dapat {action}.", null));

    private static async Task<IResult> ListJournalsAsync(FinoraDbContext db, string? search, DateOnly? startDate,
        DateOnly? endDate, Guid? fiscalPeriodId, Guid? accountId, JournalStatus? status, Guid? createdBy,
        int page = 1, int pageSize = 20, string? sort = null, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.JournalEntries.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.JournalNumber.Contains(term) || x.Description.Contains(term) ||
                (x.ReferenceNumber != null && x.ReferenceNumber.Contains(term)));
        }
        if (startDate.HasValue) query = query.Where(x => x.JournalDate >= startDate.Value);
        if (endDate.HasValue) query = query.Where(x => x.JournalDate <= endDate.Value);
        if (fiscalPeriodId.HasValue) query = query.Where(x => x.FiscalPeriodId == fiscalPeriodId.Value);
        if (accountId.HasValue) query = query.Where(x => x.Lines.Any(l => l.AccountId == accountId.Value));
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        if (createdBy.HasValue) query = query.Where(x => x.CreatedBy == createdBy.Value);

        var total = await query.CountAsync(ct);

        var trimmed = string.IsNullOrWhiteSpace(sort) ? null : sort.Trim();
        var descending = trimmed is null || trimmed.StartsWith('-');
        var key = trimmed is null ? "journaldate" : (descending ? trimmed[1..] : trimmed).ToLowerInvariant();
        IOrderedQueryable<JournalEntry> ordered = key switch
        {
            "journalnumber" => descending ? query.OrderByDescending(x => x.JournalNumber) : query.OrderBy(x => x.JournalNumber),
            "totaldebit" => descending ? query.OrderByDescending(x => x.TotalDebit) : query.OrderBy(x => x.TotalDebit),
            "totalcredit" => descending ? query.OrderByDescending(x => x.TotalCredit) : query.OrderBy(x => x.TotalCredit),
            "status" => descending ? query.OrderByDescending(x => x.Status) : query.OrderBy(x => x.Status),
            "createdat" => descending ? query.OrderByDescending(x => x.CreatedAt) : query.OrderBy(x => x.CreatedAt),
            "journaldate" => descending
                ? query.OrderByDescending(x => x.JournalDate).ThenByDescending(x => x.JournalNumber)
                : query.OrderBy(x => x.JournalDate).ThenBy(x => x.JournalNumber),
            _ => descending
                ? query.OrderByDescending(x => x.JournalDate).ThenByDescending(x => x.JournalNumber)
                : query.OrderBy(x => x.JournalDate).ThenBy(x => x.JournalNumber),
        };

        var items = await ordered.Skip((page - 1) * pageSize).Take(pageSize).Select(x => new JournalSummaryDto(
            x.Id, x.JournalNumber, x.JournalDate, x.Description, x.ReferenceNumber, x.Status,
            x.TotalDebit, x.TotalCredit, x.FiscalPeriodId, x.FiscalPeriod!.Name,
            db.Users.Where(u => u.Id == x.CreatedBy).Select(u => u.FullName).FirstOrDefault(),
            x.CreatedAt)).ToListAsync(ct);

        return Results.Ok(new ApiResponse<object>(true, "Daftar jurnal.", new { items, total, page, pageSize }));
    }

    private static async Task<IResult> NextNumberAsync(FinoraDbContext db, int? year, CancellationToken ct)
    {
        var targetYear = year ?? DateTimeOffset.UtcNow.Year;
        if (targetYear is < 1900 or > 9999) return Invalid("Tahun tidak valid.");
        var lastNumber = await db.JournalSequences.AsNoTracking()
            .Where(x => x.Year == targetYear).Select(x => x.LastNumber).FirstOrDefaultAsync(ct);
        var next = lastNumber + 1;
        return Results.Ok(new ApiResponse<object>(true, "Nomor jurnal berikutnya.",
            new JournalNextNumberDto(JournalRules.FormatNumber(targetYear, next), targetYear)));
    }

    private static async Task<IResult> GetJournalAsync(Guid id, FinoraDbContext db, CancellationToken ct)
    {
        var dto = await MapDetailAsync(db, id, ct);
        return dto is null ? JournalNotFound() : Results.Ok(new ApiResponse<object>(true, "Detail jurnal.", dto));
    }

    private static async Task<IResult> AuditHistoryAsync(Guid id, FinoraDbContext db, int page = 1,
        int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        if (!await db.JournalEntries.AsNoTracking().AnyAsync(x => x.Id == id, ct)) return JournalNotFound();
        var entityId = id.ToString();
        var query = db.AuditLogs.AsNoTracking()
            .Where(x => x.EntityName == "JournalEntry" && x.EntityId == entityId);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(x => x.CreatedAt).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new JournalAuditDto(x.Id, x.Action, x.EntityName, x.EntityId, x.Description,
                db.Users.Where(u => u.Id == x.UserId).Select(u => u.FullName).FirstOrDefault(), x.CreatedAt))
            .ToListAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Riwayat audit jurnal.", new { items, total, page, pageSize }));
    }

    private static async Task<IResult> CreateJournalAsync(JournalRequest request, FinoraDbContext db, AuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        var issue = await ValidateRequestAsync(db, request, ct);
        if (issue is not null) return Invalid(issue);

        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var lastNumber = await AllocateNumberAsync(db, request.JournalDate.Year, now, ct);
            var (debit, credit) = JournalRules.ComputeTotals(request.Lines.Select(x => (x.Debit, x.Credit)));
            var entry = new JournalEntry
            {
                Id = Guid.NewGuid(),
                JournalNumber = JournalRules.FormatNumber(request.JournalDate.Year, lastNumber),
                JournalDate = request.JournalDate,
                Description = request.Description.Trim(),
                ReferenceNumber = string.IsNullOrWhiteSpace(request.ReferenceNumber) ? null : request.ReferenceNumber.Trim(),
                Status = JournalStatus.Draft,
                TotalDebit = debit,
                TotalCredit = credit,
                FiscalPeriodId = request.FiscalPeriodId,
                CreatedBy = userId,
                Lines = request.Lines.Select((line, index) => new JournalLine
                {
                    Id = Guid.NewGuid(),
                    AccountId = line.AccountId,
                    Description = string.IsNullOrWhiteSpace(line.Description) ? null : line.Description.Trim(),
                    Debit = line.Debit,
                    Credit = line.Credit,
                    LineNumber = index + 1
                }).ToList()
            };
            db.JournalEntries.Add(entry);
            audit.Add(userId, "JournalCreated", "JournalEntry", entry.Id.ToString(),
                $"Jurnal {entry.JournalNumber} dibuat sebagai Draft ({request.Lines.Count} baris, total Rp{debit:N2}).", context);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Created($"/api/v1/journals/{entry.Id}",
                new ApiResponse<object>(true, "Jurnal dibuat sebagai Draft.", await MapDetailAsync(db, entry.Id, ct)));
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_JournalEntries_JournalNumber" })
        {
            return Results.Conflict(new ApiResponse<object>(false, "Nomor jurnal bentrok. Silakan coba lagi.", null));
        }
    }

    private static async Task<IResult> UpdateJournalAsync(Guid id, JournalRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var entry = await db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entry is null) return JournalNotFound();
        if (entry.Status != JournalStatus.Draft) return StatusConflict(entry.Status, "diubah");

        var issue = await ValidateRequestAsync(db, request, ct);
        if (issue is not null) return Invalid(issue);

        var userId = CurrentUserId(context);
        var previous = $"sebelumnya {entry.Lines.Count} baris, total Rp{entry.TotalDebit:N2}/Rp{entry.TotalCredit:N2}";
        var (debit, credit) = JournalRules.ComputeTotals(request.Lines.Select(x => (x.Debit, x.Credit)));
        entry.JournalDate = request.JournalDate;
        entry.Description = request.Description.Trim();
        entry.ReferenceNumber = string.IsNullOrWhiteSpace(request.ReferenceNumber) ? null : request.ReferenceNumber.Trim();
        entry.FiscalPeriodId = request.FiscalPeriodId;
        entry.TotalDebit = debit;
        entry.TotalCredit = credit;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // Hapus baris lama lebih dulu agar aman terhadap unique (JournalEntryId, LineNumber).
            db.JournalLines.RemoveRange(entry.Lines);
            await db.SaveChangesAsync(ct);

            // Baris baru didaftarkan langsung ke DbSet, bukan lewat navigation principal yang sudah
            // ter-track: karena primary key Guid sudah disetel, EF melacaknya sebagai Unchanged/
            // Modified (bukan Added), sehingga SaveChanges mengirim UPDATE 0 baris → 409.
            entry.Lines.Clear();
            var newLines = new List<JournalLine>();
            var lineNumber = 1;
            foreach (var line in request.Lines)
            {
                newLines.Add(new JournalLine
                {
                    Id = Guid.NewGuid(),
                    JournalEntryId = entry.Id,
                    AccountId = line.AccountId,
                    Description = string.IsNullOrWhiteSpace(line.Description) ? null : line.Description.Trim(),
                    Debit = line.Debit,
                    Credit = line.Credit,
                    LineNumber = lineNumber++
                });
            }
            db.JournalLines.AddRange(newLines);
            audit.Add(userId, "JournalUpdated", "JournalEntry", entry.Id.ToString(),
                $"Jurnal {entry.JournalNumber} diperbarui ({previous} → {request.Lines.Count} baris, total Rp{debit:N2}/Rp{credit:N2}).", context);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Jurnal telah berubah atau diposting oleh pengguna lain. Muat ulang dan coba lagi.", null));
        }

        return Results.Ok(new ApiResponse<object>(true, "Jurnal diperbarui.", await MapDetailAsync(db, id, ct)));
    }

    private static async Task<IResult> DeleteJournalAsync(Guid id, FinoraDbContext db, AuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        var entry = await db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entry is null) return JournalNotFound();
        if (entry.Status != JournalStatus.Draft) return StatusConflict(entry.Status, "dihapus");

        var number = entry.JournalNumber;
        db.JournalLines.RemoveRange(entry.Lines);
        db.JournalEntries.Remove(entry);
        audit.Add(CurrentUserId(context), "JournalDeleted", "JournalEntry", id.ToString(),
            $"Jurnal {number} (Draft) dihapus permanen.", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Jurnal telah diposting oleh pengguna lain dan tidak dapat dihapus.", null));
        }
        return Results.Ok(new ApiResponse<object>(true, "Jurnal dihapus.", new { id }));
    }

    private static async Task<IResult> PostJournalAsync(Guid id, FinoraDbContext db, AuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;

        // Baca dan validasi penuh lebih dulu tanpa mengubah apa pun, agar jurnal yang tidak valid
        // (tidak seimbang, satu baris, periode tutup, akun inactive/header) selalu mendapat 400
        // dan klaim status tidak pernah melanggar CK_JournalEntries_PostedBalanced.
        var entry = await db.JournalEntries.AsNoTracking()
            .Include(x => x.FiscalPeriod)
            .Include(x => x.Lines).ThenInclude(l => l.Account)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entry is null) return JournalNotFound();
        if (entry.Status != JournalStatus.Draft)
            return Results.Conflict(new ApiResponse<object>(false, "Hanya jurnal Draft yang dapat diposting.", null));

        var totalDebit = entry.Lines.Sum(l => l.Debit);
        var totalCredit = entry.Lines.Sum(l => l.Credit);
        var issue = JournalRules.ValidateForPosting(entry.Lines.Count, totalDebit, totalCredit);
        if (issue is null && entry.FiscalPeriod is null) issue = "Periode fiskal tidak ditemukan.";
        if (issue is null && entry.FiscalPeriod!.Status != FiscalPeriodStatus.Open)
            issue = "Periode fiskal harus berstatus Open untuk posting.";
        if (issue is null)
            issue = JournalRules.ValidateDateWithinPeriod(entry.JournalDate, entry.FiscalPeriod!.StartDate, entry.FiscalPeriod!.EndDate);
        if (issue is null)
        {
            foreach (var line in entry.Lines.OrderBy(l => l.LineNumber))
            {
                var account = line.Account;
                if (account is null) { issue = $"Baris {line.LineNumber}: akun tidak ditemukan."; break; }
                if (!account.IsActive) { issue = $"Baris {line.LineNumber}: akun {account.AccountCode} tidak aktif."; break; }
                if (account.IsHeader) { issue = $"Baris {line.LineNumber}: akun {account.AccountCode} adalah akun header dan tidak dapat digunakan."; break; }
            }
        }
        if (issue is not null) return Invalid(issue);

        // Klaim atomik Draft → Posted di dalam transaksi. `UpdatedAt` menjadi penjaga optimis:
        // edit bersamaan mengubah UpdatedAt sehingga klaim gagal (409), sementara total yang
        // divalidasi ikut ditulis agar CHECK PostedBalanced selalu terpenuhi.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var claimed = await db.JournalEntries
            .Where(x => x.Id == id && x.Status == JournalStatus.Draft && x.UpdatedAt == entry.UpdatedAt)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, JournalStatus.Posted)
                .SetProperty(x => x.TotalDebit, totalDebit)
                .SetProperty(x => x.TotalCredit, totalCredit)
                .SetProperty(x => x.PostedBy, userId)
                .SetProperty(x => x.PostedAt, now)
                .SetProperty(x => x.UpdatedAt, now), ct);
        if (claimed == 0)
        {
            await transaction.RollbackAsync(ct);
            var current = await db.JournalEntries.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (current is null) return JournalNotFound();
            return current.Status != JournalStatus.Draft
                ? Results.Conflict(new ApiResponse<object>(false, "Hanya jurnal Draft yang dapat diposting.", null))
                : Results.Conflict(new ApiResponse<object>(false,
                    "Jurnal telah berubah oleh pengguna lain. Muat ulang dan coba lagi.", null));
        }

        audit.Add(userId, "JournalPosted", "JournalEntry", entry.Id.ToString(),
            $"Jurnal {entry.JournalNumber} diposting (total Rp{totalDebit:N2} = Rp{totalCredit:N2}).", context);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Jurnal diposting.", await MapDetailAsync(db, id, ct)));
    }

    private static async Task<IResult> ReverseJournalAsync(Guid id, JournalReverseRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        if (request.JournalDate == default) return Invalid("Tanggal reversal wajib diisi.");
        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        var original = await db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (original is null) return JournalNotFound();
        if (original.Status == JournalStatus.Draft)
            return Results.Conflict(new ApiResponse<object>(false, "Hanya jurnal Posted yang dapat di-reverse.", null));
        if (original.Status == JournalStatus.Reversed)
            return Results.Conflict(new ApiResponse<object>(false, "Jurnal sudah pernah di-reverse.", null));

        // Tanggal reversal wajib berada di periode fiskal Open. Jika beberapa periode mencakup
        // tanggal tersebut (mis. bulanan dan tahunan), periode paling spesifik (rentang tersempit)
        // yang berlaku — konsisten dengan periode yang menaungi transaksi pada tanggal itu.
        var periods = await db.FiscalPeriods.AsNoTracking()
            .Where(x => x.StartDate <= request.JournalDate && request.JournalDate <= x.EndDate)
            .ToListAsync(ct);
        if (periods.Count == 0) return Invalid("Tidak ada periode fiskal untuk tanggal reversal.");
        var period = periods.OrderBy(x => x.EndDate.DayNumber - x.StartDate.DayNumber).First();
        if (period.Status != FiscalPeriodStatus.Open) return Invalid("Periode fiskal tanggal reversal harus berstatus Open.");

        // Klaim atomik Posted → Reversed: mencegah reversal ganda secara bersamaan.
        var claimed = await db.JournalEntries
            .Where(x => x.Id == id && x.Status == JournalStatus.Posted)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, JournalStatus.Reversed)
                .SetProperty(x => x.ReversedBy, userId)
                .SetProperty(x => x.ReversedAt, now)
                .SetProperty(x => x.UpdatedAt, now), ct);
        if (claimed == 0)
        {
            await transaction.RollbackAsync(ct);
            return Results.Conflict(new ApiResponse<object>(false, "Jurnal tidak berstatus Posted atau sudah pernah di-reverse.", null));
        }

        try
        {
            var lastNumber = await AllocateNumberAsync(db, request.JournalDate.Year, now, ct);
            var reversalDescription = $"Reversal dari {original.JournalNumber}: {original.Description}";
            if (reversalDescription.Length > 500) reversalDescription = reversalDescription[..500];
            var reversal = new JournalEntry
            {
                Id = Guid.NewGuid(),
                JournalNumber = JournalRules.FormatNumber(request.JournalDate.Year, lastNumber),
                JournalDate = request.JournalDate,
                Description = reversalDescription,
                ReferenceNumber = null,
                Status = JournalStatus.Posted,
                TotalDebit = original.TotalDebit,
                TotalCredit = original.TotalCredit,
                FiscalPeriodId = period.Id,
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
            db.JournalEntries.Add(reversal);
            audit.Add(userId, "JournalReversed", "JournalEntry", original.Id.ToString(),
                $"Jurnal {original.JournalNumber} di-reverse oleh {reversal.JournalNumber} pada {request.JournalDate:yyyy-MM-dd}.", context);
            // Jurnal reversal sendiri juga meninggalkan jejak audit agar riwayatnya tidak kosong.
            audit.Add(userId, "JournalCreated", "JournalEntry", reversal.Id.ToString(),
                $"Jurnal {reversal.JournalNumber} dibuat sebagai reversal dari {original.JournalNumber} pada {request.JournalDate:yyyy-MM-dd}.", context);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Created($"/api/v1/journals/{reversal.Id}",
                new ApiResponse<object>(true, "Jurnal berhasil di-reverse.", await MapDetailAsync(db, reversal.Id, ct)));
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_JournalEntries_ReversalOfJournalId" })
        {
            return Results.Conflict(new ApiResponse<object>(false, "Jurnal sudah pernah di-reverse.", null));
        }
    }

    /// <summary>
    /// Mengalokasikan nomor jurnal tahunan secara atomik: INSERT ... ON CONFLICT DO NOTHING
    /// lalu UPDATE ... +1 (row lock) sehingga permintaan bersamaan selalu mendapat nomor berbeda.
    /// Harus dipanggil di dalam transaksi bersama dengan penyimpanan jurnal.
    /// </summary>
    private static async Task<int> AllocateNumberAsync(FinoraDbContext db, int year, DateTimeOffset now, CancellationToken ct)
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

    private static async Task<string?> ValidateRequestAsync(FinoraDbContext db, JournalRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Description)) return "Deskripsi jurnal wajib diisi.";
        if (request.Description.Trim().Length > 500) return "Deskripsi jurnal maksimal 500 karakter.";
        if (!string.IsNullOrWhiteSpace(request.ReferenceNumber) && request.ReferenceNumber.Trim().Length > 100)
            return "Nomor referensi maksimal 100 karakter.";
        if (request.Lines is null || request.Lines.Count == 0) return "Jurnal minimal memiliki satu baris.";
        var draftIssue = JournalRules.ValidateDraftLines(request.Lines.Count);
        if (draftIssue is not null) return draftIssue;

        var period = await db.FiscalPeriods.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.FiscalPeriodId, ct);
        if (period is null) return "Periode fiskal tidak ditemukan.";
        var dateIssue = JournalRules.ValidateDateWithinPeriod(request.JournalDate, period.StartDate, period.EndDate);
        if (dateIssue is not null) return dateIssue;

        var accountIds = request.Lines.Select(x => x.AccountId).Distinct().ToList();
        var accounts = await db.Accounts.AsNoTracking().Where(x => accountIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        for (var i = 0; i < request.Lines.Count; i++)
        {
            var line = request.Lines[i];
            var lineNumber = i + 1;
            var amountIssue = JournalRules.ValidateLineAmount(line.Debit, line.Credit, lineNumber);
            if (amountIssue is not null) return amountIssue;
            if (!accounts.TryGetValue(line.AccountId, out var account)) return $"Baris {lineNumber}: akun tidak ditemukan.";
            if (!account.IsActive) return $"Baris {lineNumber}: akun {account.AccountCode} tidak aktif.";
            if (account.IsHeader) return $"Baris {lineNumber}: akun {account.AccountCode} adalah akun header dan tidak dapat digunakan.";
            if (line.Description is not null && line.Description.Trim().Length > 500)
                return $"Baris {lineNumber}: deskripsi maksimal 500 karakter.";
        }
        return null;
    }

    private static async Task<JournalDetailDto?> MapDetailAsync(FinoraDbContext db, Guid id, CancellationToken ct)
    {
        var entry = await db.JournalEntries.AsNoTracking()
            .Include(x => x.FiscalPeriod)
            .Include(x => x.ReversalOf)
            .Include(x => x.Lines).ThenInclude(l => l.Account)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entry is null) return null;

        var userIds = new[] { entry.CreatedBy, entry.PostedBy, entry.ReversedBy }
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
        var names = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        string? NameOf(Guid? userId) => userId.HasValue && names.TryGetValue(userId.Value, out var name) ? name : null;

        var reversedBy = await db.JournalEntries.AsNoTracking()
            .Where(x => x.ReversalOfJournalId == id)
            .Select(x => new JournalReferenceDto(x.Id, x.JournalNumber))
            .FirstOrDefaultAsync(ct);

        return new JournalDetailDto(
            entry.Id, entry.JournalNumber, entry.JournalDate, entry.Description, entry.ReferenceNumber,
            entry.Status, entry.TotalDebit, entry.TotalCredit,
            new JournalPeriodDto(entry.FiscalPeriod!.Id, entry.FiscalPeriod!.Name, entry.FiscalPeriod!.StartDate,
                entry.FiscalPeriod!.EndDate, entry.FiscalPeriod!.Status),
            entry.Lines.OrderBy(l => l.LineNumber).Select(l => new JournalLineDto(l.LineNumber, l.AccountId,
                l.Account!.AccountCode, l.Account!.AccountName, l.Description, l.Debit, l.Credit)).ToList(),
            NameOf(entry.CreatedBy), entry.CreatedAt, entry.UpdatedAt,
            NameOf(entry.PostedBy), entry.PostedAt,
            NameOf(entry.ReversedBy), entry.ReversedAt,
            entry.ReversalOf is null ? null : new JournalReferenceDto(entry.ReversalOf.Id, entry.ReversalOf.JournalNumber),
            reversedBy);
    }
}
