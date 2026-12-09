using System.Security.Claims;
using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Cash Management (Phase 6 §5): registry akun kas, penerimaan/pengeluaran kas, riwayat
/// (termasuk transfer kas↔bank dari tabel bank), saldo berbasis jurnal Posted, posting
/// atomik ke General Journal, dan reversal. Registry = Administrator; transaksi = AccountingWriter.
/// </summary>
public static class CashEndpoints
{
    public static void MapCashEndpoints(this WebApplication app)
    {
        var cash = app.MapGroup("/api/v1/cash").RequireAuthorization("Authenticated");

        var accounts = cash.MapGroup("/accounts");
        accounts.MapGet("", ListAccountsAsync);
        accounts.MapGet("/{id:guid}", GetAccountAsync);
        accounts.MapPost("", CreateAccountAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
        accounts.MapPut("/{id:guid}", UpdateAccountAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
        accounts.MapPatch("/{id:guid}/status", StatusAccountAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();

        var transactions = cash.MapGroup("/transactions");
        transactions.MapGet("", ListTransactionsAsync);
        transactions.MapGet("/{id:guid}", GetTransactionAsync);
        transactions.MapPut("/{id:guid}", UpdateTransactionAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        transactions.MapDelete("/{id:guid}", DeleteTransactionAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        transactions.MapPost("/{id:guid}/post", PostTransactionAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        transactions.MapPost("/{id:guid}/reverse", ReverseTransactionAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();

        cash.MapPost("/receipts", (CashTransactionRequest request, FinoraDbContext db, AuditWriter audit,
                HttpContext context, CancellationToken ct) =>
                CreateTransactionAsync(CashTransactionType.Receipt, request, db, audit, context, ct))
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        cash.MapPost("/payments", (CashTransactionRequest request, FinoraDbContext db, AuditWriter audit,
                HttpContext context, CancellationToken ct) =>
                CreateTransactionAsync(CashTransactionType.Payment, request, db, audit, context, ct))
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static Guid? CurrentUserId(HttpContext context) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static IResult NotFound() =>
        Results.NotFound(new ApiResponse<object>(false, "Transaksi kas tidak ditemukan.", null));

    // ---------- Registry akun kas ----------

    private static async Task<IResult> ListAccountsAsync(FinoraDbContext db, AccountingReportService reports,
        string? search, bool? active, DateOnly? startDate, DateOnly? endDate, int page = 1, int pageSize = 50,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        IQueryable<CashAccount> query = db.CashAccounts.AsNoTracking().Include(x => x.Account);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(x => x.Account!.AccountCode.ToLower().Contains(term) ||
                x.Account!.AccountName.ToLower().Contains(term) ||
                (x.Description != null && x.Description.ToLower().Contains(term)));
        }
        if (active.HasValue) query = query.Where(x => x.IsActive == active.Value);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(x => x.Account!.AccountCode)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var (balances, range, error) = await CashBankPosting.LoadBalancesAsync(db, reports,
            rows.Select(x => x.Account!).Where(x => x is not null).ToList(), startDate, endDate, ct);
        if (error is not null) return Invalid(error);
        var items = rows.Select(x => ToDto(x, balances)).ToList();
        return Results.Ok(new ApiResponse<object>(true, "Daftar akun kas.",
            new { items, total, page, pageSize, startDate = range.Start, endDate = range.End }));
    }

    private static async Task<IResult> GetAccountAsync(Guid id, FinoraDbContext db,
        AccountingReportService reports, DateOnly? startDate, DateOnly? endDate, CancellationToken ct)
    {
        var row = await db.CashAccounts.AsNoTracking().Include(x => x.Account)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null || row.Account is null)
            return Results.NotFound(new ApiResponse<object>(false, "Rekening kas tidak ditemukan.", null));
        var (balances, range, error) = await CashBankPosting.LoadBalancesAsync(db, reports,
            [row.Account], startDate, endDate, ct);
        if (error is not null) return Invalid(error);
        return Results.Ok(new ApiResponse<object>(true, "Detail rekening kas.",
            new { account = ToDto(row, balances), startDate = range.Start, endDate = range.End }));
    }

    private static CashAccountDto ToDto(CashAccount row, Dictionary<Guid, AccountBalanceDto> balances) =>
        new(row.Id, row.AccountId, row.Account!.AccountCode, row.Account.AccountName, row.Description,
            row.IsActive, balances.TryGetValue(row.AccountId, out var balance) ? balance : new AccountBalanceDto(0m, 0m, 0m, 0m),
            row.CreatedAt, row.UpdatedAt);

    private static async Task<IResult> CreateAccountAsync(CashAccountRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        if (request.Description is { Length: > 500 }) return Invalid("Deskripsi maksimal 500 karakter.");
        var accountIssue = await CashBankPosting.ValidateUsableAccountAsync(db, request.AccountId, true, ct);
        if (accountIssue is not null) return Invalid(accountIssue);
        if (await db.CashAccounts.AnyAsync(x => x.AccountId == request.AccountId, ct))
            return Results.Conflict(new ApiResponse<object>(false, "Akun COA sudah menjadi rekening kas lain.", null));
        if (await db.BankAccounts.AnyAsync(x => x.AccountId == request.AccountId, ct))
            return Results.Conflict(new ApiResponse<object>(false, "Akun COA sudah menjadi rekening bank.", null));

        var row = new CashAccount
        {
            Id = Guid.NewGuid(),
            AccountId = request.AccountId,
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            IsActive = request.IsActive
        };
        db.CashAccounts.Add(row);
        var account = await db.Accounts.AsNoTracking().FirstAsync(x => x.Id == request.AccountId, ct);
        audit.Add(CurrentUserId(context), "CashAccountCreated", "CashAccount", row.Id.ToString(),
            $"Rekening kas {account.AccountCode} {account.AccountName} dibuat.", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Results.Conflict(new ApiResponse<object>(false, "Akun COA sudah menjadi rekening kas atau bank lain.", null));
        }
        var created = await db.CashAccounts.AsNoTracking().Include(x => x.Account).FirstAsync(x => x.Id == row.Id, ct);
        var (balances, _, _) = await LoadSingleBalanceAsync(db, created.Account!, ct);
        return Results.Created($"/api/v1/cash/accounts/{row.Id}",
            new ApiResponse<object>(true, "Rekening kas dibuat.", ToDto(created, balances)));
    }

    private static async Task<IResult> UpdateAccountAsync(Guid id, CashAccountRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var row = await db.CashAccounts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null)
            return Results.NotFound(new ApiResponse<object>(false, "Rekening kas tidak ditemukan.", null));
        if (request.Description is { Length: > 500 }) return Invalid("Deskripsi maksimal 500 karakter.");

        var changes = new List<string>();
        if (row.AccountId != request.AccountId)
        {
            // Pemetaan COA tidak boleh berubah bila sudah ada transaksi — histori akan salah label.
            if (await db.CashTransactions.AnyAsync(x => x.CashAccountId == id, ct))
                return Results.Conflict(new ApiResponse<object>(false,
                    "Akun COA rekening kas tidak dapat diubah karena sudah memiliki transaksi.", null));
            var accountIssue = await CashBankPosting.ValidateUsableAccountAsync(db, request.AccountId, true, ct);
            if (accountIssue is not null) return Invalid(accountIssue);
            if (await db.CashAccounts.AnyAsync(x => x.Id != id && x.AccountId == request.AccountId, ct))
                return Results.Conflict(new ApiResponse<object>(false, "Akun COA sudah menjadi rekening kas lain.", null));
            if (await db.BankAccounts.AnyAsync(x => x.AccountId == request.AccountId, ct))
                return Results.Conflict(new ApiResponse<object>(false, "Akun COA sudah menjadi rekening bank.", null));
            changes.Add("akun COA diubah");
            row.AccountId = request.AccountId;
        }

        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        if (row.Description != description) changes.Add("deskripsi diubah");
        row.Description = description;
        if (row.IsActive != request.IsActive)
        {
            changes.Add($"status {(request.IsActive ? "aktif" : "nonaktif")}");
            row.IsActive = request.IsActive;
        }
        if (changes.Count == 0)
            return Results.Ok(new ApiResponse<object>(true, "Tidak ada perubahan pada rekening kas.", null));

        audit.Add(CurrentUserId(context), "CashAccountUpdated", "CashAccount", id.ToString(),
            $"Rekening kas diperbarui ({string.Join(", ", changes)}).", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false, "Rekening kas telah berubah. Muat ulang dan coba lagi.", null));
        }
        var updated = await db.CashAccounts.AsNoTracking().Include(x => x.Account).FirstAsync(x => x.Id == id, ct);
        var (balances, _, _) = await LoadSingleBalanceAsync(db, updated.Account!, ct);
        return Results.Ok(new ApiResponse<object>(true, "Rekening kas diperbarui.", ToDto(updated, balances)));
    }

    private static async Task<IResult> StatusAccountAsync(Guid id, StatusRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var row = await db.CashAccounts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null)
            return Results.NotFound(new ApiResponse<object>(false, "Rekening kas tidak ditemukan.", null));
        if (row.IsActive == request.IsActive)
            return Results.Ok(new ApiResponse<object>(true, "Status rekening kas tidak berubah.",
                new { row.Id, row.IsActive }));
        var previous = row.IsActive ? "aktif" : "nonaktif";
        row.IsActive = request.IsActive;
        audit.Add(CurrentUserId(context), "CashAccountUpdated", "CashAccount", id.ToString(),
            $"Status rekening kas diubah: {previous} → {(row.IsActive ? "aktif" : "nonaktif")}.", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false, "Rekening kas telah berubah. Muat ulang dan coba lagi.", null));
        }
        return Results.Ok(new ApiResponse<object>(true, "Status rekening kas diperbarui.", new { row.Id, row.IsActive }));
    }

    private static async Task<(Dictionary<Guid, AccountBalanceDto>, CashBankPosting.BalanceRange, string?)>
        LoadSingleBalanceAsync(FinoraDbContext db, Account account, CancellationToken ct) =>
        await CashBankPosting.LoadBalancesAsync(db, new AccountingReportService(db), [account], null, null, ct);

    // ---------- Riwayat & detail transaksi kas ----------

    private static async Task<IResult> ListTransactionsAsync(FinoraDbContext db, string? search,
        CashHistoryKind? kind, JournalStatus? status, Guid? cashAccountId, DateOnly? startDate, DateOnly? endDate,
        int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        Guid? cashCoaId = null;
        if (cashAccountId.HasValue)
        {
            cashCoaId = await db.CashAccounts.AsNoTracking()
                .Where(x => x.Id == cashAccountId.Value).Select(x => (Guid?)x.AccountId).FirstOrDefaultAsync(ct);
            if (cashCoaId is null)
                return Invalid("Rekening kas tidak ditemukan.");
        }

        // Cabang 1: transaksi kas (Receipt/Payment).
        var cashQuery = db.CashTransactions.AsNoTracking().AsQueryable();
        if (cashAccountId.HasValue) cashQuery = cashQuery.Where(x => x.CashAccountId == cashAccountId!.Value);
        if (kind is CashHistoryKind.Receipt or CashHistoryKind.Payment)
            cashQuery = cashQuery.Where(x => (kind == CashHistoryKind.Receipt) == (x.Type == CashTransactionType.Receipt));
        else if (kind is CashHistoryKind.TransferIn or CashHistoryKind.TransferOut)
            cashQuery = cashQuery.Where(_ => false);
        cashQuery = ApplyCommonFilters(cashQuery, search, status, startDate, endDate);
        var cashBranch = cashQuery.Select(x => new
        {
            x.Id,
            x.TransactionNumber,
            Kind = x.Type == CashTransactionType.Receipt ? "Receipt" : "Payment",
            x.TransactionDate,
            x.Description,
            x.ReferenceNumber,
            x.Amount,
            x.Status,
            CounterpartLabelBase = (string?)x.CounterpartAccount!.AccountCode + " " + x.CounterpartAccount.AccountName,
            BankNumberRaw = (string?)null,
            x.JournalEntryId,
            JournalNumber = (string?)x.JournalEntry!.JournalNumber,
            CreatedByName = (string?)db.Users.Where(u => u.Id == x.CreatedBy).Select(u => u.FullName).FirstOrDefault(),
            x.CreatedAt,
            x.PostedAt,
            x.ReversedAt
        });

        // Cabang 2: transfer yang menyentuh kas (TransferIn/TransferOut) — klasifikasi via registry kas
        // sehingga tetap benar tanpa filter rekening pun.
        var transferQuery = db.BankTransactions.AsNoTracking()
            .Where(x => x.Type == BankTransactionType.Transfer &&
                (db.CashAccounts.Any(c => c.AccountId == x.TransferSourceAccountId) ||
                 db.CashAccounts.Any(c => c.AccountId == x.TransferDestinationAccountId)));
        if (cashAccountId.HasValue)
            transferQuery = transferQuery.Where(x =>
                x.TransferSourceAccountId == cashCoaId || x.TransferDestinationAccountId == cashCoaId);
        if (kind == CashHistoryKind.TransferOut)
            transferQuery = transferQuery.Where(x =>
                db.CashAccounts.Any(c => c.AccountId == x.TransferSourceAccountId));
        else if (kind == CashHistoryKind.TransferIn)
            transferQuery = transferQuery.Where(x =>
                db.CashAccounts.Any(c => c.AccountId == x.TransferDestinationAccountId));
        else if (kind is CashHistoryKind.Receipt or CashHistoryKind.Payment)
            transferQuery = transferQuery.Where(_ => false);
        transferQuery = ApplyCommonFilters(transferQuery, search, status, startDate, endDate);
        var transferBranch = transferQuery.Select(x => new
        {
            x.Id,
            x.TransactionNumber,
            Kind = db.CashAccounts.Any(c => c.AccountId == x.TransferSourceAccountId) ? "TransferOut" : "TransferIn",
            x.TransactionDate,
            x.Description,
            x.ReferenceNumber,
            x.Amount,
            x.Status,
            CounterpartLabelBase = x.BankAccount!.BankName,
            BankNumberRaw = (string?)x.BankAccount!.AccountNumber,
            x.JournalEntryId,
            JournalNumber = (string?)x.JournalEntry!.JournalNumber,
            CreatedByName = (string?)db.Users.Where(u => u.Id == x.CreatedBy).Select(u => u.FullName).FirstOrDefault(),
            x.CreatedAt,
            x.PostedAt,
            x.ReversedAt
        });

        var union = cashBranch.Union(transferBranch);
        var total = await union.CountAsync(ct);
        var rows = await union.OrderByDescending(x => x.TransactionDate)
            .ThenByDescending(x => x.TransactionNumber)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);

        var items = rows.Select(row => new CashMovementDto(
            row.Id, row.TransactionNumber, row.Kind, row.TransactionDate, row.Description, row.ReferenceNumber,
            row.Amount, row.Status,
            row.Kind is "TransferIn" or "TransferOut" && row.BankNumberRaw is not null
                ? $"{row.CounterpartLabelBase} {CashBankRules.MaskAccountNumber(row.BankNumberRaw)}"
                : row.CounterpartLabelBase,
            row.JournalEntryId, row.JournalNumber, row.CreatedByName, row.CreatedAt, row.PostedAt, row.ReversedAt))
            .ToList();
        return Results.Ok(new ApiResponse<object>(true, "Riwayat transaksi kas.",
            new { items, total, page, pageSize }));
    }

    private static IQueryable<CashTransaction> ApplyCommonFilters(IQueryable<CashTransaction> query, string? search,
        JournalStatus? status, DateOnly? startDate, DateOnly? endDate)
    {
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.TransactionNumber.Contains(term) || x.Description.Contains(term) ||
                (x.ReferenceNumber != null && x.ReferenceNumber.Contains(term)));
        }
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        if (startDate.HasValue) query = query.Where(x => x.TransactionDate >= startDate.Value);
        if (endDate.HasValue) query = query.Where(x => x.TransactionDate <= endDate.Value);
        return query;
    }

    private static IQueryable<BankTransaction> ApplyCommonFilters(IQueryable<BankTransaction> query, string? search,
        JournalStatus? status, DateOnly? startDate, DateOnly? endDate)
    {
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.TransactionNumber.Contains(term) || x.Description.Contains(term) ||
                (x.ReferenceNumber != null && x.ReferenceNumber.Contains(term)));
        }
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        if (startDate.HasValue) query = query.Where(x => x.TransactionDate >= startDate.Value);
        if (endDate.HasValue) query = query.Where(x => x.TransactionDate <= endDate.Value);
        return query;
    }

    private static async Task<IResult> GetTransactionAsync(Guid id, FinoraDbContext db, CancellationToken ct)
    {
        var dto = await MapDetailAsync(db, id, ct);
        return dto is null ? NotFound() : Results.Ok(new ApiResponse<object>(true, "Detail transaksi kas.", dto));
    }

    // ---------- Create (Draft) ----------

    private static async Task<IResult> CreateTransactionAsync(CashTransactionType type, CashTransactionRequest request,
        FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var issue = await ValidateRequestAsync(db, request, ct);
        if (issue is not null) return Invalid(issue);

        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        var prefix = CashBankRules.PrefixFor(type);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var lastNumber = await CashBankPosting.AllocateTransactionNumberAsync(db, prefix, request.TransactionDate.Year, now, ct);
        var row = new CashTransaction
        {
            Id = Guid.NewGuid(),
            TransactionNumber = CashBankRules.FormatNumber(prefix, request.TransactionDate.Year, lastNumber),
            Type = type,
            CashAccountId = request.CashAccountId,
            CounterpartAccountId = request.CounterpartAccountId,
            TransactionDate = request.TransactionDate,
            Description = request.Description.Trim(),
            ReferenceNumber = string.IsNullOrWhiteSpace(request.ReferenceNumber) ? null : request.ReferenceNumber.Trim(),
            Amount = request.Amount,
            Status = JournalStatus.Draft,
            CreatedBy = userId
        };
        db.CashTransactions.Add(row);
        var counterpart = await db.Accounts.AsNoTracking().FirstAsync(x => x.Id == request.CounterpartAccountId, ct);
        audit.Add(userId, "CashTransactionCreated", "CashTransaction", row.Id.ToString(),
            $"{(type == CashTransactionType.Receipt ? "Penerimaan" : "Pengeluaran")} kas {row.TransactionNumber} dibuat sebagai Draft " +
            $"(Rp{row.Amount:N2}, lawan {counterpart.AccountCode} {counterpart.AccountName}).", context);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (CashBankPosting.IsTransactionNumberConflict(ex))
        {
            return Results.Conflict(new ApiResponse<object>(false, "Nomor transaksi bentrok. Silakan coba lagi.", null));
        }
        var dto = await MapDetailAsync(db, row.Id, ct);
        return Results.Created($"/api/v1/cash/transactions/{row.Id}",
            new ApiResponse<object>(true, "Transaksi kas dibuat sebagai Draft.", dto));
    }

    private static async Task<string?> ValidateRequestAsync(FinoraDbContext db, CashTransactionRequest request,
        CancellationToken ct)
    {
        if (request.TransactionDate == default) return "Tanggal transaksi wajib diisi.";
        if (string.IsNullOrWhiteSpace(request.Description)) return "Deskripsi transaksi wajib diisi.";
        if (request.Description.Trim().Length > 500) return "Deskripsi transaksi maksimal 500 karakter.";
        if (request.ReferenceNumber is { Length: > 100 }) return "Nomor referensi maksimal 100 karakter.";
        var amountIssue = CashBankRules.ValidateAmount(request.Amount);
        if (amountIssue is not null) return amountIssue;

        var cashAccount = await db.CashAccounts.AsNoTracking().Include(x => x.Account)
            .FirstOrDefaultAsync(x => x.Id == request.CashAccountId, ct);
        if (cashAccount is null) return "Rekening kas tidak ditemukan.";
        if (!cashAccount.IsActive) return "Rekening kas tidak aktif.";
        var cashIssue = await CashBankPosting.ValidateUsableAccountAsync(db, cashAccount.AccountId, true, ct);
        if (cashIssue is not null) return cashIssue;
        var counterpartIssue = await CashBankPosting.ValidateUsableAccountAsync(db, request.CounterpartAccountId, false, ct);
        if (counterpartIssue is not null) return counterpartIssue;
        if (request.CounterpartAccountId == cashAccount.AccountId)
            return "Akun lawan harus berbeda dari rekening kas.";
        // Perpindahan antar rekening kas/bank wajib lewat transfer agar modul tetap utuh (§7.5).
        if (await db.CashAccounts.AnyAsync(x => x.AccountId == request.CounterpartAccountId, ct) ||
            await db.BankAccounts.AnyAsync(x => x.AccountId == request.CounterpartAccountId, ct))
            return "Gunakan transfer untuk perpindahan antar rekening kas atau bank.";
        if (await CashBankPosting.FindPeriodAsync(db, request.TransactionDate, ct) is null)
            return "Tidak ada periode fiskal untuk tanggal transaksi.";
        return null;
    }

    // ---------- Update / Delete (Draft saja) ----------

    private static async Task<IResult> UpdateTransactionAsync(Guid id, CashTransactionRequest request,
        FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var row = await db.CashTransactions.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFound();
        if (row.Status != JournalStatus.Draft)
            return Results.Conflict(new ApiResponse<object>(false, row.Status == JournalStatus.Posted
                ? "Transaksi berstatus Posted tidak dapat diubah. Gunakan reversal untuk koreksi."
                : "Transaksi berstatus Reversed tidak dapat diubah.", null));

        var issue = await ValidateRequestAsync(db, request, ct);
        if (issue is not null) return Invalid(issue);

        row.CashAccountId = request.CashAccountId;
        row.CounterpartAccountId = request.CounterpartAccountId;
        row.TransactionDate = request.TransactionDate;
        row.Description = request.Description.Trim();
        row.ReferenceNumber = string.IsNullOrWhiteSpace(request.ReferenceNumber) ? null : request.ReferenceNumber.Trim();
        row.Amount = request.Amount;
        audit.Add(CurrentUserId(context), "CashTransactionUpdated", "CashTransaction", id.ToString(),
            $"Transaksi kas {row.TransactionNumber} diubah (Draft, total Rp{row.Amount:N2}).", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Transaksi telah diposting atau berubah oleh pengguna lain. Muat ulang dan coba lagi.", null));
        }
        var dto = await MapDetailAsync(db, id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Transaksi kas diperbarui.", dto));
    }

    private static async Task<IResult> DeleteTransactionAsync(Guid id, FinoraDbContext db, AuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        var row = await db.CashTransactions.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFound();
        if (row.Status != JournalStatus.Draft)
            return Results.Conflict(new ApiResponse<object>(false, row.Status == JournalStatus.Posted
                ? "Transaksi berstatus Posted tidak dapat dihapus. Gunakan reversal untuk koreksi."
                : "Transaksi berstatus Reversed tidak dapat dihapus.", null));

        var number = row.TransactionNumber;
        db.CashTransactions.Remove(row);
        audit.Add(CurrentUserId(context), "CashTransactionDeleted", "CashTransaction", id.ToString(),
            $"Transaksi kas {number} (Draft) dihapus permanen.", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Transaksi telah diposting oleh pengguna lain dan tidak dapat dihapus.", null));
        }
        return Results.Ok(new ApiResponse<object>(true, "Transaksi kas dihapus.", new { id }));
    }

    // ---------- Posting atomik (transaksi + jurnal dalam satu transaksi database) ----------

    private static async Task<IResult> PostTransactionAsync(Guid id, FinoraDbContext db, AuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;

        // Baca & validasi penuh lebih dulu tanpa mengubah apa pun (pola Phase 3 §8.2).
        var row = await db.CashTransactions.AsNoTracking()
            .Include(x => x.CashAccount).ThenInclude(a => a!.Account)
            .Include(x => x.CounterpartAccount)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFound();
        if (row.Status != JournalStatus.Draft)
            return Results.Conflict(new ApiResponse<object>(false, "Hanya transaksi Draft yang dapat diposting.", null));
        if (row.CashAccount is null || !row.CashAccount.IsActive)
            return Invalid("Rekening kas tidak aktif. Aktifkan kembali sebelum posting.");
        if (row.CashAccount.Account is null || row.CounterpartAccount is null)
            return Invalid("Akun COA transaksi tidak ditemukan.");

        var amountIssue = CashBankRules.ValidateAmount(row.Amount);
        if (amountIssue is not null) return Invalid(amountIssue);
        var cashIssue = await CashBankPosting.ValidateUsableAccountAsync(db, row.CashAccount.AccountId, true, ct);
        if (cashIssue is not null) return Invalid(cashIssue);
        var counterpartIssue = await CashBankPosting.ValidateUsableAccountAsync(db, row.CounterpartAccountId, false, ct);
        if (counterpartIssue is not null) return Invalid(counterpartIssue);
        var period = await CashBankPosting.FindPeriodAsync(db, row.TransactionDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk tanggal transaksi.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal tanggal transaksi harus berstatus Open untuk posting.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var journalNumber = JournalRules.FormatNumber(row.TransactionDate.Year,
            await CashBankPosting.AllocateJournalNumberAsync(db, row.TransactionDate.Year, now, ct));
        // Sisi jurnal mengikuti jenis transaksi: Receipt = debit kas / credit lawan,
        // Payment = debit lawan / credit kas (§7.3).
        var (debitAccountId, creditAccountId) = row.Type == CashTransactionType.Receipt
            ? (row.CashAccount.AccountId, row.CounterpartAccountId)
            : (row.CounterpartAccountId, row.CashAccount.AccountId);
        var journal = CashBankPosting.BuildPostedJournal(journalNumber, row.TransactionDate,
            $"[{row.TransactionNumber}] {row.Description}", row.ReferenceNumber, row.Amount,
            debitAccountId, creditAccountId, period.Id, userId, now);

        // Jurnal disimpan lebih dulu di dalam transaksi: klaim Draft → Posted menautkan
        // JournalEntryId, sehingga INSERT jurnal wajib mendahului UPDATE klaim (FK).
        db.JournalEntries.Add(journal);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (CashBankPosting.IsJournalNumberConflict(ex))
        {
            await transaction.RollbackAsync(ct);
            return Results.Conflict(new ApiResponse<object>(false, "Nomor jurnal bentrok. Silakan coba lagi.", null));
        }

        // Klaim atomik Draft → Posted (UpdatedAt = penjaga optimis; 0 baris = 409 anti double-post).
        var claimed = await db.CashTransactions
            .Where(x => x.Id == id && x.Status == JournalStatus.Draft && x.UpdatedAt == row.UpdatedAt)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, JournalStatus.Posted)
                .SetProperty(x => x.JournalEntryId, (Guid?)journal.Id)
                .SetProperty(x => x.PostedBy, userId)
                .SetProperty(x => x.PostedAt, now)
                .SetProperty(x => x.UpdatedAt, now), ct);
        if (claimed == 0)
        {
            // Rollback menghapus INSERT jurnal di atas — tidak ada jurnal yatim.
            await transaction.RollbackAsync(ct);
            var current = await db.CashTransactions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (current is null) return NotFound();
            return current.Status != JournalStatus.Draft
                ? Results.Conflict(new ApiResponse<object>(false, "Hanya transaksi Draft yang dapat diposting.", null))
                : Results.Conflict(new ApiResponse<object>(false,
                    "Transaksi telah berubah oleh pengguna lain. Muat ulang dan coba lagi.", null));
        }

        audit.Add(userId, "CashTransactionPosted", "CashTransaction", id.ToString(),
            $"Transaksi kas {row.TransactionNumber} diposting melalui jurnal {journalNumber} (Rp{row.Amount:N2}).", context);
        audit.Add(userId, "JournalCreated", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} dibuat otomatis dari transaksi kas {row.TransactionNumber}.", context);
        audit.Add(userId, "JournalPosted", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} diposting otomatis dari transaksi kas {row.TransactionNumber} (total Rp{row.Amount:N2}).", context);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var dto = await MapDetailAsync(db, id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Transaksi kas diposting.", dto));
    }

    // ---------- Reversal (koreksi transaksi Posted, §8.5) ----------

    private static async Task<IResult> ReverseTransactionAsync(Guid id, TransactionReverseRequest request,
        FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;

        var row = await db.CashTransactions.AsNoTracking()
            .Include(x => x.JournalEntry).ThenInclude(j => j!.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFound();
        if (row.Status == JournalStatus.Draft)
            return Results.Conflict(new ApiResponse<object>(false, "Hanya transaksi Posted yang dapat di-reverse.", null));
        if (row.Status == JournalStatus.Reversed)
            return Results.Conflict(new ApiResponse<object>(false, "Transaksi sudah pernah di-reverse.", null));
        // Pembayaran yang sudah dialokasikan ke piutang/utang tidak boleh di-reverse sebelum
        // alokasinya dilepas — mencegah subledger menunjuk pembayaran yang jurnalnya dibalik (§9.4).
        if (await db.PaymentAllocations.AnyAsync(x => x.CashTransactionId == id, ct))
            return Results.Conflict(new ApiResponse<object>(false,
                "Transaksi pembayaran memiliki alokasi ke piutang atau utang. Lepas seluruh alokasi sebelum melakukan reversal.", null));
        var original = row.JournalEntry;
        if (original is null || original.Status != JournalStatus.Posted)
            return Results.Conflict(new ApiResponse<object>(false, "Jurnal transaksi tidak berstatus Posted.", null));

        var reversalDate = request.ReversalDate ?? row.TransactionDate;
        var period = await CashBankPosting.FindPeriodAsync(db, reversalDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk tanggal reversal.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal tanggal reversal harus berstatus Open.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var claimedTransaction = await db.CashTransactions
            .Where(x => x.Id == id && x.Status == JournalStatus.Posted)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, JournalStatus.Reversed)
                .SetProperty(x => x.ReversedBy, userId)
                .SetProperty(x => x.ReversedAt, now)
                .SetProperty(x => x.UpdatedAt, now), ct);
        if (claimedTransaction == 0)
        {
            await transaction.RollbackAsync(ct);
            return Results.Conflict(new ApiResponse<object>(false,
                "Transaksi tidak berstatus Posted atau sudah pernah di-reverse.", null));
        }
        var claimedJournal = await db.JournalEntries
            .Where(x => x.Id == original.Id && x.Status == JournalStatus.Posted)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, JournalStatus.Reversed)
                .SetProperty(x => x.ReversedBy, userId)
                .SetProperty(x => x.ReversedAt, now)
                .SetProperty(x => x.UpdatedAt, now), ct);
        if (claimedJournal == 0)
        {
            await transaction.RollbackAsync(ct);
            return Results.Conflict(new ApiResponse<object>(false,
                "Jurnal transaksi tidak berstatus Posted atau sudah pernah di-reverse.", null));
        }

        try
        {
            var journalNumber = JournalRules.FormatNumber(reversalDate.Year,
                await CashBankPosting.AllocateJournalNumberAsync(db, reversalDate.Year, now, ct));
            var reversal = CashBankPosting.BuildReversalJournal(journalNumber, original, reversalDate, period.Id,
                userId, now);
            db.JournalEntries.Add(reversal);
            audit.Add(userId, "CashTransactionReversed", "CashTransaction", id.ToString(),
                $"Transaksi kas {row.TransactionNumber} di-reverse melalui jurnal {journalNumber} pada {reversalDate:yyyy-MM-dd}.", context);
            audit.Add(userId, "JournalReversed", "JournalEntry", original.Id.ToString(),
                $"Jurnal {original.JournalNumber} di-reverse oleh {journalNumber} pada {reversalDate:yyyy-MM-dd}.", context);
            audit.Add(userId, "JournalCreated", "JournalEntry", reversal.Id.ToString(),
                $"Jurnal {journalNumber} dibuat sebagai reversal dari {original.JournalNumber} pada {reversalDate:yyyy-MM-dd}.", context);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (CashBankPosting.IsJournalNumberConflict(ex))
        {
            return Results.Conflict(new ApiResponse<object>(false, "Nomor jurnal bentrok. Silakan coba lagi.", null));
        }
        var dto = await MapDetailAsync(db, id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Transaksi kas di-reverse.", dto));
    }

    // ---------- Pemetaan detail ----------

    private static async Task<CashTransactionDto?> MapDetailAsync(FinoraDbContext db, Guid id, CancellationToken ct)
    {
        var row = await db.CashTransactions.AsNoTracking()
            .Include(x => x.CashAccount).ThenInclude(a => a!.Account)
            .Include(x => x.CounterpartAccount)
            .Include(x => x.JournalEntry)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return null;

        var names = await CashBankPosting.LoadUserNamesAsync(db,
            [row.CreatedBy, row.PostedBy, row.ReversedBy], ct);
        string? reversalJournalNumber = null;
        Guid? reversalJournalId = null;
        if (row.JournalEntryId is Guid journalId)
        {
            var reversal = await db.JournalEntries.AsNoTracking()
                .Where(x => x.ReversalOfJournalId == journalId)
                .Select(x => new { x.Id, x.JournalNumber })
                .FirstOrDefaultAsync(ct);
            reversalJournalId = reversal?.Id;
            reversalJournalNumber = reversal?.JournalNumber;
        }

        return new CashTransactionDto(
            row.Id, row.TransactionNumber, row.Type,
            row.CashAccountId, row.CashAccount!.Account!.AccountCode, row.CashAccount.Account.AccountName,
            row.CounterpartAccountId, row.CounterpartAccount!.AccountCode, row.CounterpartAccount.AccountName,
            row.TransactionDate, row.Description, row.ReferenceNumber, row.Amount,
            row.Status, row.JournalEntryId, row.JournalEntry?.JournalNumber,
            CashBankPosting.NameOf(names, row.CreatedBy), row.CreatedAt,
            CashBankPosting.NameOf(names, row.PostedBy), row.PostedAt,
            CashBankPosting.NameOf(names, row.ReversedBy), row.ReversedAt,
            reversalJournalId, reversalJournalNumber);
    }
}
