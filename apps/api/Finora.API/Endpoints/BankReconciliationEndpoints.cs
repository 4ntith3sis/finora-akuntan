using System.Security.Claims;
using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Bank Reconciliation (Phase 6 §9): daftar/detail, input statement manual, match/unmatch
/// 1:1 (nominal + arah persis), dan penyelesaian terkontrol. Modul ini HANYA membaca saldo
/// — tidak pernah menulis jurnal atau mengubah saldo transaksi. Ringkasan menghitung
/// Difference = mutasi statement − mutasi modul internal, serta LedgerVariance = mutasi GL −
/// mutasi modul (jurnal di luar modul) yang memblokir penyelesaian.
/// </summary>
public static class BankReconciliationEndpoints
{
    public static void MapBankReconciliationEndpoints(this WebApplication app)
    {
        var reconciliations = app.MapGroup("/api/v1/bank/reconciliations")
            .RequireAuthorization("Authenticated");

        reconciliations.MapGet("", ListReconciliationsAsync);
        reconciliations.MapGet("/{id:guid}", GetReconciliationAsync);
        reconciliations.MapPost("", CreateReconciliationAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        reconciliations.MapPut("/{id:guid}", UpdateReconciliationAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        reconciliations.MapPost("/{id:guid}/statement-lines", AddStatementLineAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        reconciliations.MapDelete("/{id:guid}/statement-lines/{lineId:guid}", DeleteStatementLineAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        reconciliations.MapPost("/{id:guid}/match", MatchAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        reconciliations.MapPost("/{id:guid}/unmatch", UnmatchAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        reconciliations.MapPost("/{id:guid}/complete", CompleteAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static Guid? CurrentUserId(HttpContext context) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static IResult RecNotFound() =>
        Results.NotFound(new ApiResponse<object>(false, "Rekonsiliasi tidak ditemukan.", null));

    private static string Mask(string? number) => CashBankRules.MaskAccountNumber(number);

    // ---------- Validasi input ----------

    private static string? ValidateReconciliationRequest(ReconciliationRequest request)
    {
        if (request.BankAccountId == Guid.Empty) return "Rekening bank wajib dipilih.";
        if (request.PeriodStart == default || request.PeriodEnd == default)
            return "Periode rekonsiliasi wajib diisi.";
        if (request.PeriodEnd < request.PeriodStart)
            return "Tanggal akhir periode harus setelah atau sama dengan tanggal awal.";
        if (request.OpeningBalance < 0 || request.ClosingBalance < 0)
            return "Saldo statement tidak boleh negatif.";
        if (!JournalRules.HasMaxTwoDecimals(request.OpeningBalance) ||
            !JournalRules.HasMaxTwoDecimals(request.ClosingBalance))
            return "Saldo statement maksimal dua desimal.";
        return null;
    }

    private static string? ValidateLineRequest(StatementLineRequest request, DateOnly periodStart, DateOnly periodEnd)
    {
        if (request.TransactionDate == default) return "Tanggal baris statement wajib diisi.";
        if (request.TransactionDate < periodStart || request.TransactionDate > periodEnd)
            return "Tanggal baris statement harus berada di dalam periode rekonsiliasi.";
        if (string.IsNullOrWhiteSpace(request.Description)) return "Deskripsi baris statement wajib diisi.";
        if (request.Description.Trim().Length > 500) return "Deskripsi baris statement maksimal 500 karakter.";
        if (request.ReferenceNumber is { Length: > 100 }) return "Nomor referensi maksimal 100 karakter.";
        if (request.ExternalReference is { Length: > 100 }) return "Referensi eksternal maksimal 100 karakter.";
        if (request.Debit < 0 || request.Credit < 0) return "Nominal penarikan/setoran tidak boleh negatif.";
        if (request.Debit > 0 && request.Credit > 0)
            return "Isi salah satu sisi saja: Debit (penarikan) ATAU Credit (setoran).";
        if (request.Debit == 0 && request.Credit == 0) return "Nominal baris statement harus lebih besar dari nol.";
        if (!JournalRules.HasMaxTwoDecimals(request.Debit) || !JournalRules.HasMaxTwoDecimals(request.Credit))
            return "Nominal baris statement maksimal dua desimal.";
        return null;
    }

    /// <summary>Efek satu transaksi bank internal terhadap saldo buku rekening bank (masuk + / keluar −).</summary>
    private static decimal EffectOnBank(BankTransactionType type, decimal amount, Guid? transferDestinationAccountId,
        Guid bankCoaId) => type switch
    {
        BankTransactionType.Receipt => amount,
        BankTransactionType.Payment => -amount,
        _ => transferDestinationAccountId == bankCoaId ? amount : -amount
    };

    // ---------- Daftar & detail ----------

    private static async Task<IResult> ListReconciliationsAsync(FinoraDbContext db, Guid? bankAccountId,
        ReconciliationStatus? status, int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.BankReconciliations.AsNoTracking();
        if (bankAccountId.HasValue) query = query.Where(x => x.BankAccountId == bankAccountId.Value);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.PeriodStart).ThenBy(x => x.BankAccount!.BankName)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new
            {
                x.Id,
                x.BankAccountId,
                BankName = x.BankAccount!.BankName,
                AccountNumberRaw = x.BankAccount.AccountNumber,
                x.PeriodStart,
                x.PeriodEnd,
                x.Status,
                x.OpeningBalance,
                x.ClosingBalance,
                LineCount = x.Lines.Count,
                MatchedCount = x.Lines.Count(l => l.MatchStatus == StatementMatchStatus.Matched)
            }).ToListAsync(ct);
        var items = rows.Select(x => new ReconciliationListItemDto(
            x.Id, x.BankAccountId, x.BankName, Mask(x.AccountNumberRaw), x.PeriodStart, x.PeriodEnd, x.Status,
            x.OpeningBalance, x.ClosingBalance, x.LineCount, x.MatchedCount)).ToList();
        return Results.Ok(new ApiResponse<object>(true, "Daftar rekonsiliasi bank.", new { items, total, page, pageSize }));
    }

    private static async Task<IResult> GetReconciliationAsync(Guid id, FinoraDbContext db,
        AccountingReportService reports, CancellationToken ct)
    {
        var rec = await db.BankReconciliations.AsNoTracking()
            .Include(x => x.BankAccount).ThenInclude(a => a!.Account)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (rec is null) return RecNotFound();

        var lines = await db.StatementLines.AsNoTracking()
            .Where(x => x.ReconciliationId == id).OrderBy(x => x.TransactionDate).ThenBy(x => x.Id)
            .ToListAsync(ct);
        var (summary, unmatched) = await BuildSummaryAsync(db, reports, rec, lines, ct);
        var dto = await MapDetailAsync(db, rec, lines, summary, unmatched, ct);
        return Results.Ok(new ApiResponse<object>(true, "Detail rekonsiliasi bank.", dto));
    }

    // ---------- Mesin ringkasan (§9.6) ----------

    private sealed record SummaryResult(ReconciliationSummaryDto Summary, List<UnmatchedTransactionDto> Unmatched);

    private static async Task<SummaryResult> BuildSummaryAsync(FinoraDbContext db, AccountingReportService reports,
        BankReconciliation rec, List<StatementLine> lines, CancellationToken ct)
    {
        var bankCoaId = rec.BankAccount!.AccountId;

        // Mutasi modul internal: seluruh transaksi bank Posted pada periode yang menaungi
        // rekening ini (baris utama bank + transfer tujuan bank ini).
        var moduleRows = await db.BankTransactions.AsNoTracking()
            .Where(x => x.Status == JournalStatus.Posted &&
                x.TransactionDate >= rec.PeriodStart && x.TransactionDate <= rec.PeriodEnd &&
                (x.BankAccountId == rec.BankAccountId ||
                 (x.Type == BankTransactionType.Transfer && x.TransferDestinationAccountId == bankCoaId)))
            .Select(x => new
            {
                x.Id,
                x.TransactionNumber,
                x.Type,
                x.TransferType,
                x.TransactionDate,
                x.Description,
                x.ReferenceNumber,
                x.Amount,
                x.TransferDestinationAccountId
            })
            .ToListAsync(ct);

        decimal moduleMovement = 0m;
        foreach (var row in moduleRows)
        {
            moduleMovement += EffectOnBank(row.Type, row.Amount, row.TransferDestinationAccountId, bankCoaId);
        }

        // Saldo & mutasi GL dari sumber yang sama dengan laporan (bukan angka tersimpan).
        var endMovements = await reports.GetMovementsAsync(null, rec.PeriodEnd, [bankCoaId], ct);
        var endMovement = endMovements.TryGetValue(bankCoaId, out var value) ? value : default;
        var openings = await reports.GetOpeningMovementsAsync([bankCoaId], rec.PeriodStart, ct);
        var opening = openings.TryGetValue(bankCoaId, out var openingValue) ? openingValue : (Debit: 0m, Credit: 0m);
        var normal = rec.BankAccount!.Account!.NormalBalance;
        var ledgerBalance = LedgerRules.SignedBalance(normal, endMovement.Debit, endMovement.Credit);
        var ledgerBefore = LedgerRules.SignedBalance(normal, opening.Debit, opening.Credit);
        var glMovement = ledgerBalance - ledgerBefore;

        // Baris statement.
        var statementMovement = lines.Sum(x => x.Credit - x.Debit);
        var unmatchedLines = lines.Where(x => x.MatchStatus == StatementMatchStatus.Unmatched).ToList();
        var matchedLines = lines.Where(x => x.MatchStatus == StatementMatchStatus.Matched).ToList();
        var matchedIds = matchedLines.Select(x => x.MatchedTransactionId!.Value).ToHashSet();

        // Transaksi internal yang belum cocok (kandidat match pada halaman ini).
        var unmatchedRows = moduleRows.Where(x => !matchedIds.Contains(x.Id)).ToList();
        var unmatchedTransactions = unmatchedRows
            .Select(x => new UnmatchedTransactionDto(
                x.Id, x.TransactionNumber, x.Type, x.TransferType, x.TransactionDate, x.Description,
                x.ReferenceNumber, x.Amount, EffectOnBank(x.Type, x.Amount, x.TransferDestinationAccountId, bankCoaId)))
            .OrderBy(x => x.TransactionDate).ThenBy(x => x.TransactionNumber)
            .ToList();

        var difference = CashBankRules.ComputeDifference(statementMovement, moduleMovement);
        var ledgerVariance = glMovement - moduleMovement;
        var statementConsistent = CashBankRules.IsStatementConsistent(rec.OpeningBalance, statementMovement,
            rec.ClosingBalance);

        var blockers = new List<string>();
        if (unmatchedLines.Count > 0)
            blockers.Add($"{unmatchedLines.Count} baris statement belum di-match.");
        if (unmatchedRows.Count > 0)
            blockers.Add($"{unmatchedRows.Count} transaksi internal belum di-match.");
        if (difference != 0m)
            blockers.Add($"Selisih rekonsiliasi harus nol (selisih saat ini Rp{difference:N2}).");
        if (!statementConsistent)
            blockers.Add("Saldo statement tidak konsisten: saldo awal + mutasi baris ≠ saldo akhir.");
        if (ledgerVariance != 0m)
            blockers.Add($"Terdapat mutasi jurnal pada rekening bank di luar modul Cash & Bank " +
                $"(Rp{ledgerVariance:N2}). Catat melalui modul Cash & Bank atau balikkan jurnalya.");
        var moduleIds = moduleRows.Select(x => x.Id).ToHashSet();
        if (matchedLines.Any(x => x.MatchedTransactionId is Guid matchedId && !moduleIds.Contains(matchedId)))
            blockers.Add("Ada baris statement yang cocok dengan transaksi yang sudah di-reverse atau di luar " +
                "periode. Batalkan match tersebut terlebih dahulu.");

        var summary = new ReconciliationSummaryDto(
            rec.OpeningBalance,
            rec.ClosingBalance,
            statementMovement,
            statementConsistent,
            ledgerBalance,
            moduleMovement,
            glMovement,
            ledgerVariance,
            matchedLines.Count,
            matchedLines.Sum(x => x.Credit - x.Debit),
            unmatchedLines.Count,
            unmatchedLines.Sum(x => x.Credit - x.Debit),
            unmatchedRows.Count,
            unmatchedRows.Sum(x => EffectOnBank(x.Type, x.Amount, x.TransferDestinationAccountId, bankCoaId)),
            difference,
            blockers.Count == 0,
            blockers);
        return new SummaryResult(summary, unmatchedTransactions);
    }

    // ---------- Create / Update ----------

    private static async Task<IResult> CreateReconciliationAsync(ReconciliationRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var issue = ValidateReconciliationRequest(request);
        if (issue is not null) return Invalid(issue);
        var bank = await db.BankAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.BankAccountId, ct);
        if (bank is null) return Invalid("Rekening bank tidak ditemukan.");
        if (await db.BankReconciliations.AnyAsync(x => x.BankAccountId == request.BankAccountId &&
                x.PeriodStart == request.PeriodStart && x.PeriodEnd == request.PeriodEnd, ct))
            return Results.Conflict(new ApiResponse<object>(false,
                "Rekonsiliasi untuk rekening dan periode tersebut sudah ada.", null));

        var userId = CurrentUserId(context);
        var row = new BankReconciliation
        {
            Id = Guid.NewGuid(),
            BankAccountId = request.BankAccountId,
            PeriodStart = request.PeriodStart,
            PeriodEnd = request.PeriodEnd,
            OpeningBalance = request.OpeningBalance,
            ClosingBalance = request.ClosingBalance,
            Status = ReconciliationStatus.Draft,
            CreatedBy = userId
        };
        db.BankReconciliations.Add(row);
        audit.Add(userId, "BankReconciliationCreated", "BankReconciliation", row.Id.ToString(),
            $"Rekonsiliasi {bank.BankName} {Mask(bank.AccountNumber)} periode " +
            $"{request.PeriodStart:yyyy-MM-dd} s/d {request.PeriodEnd:yyyy-MM-dd} dibuat.", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Rekonsiliasi untuk rekening dan periode tersebut sudah ada.", null));
        }
        var created = await db.BankReconciliations.AsNoTracking()
            .Include(x => x.BankAccount).ThenInclude(a => a!.Account)
            .FirstAsync(x => x.Id == row.Id, ct);
        var lines = new List<StatementLine>();
        var (summary, unmatched) = await BuildSummaryAsync(db, new AccountingReportService(db), created, lines, ct);
        var dto = await MapDetailAsync(db, created, lines, summary, unmatched, ct);
        return Results.Created($"/api/v1/bank/reconciliations/{row.Id}",
            new ApiResponse<object>(true, "Rekonsiliasi bank dibuat.", dto));
    }

    private static async Task<IResult> UpdateReconciliationAsync(Guid id, ReconciliationRequest request,
        FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var issue = ValidateReconciliationRequest(request);
        if (issue is not null) return Invalid(issue);
        var row = await db.BankReconciliations.Include(x => x.BankAccount)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return RecNotFound();
        if (row.Status == ReconciliationStatus.Completed)
            return Results.Conflict(new ApiResponse<object>(false,
                "Rekonsiliasi yang sudah Completed tidak dapat diubah.", null));
        if (row.BankAccountId != request.BankAccountId)
            return Results.Conflict(new ApiResponse<object>(false,
                "Rekening bank rekonsiliasi tidak dapat diubah setelah dibuat.", null));

        var periodChanged = row.PeriodStart != request.PeriodStart || row.PeriodEnd != request.PeriodEnd;
        if (periodChanged)
        {
            // Periode baru wajib masih menaungi seluruh baris statement yang sudah dicatat.
            var linesOutside = await db.StatementLines.AnyAsync(x => x.ReconciliationId == id &&
                (x.TransactionDate < request.PeriodStart || x.TransactionDate > request.PeriodEnd), ct);
            if (linesOutside)
                return Invalid("Periode baru tidak menaungi seluruh baris statement yang sudah dicatat.");
            // ...dan seluruh transaksi yang sedang di-match.
            var matchedOutside = await db.StatementLines.AsNoTracking()
                .Where(x => x.ReconciliationId == id && x.MatchedTransactionId != null)
                .Select(x => x.MatchedTransactionId!.Value)
                .AnyAsync(matchedId => db.BankTransactions.Any(t => t.Id == matchedId &&
                    (t.TransactionDate < request.PeriodStart || t.TransactionDate > request.PeriodEnd)), ct);
            if (matchedOutside)
                return Invalid("Periode baru tidak menaungi seluruh transaksi yang sedang di-match.");
        }

        var changes = new List<string>();
        if (row.PeriodStart != request.PeriodStart || row.PeriodEnd != request.PeriodEnd)
        {
            changes.Add($"periode {request.PeriodStart:yyyy-MM-dd} s/d {request.PeriodEnd:yyyy-MM-dd}");
            row.PeriodStart = request.PeriodStart;
            row.PeriodEnd = request.PeriodEnd;
        }
        if (row.OpeningBalance != request.OpeningBalance)
        {
            changes.Add($"saldo awal Rp{request.OpeningBalance:N2}");
            row.OpeningBalance = request.OpeningBalance;
        }
        if (row.ClosingBalance != request.ClosingBalance)
        {
            changes.Add($"saldo akhir Rp{request.ClosingBalance:N2}");
            row.ClosingBalance = request.ClosingBalance;
        }
        if (changes.Count == 0)
            return Results.Ok(new ApiResponse<object>(true, "Tidak ada perubahan pada rekonsiliasi.", null));

        audit.Add(CurrentUserId(context), "BankReconciliationUpdated", "BankReconciliation", id.ToString(),
            $"Rekonsiliasi {row.BankAccount!.BankName} {Mask(row.BankAccount.AccountNumber)} diperbarui: " +
            $"{string.Join(", ", changes)}.", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Rekonsiliasi telah berubah. Muat ulang dan coba lagi.", null));
        }
        return Results.Ok(new ApiResponse<object>(true, "Rekonsiliasi diperbarui.", null));
    }

    // ---------- Statement lines ----------

    private static async Task<IResult> AddStatementLineAsync(Guid id, StatementLineRequest request,
        FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var rec = await db.BankReconciliations.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (rec is null) return RecNotFound();
        if (rec.Status == ReconciliationStatus.Completed)
            return Results.Conflict(new ApiResponse<object>(false,
                "Rekonsiliasi yang sudah Completed tidak dapat diubah.", null));
        var issue = ValidateLineRequest(request, rec.PeriodStart, rec.PeriodEnd);
        if (issue is not null) return Invalid(issue);

        var userId = CurrentUserId(context);
        var line = new StatementLine
        {
            Id = Guid.NewGuid(),
            ReconciliationId = id,
            TransactionDate = request.TransactionDate,
            Description = request.Description.Trim(),
            ReferenceNumber = string.IsNullOrWhiteSpace(request.ReferenceNumber) ? null : request.ReferenceNumber.Trim(),
            Debit = request.Debit,
            Credit = request.Credit,
            ExternalReference = string.IsNullOrWhiteSpace(request.ExternalReference)
                ? null
                : request.ExternalReference.Trim()
        };
        db.StatementLines.Add(line);
        var tracked = await db.BankReconciliations.FirstAsync(x => x.Id == id, ct);
        if (tracked.Status == ReconciliationStatus.Draft)
        {
            tracked.Status = ReconciliationStatus.InProgress;
        }
        audit.Add(userId, "BankStatementLineAdded", "StatementLine", line.Id.ToString(),
            $"Baris statement {line.TransactionDate:yyyy-MM-dd} ditambahkan pada rekonsiliasi " +
            $"(Rp{(line.Credit > 0 ? line.Credit : line.Debit):N2} {(line.Credit > 0 ? "setoran" : "penarikan")}).",
            context);
        await db.SaveChangesAsync(ct);
        var names = await CashBankPosting.LoadUserNamesAsync(db, [line.MatchedBy], ct);
        return Results.Created($"/api/v1/bank/reconciliations/{id}/statement-lines/{line.Id}",
            new ApiResponse<object>(true, "Baris statement ditambahkan.", ToLineDto(line, names)));
    }

    private static async Task<IResult> DeleteStatementLineAsync(Guid id, Guid lineId, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var rec = await db.BankReconciliations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (rec is null) return RecNotFound();
        if (rec.Status == ReconciliationStatus.Completed)
            return Results.Conflict(new ApiResponse<object>(false,
                "Rekonsiliasi yang sudah Completed tidak dapat diubah.", null));
        var line = await db.StatementLines.FirstOrDefaultAsync(x => x.Id == lineId && x.ReconciliationId == id, ct);
        if (line is null)
            return Results.NotFound(new ApiResponse<object>(false, "Baris statement tidak ditemukan.", null));
        if (line.MatchStatus == StatementMatchStatus.Matched)
            return Results.Conflict(new ApiResponse<object>(false,
                "Baris statement yang sudah di-match tidak dapat dihapus.", null));

        var description = $"{line.TransactionDate:yyyy-MM-dd} {line.Description}";
        db.StatementLines.Remove(line);
        audit.Add(CurrentUserId(context), "BankStatementLineDeleted", "StatementLine", lineId.ToString(),
            $"Baris statement {description} (belum match) dihapus dari rekonsiliasi.", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Baris statement telah berubah. Muat ulang dan coba lagi.", null));
        }
        return Results.Ok(new ApiResponse<object>(true, "Baris statement dihapus.", new { id = lineId }));
    }

    // ---------- Match / Unmatch (1:1, nominal + arah persis) ----------

    private static async Task<IResult> MatchAsync(Guid id, MatchRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        var rec = await db.BankReconciliations.Include(x => x.BankAccount)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (rec is null) return RecNotFound();
        if (rec.Status == ReconciliationStatus.Completed)
            return Results.Conflict(new ApiResponse<object>(false,
                "Rekonsiliasi yang sudah Completed tidak dapat diubah.", null));
        var line = await db.StatementLines.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == request.StatementLineId && x.ReconciliationId == id, ct);
        if (line is null)
            return Results.NotFound(new ApiResponse<object>(false, "Baris statement tidak ditemukan.", null));
        if (line.MatchStatus == StatementMatchStatus.Matched)
            return Results.Conflict(new ApiResponse<object>(false, "Baris statement sudah di-match.", null));

        var transactionRow = await db.BankTransactions.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == request.TransactionId, ct);
        if (transactionRow is null)
            return Results.NotFound(new ApiResponse<object>(false, "Transaksi bank tidak ditemukan.", null));
        if (transactionRow.Status != JournalStatus.Posted)
            return Invalid("Hanya transaksi Posted yang dapat di-match.");
        var bankCoaId = rec.BankAccount!.AccountId;
        var affectsThisAccount = transactionRow.BankAccountId == rec.BankAccountId ||
            (transactionRow.Type == BankTransactionType.Transfer &&
             transactionRow.TransferDestinationAccountId == bankCoaId);
        if (!affectsThisAccount || transactionRow.TransactionDate < rec.PeriodStart ||
            transactionRow.TransactionDate > rec.PeriodEnd)
            return Invalid("Transaksi tidak termasuk rekening atau periode rekonsiliasi ini.");
        if (await db.StatementLines.AnyAsync(x => x.MatchedTransactionId == transactionRow.Id, ct))
            return Results.Conflict(new ApiResponse<object>(false,
                "Transaksi sudah cocok dengan baris statement lain.", null));

        // Aturan match Phase 6 §9.4: nominal DAN arah harus persis — tanpa auto-adjust.
        var lineEffect = line.Credit - line.Debit;
        var transactionEffect = EffectOnBank(transactionRow.Type, transactionRow.Amount,
            transactionRow.TransferDestinationAccountId, bankCoaId);
        var matchIssue = CashBankRules.ValidateMatch(lineEffect, transactionEffect);
        if (matchIssue is not null) return Invalid(matchIssue);

        var claimed = await db.StatementLines
            .Where(x => x.Id == line.Id && x.MatchStatus == StatementMatchStatus.Unmatched &&
                x.MatchedTransactionId == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.MatchStatus, StatementMatchStatus.Matched)
                .SetProperty(x => x.MatchedTransactionId, transactionRow.Id)
                .SetProperty(x => x.MatchedBy, userId)
                .SetProperty(x => x.MatchedAt, now)
                .SetProperty(x => x.UpdatedAt, now), ct);
        if (claimed == 0)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Baris statement baru saja di-match pengguna lain. Muat ulang.", null));
        }
        if (rec.Status == ReconciliationStatus.Draft)
        {
            rec.Status = ReconciliationStatus.InProgress;
        }
        audit.Add(userId, "BankTransactionMatched", "StatementLine", line.Id.ToString(),
            $"Baris statement {line.TransactionDate:yyyy-MM-dd} di-match dengan transaksi " +
            $"{transactionRow.TransactionNumber} (Rp{transactionRow.Amount:N2}).", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Unique index MatchedTransactionId: transaksi baru saja di-match baris lain.
            return Results.Conflict(new ApiResponse<object>(false,
                "Transaksi baru saja di-match pengguna lain. Muat ulang.", null));
        }
        return Results.Ok(new ApiResponse<object>(true, "Baris statement di-match.", new { lineId = line.Id }));
    }

    private static async Task<IResult> UnmatchAsync(Guid id, UnmatchRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var rec = await db.BankReconciliations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (rec is null) return RecNotFound();
        if (rec.Status == ReconciliationStatus.Completed)
            return Results.Conflict(new ApiResponse<object>(false,
                "Rekonsiliasi yang sudah Completed tidak dapat diubah.", null));
        var line = await db.StatementLines.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == request.StatementLineId && x.ReconciliationId == id, ct);
        if (line is null)
            return Results.NotFound(new ApiResponse<object>(false, "Baris statement tidak ditemukan.", null));
        if (line.MatchStatus == StatementMatchStatus.Unmatched)
            return Results.Conflict(new ApiResponse<object>(false, "Baris statement belum di-match.", null));

        var matchedTransactionId = line.MatchedTransactionId;
        var matchedNumber = matchedTransactionId is Guid txId
            ? await db.BankTransactions.AsNoTracking().Where(x => x.Id == txId)
                .Select(x => x.TransactionNumber).FirstOrDefaultAsync(ct)
            : null;
        var now = DateTimeOffset.UtcNow;
        var claimed = await db.StatementLines
            .Where(x => x.Id == line.Id && x.MatchStatus == StatementMatchStatus.Matched &&
                x.MatchedTransactionId == matchedTransactionId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.MatchStatus, StatementMatchStatus.Unmatched)
                .SetProperty(x => x.MatchedTransactionId, (Guid?)null)
                .SetProperty(x => x.MatchedBy, (Guid?)null)
                .SetProperty(x => x.MatchedAt, (DateTimeOffset?)null)
                .SetProperty(x => x.UpdatedAt, now), ct);
        if (claimed == 0)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Match baris statement telah berubah. Muat ulang.", null));
        }
        audit.Add(CurrentUserId(context), "BankTransactionUnmatched", "StatementLine", line.Id.ToString(),
            $"Match baris statement {line.TransactionDate:yyyy-MM-dd} dibatalkan" +
            $"{(matchedNumber is null ? "." : $" (transaksi {matchedNumber}).")}", context);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Match baris statement dibatalkan.", new { lineId = line.Id }));
    }

    // ---------- Penyelesaian terkontrol (§9.6) ----------

    private static async Task<IResult> CompleteAsync(Guid id, FinoraDbContext db, AuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        // Account (COA) wajib ikut ter-load: BuildSummaryAsync membaca NormalBalance bank.
        var rec = await db.BankReconciliations.Include(x => x.BankAccount).ThenInclude(a => a!.Account)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (rec is null) return RecNotFound();
        if (rec.Status == ReconciliationStatus.Completed)
            return Results.Conflict(new ApiResponse<object>(false, "Rekonsiliasi sudah Completed.", null));

        var lines = await db.StatementLines.AsNoTracking()
            .Where(x => x.ReconciliationId == id).ToListAsync(ct);
        var (summary, _) = await BuildSummaryAsync(db, new AccountingReportService(db), rec, lines, ct);
        if (!summary.CanComplete)
        {
            return Results.BadRequest(new ApiResponse<object>(false,
                string.Join(" ", summary.Blockers), null));
        }

        var claimed = await db.BankReconciliations
            .Where(x => x.Id == id && x.Status != ReconciliationStatus.Completed)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, ReconciliationStatus.Completed)
                .SetProperty(x => x.CompletedBy, userId)
                .SetProperty(x => x.CompletedAt, now)
                .SetProperty(x => x.UpdatedAt, now), ct);
        if (claimed == 0)
        {
            return Results.Conflict(new ApiResponse<object>(false, "Rekonsiliasi sudah Completed.", null));
        }
        audit.Add(userId, "BankReconciliationCompleted", "BankReconciliation", id.ToString(),
            $"Rekonsiliasi {rec.BankAccount!.BankName} {Mask(rec.BankAccount.AccountNumber)} periode " +
            $"{rec.PeriodStart:yyyy-MM-dd} s/d {rec.PeriodEnd:yyyy-MM-dd} diselesaikan " +
            $"({summary.MatchedCount} baris cocok, selisih Rp{summary.Difference:N2}).", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Rekonsiliasi telah berubah. Muat ulang dan coba lagi.", null));
        }
        return Results.Ok(new ApiResponse<object>(true, "Rekonsiliasi diselesaikan.", null));
    }

    // ---------- Pemetaan DTO ----------

    private static BankStatementLineDto ToLineDto(StatementLine line, Dictionary<Guid, string> names)
    {
        return new BankStatementLineDto(
            line.Id, line.TransactionDate, line.Description, line.ReferenceNumber, line.Debit, line.Credit,
            line.ExternalReference, line.MatchStatus, line.MatchedTransactionId, null, null, null,
            CashBankPosting.NameOf(names, line.MatchedBy), line.MatchedAt);
    }

    private static async Task<ReconciliationDetailDto> MapDetailAsync(FinoraDbContext db, BankReconciliation rec,
        List<StatementLine> lines, ReconciliationSummaryDto summary,
        List<UnmatchedTransactionDto> unmatchedTransactions, CancellationToken ct)
    {
        var matchedIds = lines.Where(x => x.MatchedTransactionId.HasValue)
            .Select(x => x.MatchedTransactionId!.Value).ToList();
        var matchedInfo = new Dictionary<Guid, (string Number, decimal Amount, DateOnly Date)>();
        if (matchedIds.Count > 0)
        {
            var matchedRows = await db.BankTransactions.AsNoTracking()
                .Where(x => matchedIds.Contains(x.Id))
                .Select(x => new { x.Id, x.TransactionNumber, x.Amount, x.TransactionDate })
                .ToListAsync(ct);
            foreach (var matchedRow in matchedRows)
            {
                matchedInfo[matchedRow.Id] = (matchedRow.TransactionNumber, matchedRow.Amount,
                    matchedRow.TransactionDate);
            }
        }
        var names = await CashBankPosting.LoadUserNamesAsync(db,
            lines.Select(x => x.MatchedBy).Append(rec.CreatedBy).Append(rec.CompletedBy), ct);

        var lineDtos = new List<BankStatementLineDto>(lines.Count);
        foreach (var line in lines)
        {
            string? matchedNumber = null;
            decimal? matchedAmount = null;
            DateOnly? matchedDate = null;
            if (line.MatchedTransactionId is Guid txId && matchedInfo.TryGetValue(txId, out var info))
            {
                matchedNumber = info.Number;
                matchedAmount = info.Amount;
                matchedDate = info.Date;
            }
            lineDtos.Add(new BankStatementLineDto(
                line.Id, line.TransactionDate, line.Description, line.ReferenceNumber, line.Debit, line.Credit,
                line.ExternalReference, line.MatchStatus, line.MatchedTransactionId,
                matchedNumber, matchedAmount, matchedDate,
                CashBankPosting.NameOf(names, line.MatchedBy), line.MatchedAt));
        }

        return new ReconciliationDetailDto(
            rec.Id, rec.BankAccountId, rec.BankAccount!.BankName, Mask(rec.BankAccount.AccountNumber),
            rec.PeriodStart, rec.PeriodEnd, rec.Status, rec.OpeningBalance, rec.ClosingBalance,
            lineDtos, unmatchedTransactions, summary,
            CashBankPosting.NameOf(names, rec.CreatedBy), rec.CreatedAt, rec.UpdatedAt,
            CashBankPosting.NameOf(names, rec.CompletedBy), rec.CompletedAt);
    }
}
