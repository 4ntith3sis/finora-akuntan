using System.Security.Claims;
using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Bank Account &amp; Bank Transactions (Phase 6 §6–§7): registry rekening bank dengan masking
/// nomor, penerimaan/pengeluaran bank, transfer internal (kas→bank, bank→kas, bank→bank),
/// posting atomik ke General Journal, dan reversal. Registry = Administrator; transaksi =
/// AccountingWriter. Tidak ada kredensial atau data login perbankan yang disimpan.
/// </summary>
public static class BankEndpoints
{
    public static void MapBankEndpoints(this WebApplication app)
    {
        var bank = app.MapGroup("/api/v1/bank").RequireAuthorization("Authenticated");

        var accounts = bank.MapGroup("/accounts");
        accounts.MapGet("", ListAccountsAsync);
        accounts.MapGet("/{id:guid}", GetAccountAsync);
        accounts.MapPost("", CreateAccountAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
        accounts.MapPut("/{id:guid}", UpdateAccountAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();
        accounts.MapPatch("/{id:guid}/status", StatusAccountAsync)
            .RequireAuthorization("Administrator").AddEndpointFilter<CsrfEndpointFilter>();

        var transactions = bank.MapGroup("/transactions");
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

        bank.MapPost("/receipts", (BankTransactionRequest request, FinoraDbContext db, AuditWriter audit,
                HttpContext context, CancellationToken ct) =>
                CreateSimpleAsync(BankTransactionType.Receipt, request, db, audit, context, ct))
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        bank.MapPost("/payments", (BankTransactionRequest request, FinoraDbContext db, AuditWriter audit,
                HttpContext context, CancellationToken ct) =>
                CreateSimpleAsync(BankTransactionType.Payment, request, db, audit, context, ct))
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        bank.MapPost("/transfers", CreateTransferAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static Guid? CurrentUserId(HttpContext context) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static IResult TxNotFound() =>
        Results.NotFound(new ApiResponse<object>(false, "Transaksi bank tidak ditemukan.", null));

    private static string Mask(string? number) => CashBankRules.MaskAccountNumber(number);

    // ========================= Registry rekening bank =========================

    private static async Task<IResult> ListAccountsAsync(FinoraDbContext db, AccountingReportService reports,
        string? search, bool? active, DateOnly? startDate, DateOnly? endDate, int page = 1, int pageSize = 50,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        IQueryable<BankAccount> query = db.BankAccounts.AsNoTracking().Include(x => x.Account);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(x => x.BankName.ToLower().Contains(term) ||
                x.AccountName.ToLower().Contains(term) ||
                (x.BranchName != null && x.BranchName.ToLower().Contains(term)) ||
                (x.Description != null && x.Description.ToLower().Contains(term)));
        }
        if (active.HasValue) query = query.Where(x => x.IsActive == active.Value);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(x => x.BankName).ThenBy(x => x.AccountName)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var (balances, range, error) = await CashBankPosting.LoadBalancesAsync(db, reports,
            rows.Select(x => x.Account!).Where(x => x is not null).ToList(), startDate, endDate, ct);
        if (error is not null) return Invalid(error);
        var items = rows.Select(x => ToDto(x, balances)).ToList();
        return Results.Ok(new ApiResponse<object>(true, "Daftar rekening bank.",
            new { items, total, page, pageSize, startDate = range.Start, endDate = range.End }));
    }

    private static async Task<IResult> GetAccountAsync(Guid id, FinoraDbContext db,
        AccountingReportService reports, DateOnly? startDate, DateOnly? endDate, CancellationToken ct)
    {
        var row = await db.BankAccounts.AsNoTracking().Include(x => x.Account)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null || row.Account is null)
            return Results.NotFound(new ApiResponse<object>(false, "Rekening bank tidak ditemukan.", null));
        var (balances, range, error) = await CashBankPosting.LoadBalancesAsync(db, reports,
            [row.Account], startDate, endDate, ct);
        if (error is not null) return Invalid(error);
        return Results.Ok(new ApiResponse<object>(true, "Detail rekening bank.",
            new { account = ToDto(row, balances), startDate = range.Start, endDate = range.End }));
    }

    private static BankAccountDto ToDto(BankAccount row, Dictionary<Guid, AccountBalanceDto> balances) =>
        new(row.Id, row.BankName, row.AccountName, Mask(row.AccountNumber), row.AccountId,
            row.Account!.AccountCode, row.Account.AccountName, row.BranchName, row.Description, row.IsActive,
            balances.TryGetValue(row.AccountId, out var balance) ? balance : new AccountBalanceDto(0m, 0m, 0m, 0m),
            row.CreatedAt, row.UpdatedAt);

    private static async Task<IResult> CreateAccountAsync(BankAccountRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var issue = ValidateAccountRequest(request);
        if (issue is not null) return Invalid(issue);
        // Nomor rekening wajib valid sejak create (update punya jalur sendiri: null = nomor tetap).
        var numberIssue = CashBankRules.ValidateAccountNumber(request.AccountNumber);
        if (numberIssue is not null) return Invalid(numberIssue);
        var accountIssue = await CashBankPosting.ValidateUsableAccountAsync(db, request.AccountId, true, ct);
        if (accountIssue is not null) return Invalid(accountIssue);
        if (await db.BankAccounts.AnyAsync(x => x.AccountId == request.AccountId, ct))
            return Results.Conflict(new ApiResponse<object>(false, "Akun COA sudah menjadi rekening bank lain.", null));
        if (await db.CashAccounts.AnyAsync(x => x.AccountId == request.AccountId, ct))
            return Results.Conflict(new ApiResponse<object>(false, "Akun COA sudah menjadi rekening kas.", null));

        var row = new BankAccount
        {
            Id = Guid.NewGuid(),
            BankName = request.BankName.Trim(),
            AccountName = request.AccountName.Trim(),
            AccountNumber = request.AccountNumber!.Trim(),
            AccountId = request.AccountId,
            BranchName = string.IsNullOrWhiteSpace(request.BranchName) ? null : request.BranchName.Trim(),
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            IsActive = request.IsActive
        };
        db.BankAccounts.Add(row);
        audit.Add(CurrentUserId(context), "BankAccountCreated", "BankAccount", row.Id.ToString(),
            $"Rekening bank {row.BankName} {Mask(row.AccountNumber)} dibuat.", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Akun COA sudah menjadi rekening lain, atau nomor rekening pada bank yang sama sudah terdaftar.", null));
        }
        var created = await db.BankAccounts.AsNoTracking().Include(x => x.Account).FirstAsync(x => x.Id == row.Id, ct);
        var (balances, _, _) = await LoadSingleBalanceAsync(db, created.Account!, ct);
        return Results.Created($"/api/v1/bank/accounts/{row.Id}",
            new ApiResponse<object>(true, "Rekening bank dibuat.", ToDto(created, balances)));
    }

    private static string? ValidateAccountRequest(BankAccountRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.BankName) || request.BankName.Trim().Length > 100)
            return "Nama bank wajib diisi (maksimal 100 karakter).";
        if (string.IsNullOrWhiteSpace(request.AccountName) || request.AccountName.Trim().Length > 200)
            return "Nama rekening wajib diisi (maksimal 200 karakter).";
        if (request.BranchName is { Length: > 100 }) return "Nama cabang maksimal 100 karakter.";
        if (request.Description is { Length: > 500 }) return "Deskripsi maksimal 500 karakter.";
        return null;
    }

    private static async Task<IResult> UpdateAccountAsync(Guid id, BankAccountRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var row = await db.BankAccounts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null)
            return Results.NotFound(new ApiResponse<object>(false, "Rekening bank tidak ditemukan.", null));
        var issue = ValidateAccountRequest(request);
        if (issue is not null) return Invalid(issue);

        var changes = new List<string>();
        if (row.AccountId != request.AccountId)
        {
            if (await db.BankTransactions.AnyAsync(x => x.BankAccountId == id, ct))
                return Results.Conflict(new ApiResponse<object>(false,
                    "Akun COA rekening bank tidak dapat diubah karena sudah memiliki transaksi.", null));
            var accountIssue = await CashBankPosting.ValidateUsableAccountAsync(db, request.AccountId, true, ct);
            if (accountIssue is not null) return Invalid(accountIssue);
            if (await db.BankAccounts.AnyAsync(x => x.Id != id && x.AccountId == request.AccountId, ct))
                return Results.Conflict(new ApiResponse<object>(false, "Akun COA sudah menjadi rekening bank lain.", null));
            if (await db.CashAccounts.AnyAsync(x => x.AccountId == request.AccountId, ct))
                return Results.Conflict(new ApiResponse<object>(false, "Akun COA sudah menjadi rekening kas.", null));
            changes.Add("akun COA diubah");
            row.AccountId = request.AccountId;
        }

        // Nomor rekening: null/kosong saat update = nomor lama tetap (API tidak pernah mengecho nomor penuh).
        var newNumber = string.IsNullOrWhiteSpace(request.AccountNumber) ? null : request.AccountNumber.Trim();
        if (newNumber is not null)
        {
            var numberIssue = CashBankRules.ValidateAccountNumber(newNumber);
            if (numberIssue is not null) return Invalid(numberIssue);
            if (newNumber != row.AccountNumber)
            {
                changes.Add("nomor rekening diubah");
                row.AccountNumber = newNumber;
            }
        }

        var bankName = request.BankName.Trim();
        if (row.BankName != bankName) { changes.Add("nama bank diubah"); row.BankName = bankName; }
        var accountName = request.AccountName.Trim();
        if (row.AccountName != accountName) { changes.Add("nama rekening diubah"); row.AccountName = accountName; }
        var branch = string.IsNullOrWhiteSpace(request.BranchName) ? null : request.BranchName.Trim();
        if (row.BranchName != branch) { changes.Add("cabang diubah"); row.BranchName = branch; }
        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        if (row.Description != description) { changes.Add("deskripsi diubah"); row.Description = description; }
        if (row.IsActive != request.IsActive)
        {
            changes.Add($"status {(row.IsActive ? "aktif → nonaktif" : "nonaktif → aktif")}");
            row.IsActive = request.IsActive;
        }
        if (changes.Count == 0)
            return Results.Ok(new ApiResponse<object>(true, "Tidak ada perubahan pada rekening bank.", null));

        audit.Add(CurrentUserId(context), "BankAccountUpdated", "BankAccount", id.ToString(),
            $"Rekening bank {row.BankName} {Mask(row.AccountNumber)} diperbarui ({string.Join(", ", changes)}).", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false, "Rekening bank telah berubah. Muat ulang dan coba lagi.", null));
        }
        catch (DbUpdateException)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Nomor rekening pada bank yang sama sudah terdaftar pada rekening lain.", null));
        }
        var updated = await db.BankAccounts.AsNoTracking().Include(x => x.Account).FirstAsync(x => x.Id == id, ct);
        var (balances, _, _) = await LoadSingleBalanceAsync(db, updated.Account!, ct);
        return Results.Ok(new ApiResponse<object>(true, "Rekening bank diperbarui.", ToDto(updated, balances)));
    }

    private static async Task<IResult> StatusAccountAsync(Guid id, StatusRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var row = await db.BankAccounts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null)
            return Results.NotFound(new ApiResponse<object>(false, "Rekening bank tidak ditemukan.", null));
        if (row.IsActive == request.IsActive)
            return Results.Ok(new ApiResponse<object>(true, "Status rekening bank tidak berubah.",
                new { row.Id, row.IsActive }));
        var previous = row.IsActive ? "aktif" : "nonaktif";
        row.IsActive = request.IsActive;
        audit.Add(CurrentUserId(context), "BankAccountUpdated", "BankAccount", id.ToString(),
            $"Status rekening bank {row.BankName} {Mask(row.AccountNumber)} diubah: {previous} → {(row.IsActive ? "aktif" : "nonaktif")}.",
            context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false, "Rekening bank telah berubah. Muat ulang dan coba lagi.", null));
        }
        return Results.Ok(new ApiResponse<object>(true, "Status rekening bank diperbarui.", new { row.Id, row.IsActive }));
    }

    private static async Task<(Dictionary<Guid, AccountBalanceDto>, CashBankPosting.BalanceRange, string?)>
        LoadSingleBalanceAsync(FinoraDbContext db, Account account, CancellationToken ct) =>
        await CashBankPosting.LoadBalancesAsync(db, new AccountingReportService(db), [account], null, null, ct);

    // ========================= Riwayat & detail transaksi bank =========================

    private static async Task<IResult> ListTransactionsAsync(FinoraDbContext db, Guid? bankAccountId,
        BankTransactionType? type, BankTransferType? transferType, JournalStatus? status, string? search,
        DateOnly? startDate, DateOnly? endDate, int page = 1, int pageSize = 20,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = db.BankTransactions.AsNoTracking();
        if (bankAccountId.HasValue) query = query.Where(x => x.BankAccountId == bankAccountId.Value);
        if (type.HasValue) query = query.Where(x => x.Type == type.Value);
        if (transferType.HasValue) query = query.Where(x => x.TransferType == transferType.Value);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.TransactionNumber.Contains(term) || x.Description.Contains(term) ||
                (x.ReferenceNumber != null && x.ReferenceNumber.Contains(term)) ||
                x.BankAccount!.BankName.Contains(term) || x.BankAccount!.AccountName.Contains(term));
        }
        if (startDate.HasValue) query = query.Where(x => x.TransactionDate >= startDate.Value);
        if (endDate.HasValue) query = query.Where(x => x.TransactionDate <= endDate.Value);

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.TransactionDate)
            .ThenByDescending(x => x.TransactionNumber)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new
            {
                x.Id,
                x.TransactionNumber,
                x.Type,
                x.TransferType,
                x.BankAccountId,
                BankName = (string?)x.BankAccount!.BankName,
                BankNumberRaw = (string?)x.BankAccount!.AccountNumber,
                CounterpartCode = (string?)x.CounterpartAccount!.AccountCode,
                CounterpartName = (string?)x.CounterpartAccount!.AccountName,
                SrcCoaCode = (string?)x.TransferSourceAccount!.AccountCode,
                SrcCoaName = (string?)x.TransferSourceAccount!.AccountName,
                SrcBankName = (string?)db.BankAccounts.Where(b => b.AccountId == x.TransferSourceAccountId)
                    .Select(b => b.BankName).FirstOrDefault(),
                SrcBankNumberRaw = (string?)db.BankAccounts.Where(b => b.AccountId == x.TransferSourceAccountId)
                    .Select(b => b.AccountNumber).FirstOrDefault(),
                DstCoaCode = (string?)x.TransferDestinationAccount!.AccountCode,
                DstCoaName = (string?)x.TransferDestinationAccount!.AccountName,
                DstBankName = (string?)db.BankAccounts.Where(b => b.AccountId == x.TransferDestinationAccountId)
                    .Select(b => b.BankName).FirstOrDefault(),
                DstBankNumberRaw = (string?)db.BankAccounts.Where(b => b.AccountId == x.TransferDestinationAccountId)
                    .Select(b => b.AccountNumber).FirstOrDefault(),
                x.TransactionDate,
                x.Description,
                x.ReferenceNumber,
                x.Amount,
                x.Status,
                x.JournalEntryId,
                JournalNumber = (string?)x.JournalEntry!.JournalNumber,
                x.CreatedAt
            }).ToListAsync(ct);

        var items = rows.Select(row => new BankTransactionListItemDto(
            row.Id, row.TransactionNumber, row.Type, row.TransferType, row.BankAccountId,
            row.BankName ?? string.Empty, Mask(row.BankNumberRaw),
            ComposeLabel(row.Type, row.CounterpartCode, row.CounterpartName, row.SrcCoaCode, row.SrcCoaName,
                row.SrcBankName, row.SrcBankNumberRaw, row.DstCoaCode, row.DstCoaName, row.DstBankName,
                row.DstBankNumberRaw),
            row.TransactionDate, row.Description, row.ReferenceNumber, row.Amount, row.Status,
            row.JournalEntryId, row.JournalNumber, row.CreatedAt)).ToList();
        return Results.Ok(new ApiResponse<object>(true, "Daftar transaksi bank.",
            new { items, total, page, pageSize }));
    }

    private static string ComposeLabel(BankTransactionType type, string? counterpartCode, string? counterpartName,
        string? srcCoaCode, string? srcCoaName, string? srcBankName, string? srcBankNumber,
        string? dstCoaCode, string? dstCoaName, string? dstBankName, string? dstBankNumber)
    {
        if (type != BankTransactionType.Transfer)
            return $"{counterpartCode} {counterpartName}".Trim();
        static string Side(string? bankName, string? bankNumber, string? coaCode, string? coaName) =>
            bankName is not null ? $"{bankName} {Mask(bankNumber)}".Trim() : $"{coaCode} {coaName}".Trim();
        return $"{Side(srcBankName, srcBankNumber, srcCoaCode, srcCoaName)} → {Side(dstBankName, dstBankNumber, dstCoaCode, dstCoaName)}";
    }

    private static async Task<IResult> GetTransactionAsync(Guid id, FinoraDbContext db, CancellationToken ct)
    {
        var dto = await MapDetailAsync(db, id, ct);
        return dto is null ? TxNotFound() : Results.Ok(new ApiResponse<object>(true, "Detail transaksi bank.", dto));
    }

    // ========================= Create (Draft) =========================

    private static async Task<IResult> CreateSimpleAsync(BankTransactionType type, BankTransactionRequest request,
        FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var issue = await ValidateSimpleRequestAsync(db, request, ct);
        if (issue is not null) return Invalid(issue);

        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        var prefix = CashBankRules.PrefixFor(type);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var lastNumber = await CashBankPosting.AllocateTransactionNumberAsync(db, prefix, request.TransactionDate.Year, now, ct);
        var row = new BankTransaction
        {
            Id = Guid.NewGuid(),
            TransactionNumber = CashBankRules.FormatNumber(prefix, request.TransactionDate.Year, lastNumber),
            Type = type,
            BankAccountId = request.BankAccountId,
            CounterpartAccountId = request.CounterpartAccountId,
            TransactionDate = request.TransactionDate,
            Description = request.Description.Trim(),
            ReferenceNumber = string.IsNullOrWhiteSpace(request.ReferenceNumber) ? null : request.ReferenceNumber.Trim(),
            Amount = request.Amount,
            Status = JournalStatus.Draft,
            CreatedBy = userId
        };
        db.BankTransactions.Add(row);
        var counterpart = await db.Accounts.AsNoTracking().FirstAsync(x => x.Id == request.CounterpartAccountId!.Value, ct);
        audit.Add(userId, "BankTransactionCreated", "BankTransaction", row.Id.ToString(),
            $"{(type == BankTransactionType.Receipt ? "Penerimaan" : "Pengeluaran")} bank {row.TransactionNumber} dibuat sebagai Draft " +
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
        return Results.Created($"/api/v1/bank/transactions/{row.Id}",
            new ApiResponse<object>(true, "Transaksi bank dibuat sebagai Draft.", dto));
    }

    private static async Task<string?> ValidateSimpleRequestAsync(FinoraDbContext db, BankTransactionRequest request,
        CancellationToken ct)
    {
        if (request.TransactionDate == default) return "Tanggal transaksi wajib diisi.";
        if (string.IsNullOrWhiteSpace(request.Description)) return "Deskripsi transaksi wajib diisi.";
        if (request.Description.Trim().Length > 500) return "Deskripsi transaksi maksimal 500 karakter.";
        if (request.ReferenceNumber is { Length: > 100 }) return "Nomor referensi maksimal 100 karakter.";
        var amountIssue = CashBankRules.ValidateAmount(request.Amount);
        if (amountIssue is not null) return amountIssue;
        if (request.CounterpartAccountId is not Guid counterpartId)
            return "Akun lawan transaksi wajib diisi.";

        var bankAccount = await db.BankAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.BankAccountId, ct);
        if (bankAccount is null) return "Rekening bank tidak ditemukan.";
        if (!bankAccount.IsActive) return "Rekening bank tidak aktif.";
        var bankIssue = await CashBankPosting.ValidateUsableAccountAsync(db, bankAccount.AccountId, true, ct);
        if (bankIssue is not null) return bankIssue;
        var counterpartIssue = await CashBankPosting.ValidateUsableAccountAsync(db, counterpartId, false, ct);
        if (counterpartIssue is not null) return counterpartIssue;
        if (counterpartId == bankAccount.AccountId)
            return "Akun lawan harus berbeda dari rekening bank.";
        if (await db.CashAccounts.AnyAsync(x => x.AccountId == counterpartId, ct) ||
            await db.BankAccounts.AnyAsync(x => x.AccountId == counterpartId, ct))
            return "Gunakan transfer untuk perpindahan antar rekening kas atau bank.";
        if (await CashBankPosting.FindPeriodAsync(db, request.TransactionDate, ct) is null)
            return "Tidak ada periode fiskal untuk tanggal transaksi.";
        return null;
    }

    private sealed record ResolvedTransfer(
        CashAccount? SourceCash, BankAccount? SourceBank, CashAccount? DestinationCash, BankAccount? DestinationBank);

    /// <summary>Hasil resolusi sisi transfer: <c>Error</c> non-null bila validasi gagal.</summary>
    private sealed record TransferResolution(IResult? Error, ResolvedTransfer Sides,
        Guid SourceAccountId, Guid DestinationAccountId);

    /// <summary>
    /// Resolusi sisi transfer ke registry + COA (§7.3–7.5): sisi wajib sesuai jenis, kedua
    /// rekening aktif, kedua akun COA Aset-aktif-nonheader, dan sumber ≠ tujuan.
    /// </summary>
    private static async Task<TransferResolution> ResolveTransferSidesAsync(FinoraDbContext db,
        BankTransferRequest request, CancellationToken ct)
    {
        static TransferResolution Fail(string message) =>
            new(Invalid(message), new ResolvedTransfer(null, null, null, null), default, default);

        CashAccount? sourceCash = null, destinationCash = null;
        BankAccount? sourceBank = null, destinationBank = null;

        switch (request.TransferType)
        {
            case BankTransferType.CashToBank:
                if (request.SourceCashAccountId is not Guid sc || request.DestinationBankAccountId is not Guid dbk)
                    return Fail("Transfer kas ke bank memerlukan rekening kas sumber dan rekening bank tujuan.");
                sourceCash = await db.CashAccounts.AsNoTracking().Include(x => x.Account)
                    .FirstOrDefaultAsync(x => x.Id == sc, ct);
                destinationBank = await db.BankAccounts.AsNoTracking().Include(x => x.Account)
                    .FirstOrDefaultAsync(x => x.Id == dbk, ct);
                break;
            case BankTransferType.BankToCash:
                if (request.SourceBankAccountId is not Guid sb || request.DestinationCashAccountId is not Guid dc)
                    return Fail("Transfer bank ke kas memerlukan rekening bank sumber dan rekening kas tujuan.");
                sourceBank = await db.BankAccounts.AsNoTracking().Include(x => x.Account)
                    .FirstOrDefaultAsync(x => x.Id == sb, ct);
                destinationCash = await db.CashAccounts.AsNoTracking().Include(x => x.Account)
                    .FirstOrDefaultAsync(x => x.Id == dc, ct);
                break;
            case BankTransferType.BankToBank:
                if (request.SourceBankAccountId is not Guid sb2 || request.DestinationBankAccountId is not Guid dbk2)
                    return Fail("Transfer antar bank memerlukan rekening bank sumber dan rekening bank tujuan.");
                sourceBank = await db.BankAccounts.AsNoTracking().Include(x => x.Account)
                    .FirstOrDefaultAsync(x => x.Id == sb2, ct);
                destinationBank = await db.BankAccounts.AsNoTracking().Include(x => x.Account)
                    .FirstOrDefaultAsync(x => x.Id == dbk2, ct);
                break;
            default:
                return Fail("Jenis transfer tidak valid.");
        }

        var sides = new ResolvedTransfer(sourceCash, sourceBank, destinationCash, destinationBank);
        if (sourceCash is null && sourceBank is null) return Fail("Rekening sumber tidak ditemukan.");
        if (destinationCash is null && destinationBank is null) return Fail("Rekening tujuan tidak ditemukan.");
        if (sourceCash is { IsActive: false } || sourceBank is { IsActive: false })
            return Fail("Rekening sumber tidak aktif.");
        if (destinationCash is { IsActive: false } || destinationBank is { IsActive: false })
            return Fail("Rekening tujuan tidak aktif.");
        var sourceAccount = sourceCash?.Account ?? sourceBank?.Account;
        var destinationAccount = destinationCash?.Account ?? destinationBank?.Account;
        if (sourceAccount is null || destinationAccount is null)
            return Fail("Akun COA rekening transfer tidak ditemukan.");
        var sourceIssue = await CashBankPosting.ValidateUsableAccountAsync(db, sourceAccount.Id, true, ct);
        if (sourceIssue is not null) return Fail($"Sumber: {sourceIssue}");
        var destinationIssue = await CashBankPosting.ValidateUsableAccountAsync(db, destinationAccount.Id, true, ct);
        if (destinationIssue is not null) return Fail($"Tujuan: {destinationIssue}");
        var distinctIssue = CashBankRules.ValidateDistinctAccounts(sourceAccount.Id, destinationAccount.Id);
        if (distinctIssue is not null) return Fail(distinctIssue);

        return new TransferResolution(null, sides, sourceAccount.Id, destinationAccount.Id);
    }

    private static async Task<IResult> CreateTransferAsync(BankTransferRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        if (request.TransactionDate == default) return Invalid("Tanggal transaksi wajib diisi.");
        if (string.IsNullOrWhiteSpace(request.Description)) return Invalid("Deskripsi transaksi wajib diisi.");
        if (request.Description.Trim().Length > 500) return Invalid("Deskripsi transaksi maksimal 500 karakter.");
        if (request.ReferenceNumber is { Length: > 100 }) return Invalid("Nomor referensi maksimal 100 karakter.");
        var amountIssue = CashBankRules.ValidateAmount(request.Amount);
        if (amountIssue is not null) return Invalid(amountIssue);
        if (await CashBankPosting.FindPeriodAsync(db, request.TransactionDate, ct) is null)
            return Invalid("Tidak ada periode fiskal untuk tanggal transaksi.");

        var resolution = await ResolveTransferSidesAsync(db, request, ct);
        if (resolution.Error is not null) return resolution.Error;
        var sides = resolution.Sides;
        var sourceAccountId = resolution.SourceAccountId;
        var destinationAccountId = resolution.DestinationAccountId;

        var bankAccountId = request.TransferType switch
        {
            BankTransferType.CashToBank => sides.DestinationBank!.Id,
            _ => sides.SourceBank!.Id
        };

        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        var prefix = CashBankRules.PrefixFor(BankTransactionType.Transfer);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var lastNumber = await CashBankPosting.AllocateTransactionNumberAsync(db, prefix, request.TransactionDate.Year, now, ct);
        var row = new BankTransaction
        {
            Id = Guid.NewGuid(),
            TransactionNumber = CashBankRules.FormatNumber(prefix, request.TransactionDate.Year, lastNumber),
            Type = BankTransactionType.Transfer,
            TransferType = request.TransferType,
            BankAccountId = bankAccountId,
            TransferSourceAccountId = sourceAccountId,
            TransferDestinationAccountId = destinationAccountId,
            TransactionDate = request.TransactionDate,
            Description = request.Description.Trim(),
            ReferenceNumber = string.IsNullOrWhiteSpace(request.ReferenceNumber) ? null : request.ReferenceNumber.Trim(),
            Amount = request.Amount,
            Status = JournalStatus.Draft,
            CreatedBy = userId
        };
        db.BankTransactions.Add(row);
        audit.Add(userId, "BankTransactionCreated", "BankTransaction", row.Id.ToString(),
            $"Transfer {TransferLabel(request.TransferType)} {row.TransactionNumber} dibuat sebagai Draft (Rp{row.Amount:N2}).",
            context);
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
        return Results.Created($"/api/v1/bank/transactions/{row.Id}",
            new ApiResponse<object>(true, "Transfer dibuat sebagai Draft.", dto));
    }

    private static string TransferLabel(BankTransferType type) => type switch
    {
        BankTransferType.CashToBank => "kas ke bank",
        BankTransferType.BankToCash => "bank ke kas",
        _ => "antar bank"
    };

    // ========================= Update / Delete (Draft saja) =========================

    private static async Task<IResult> UpdateTransactionAsync(Guid id, BankTransactionRequest request,
        FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var row = await db.BankTransactions.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return TxNotFound();
        if (row.Status != JournalStatus.Draft)
            return Results.Conflict(new ApiResponse<object>(false, row.Status == JournalStatus.Posted
                ? "Transaksi berstatus Posted tidak dapat diubah. Gunakan reversal untuk koreksi."
                : "Transaksi berstatus Reversed tidak dapat diubah.", null));
        if (row.Type == BankTransactionType.Transfer)
            return Results.Conflict(new ApiResponse<object>(false,
                "Transfer Draft diubah dengan menghapus dan membuatnya kembali.", null));

        var issue = await ValidateSimpleRequestAsync(db, request, ct);
        if (issue is not null) return Invalid(issue);

        row.BankAccountId = request.BankAccountId;
        row.CounterpartAccountId = request.CounterpartAccountId;
        row.TransactionDate = request.TransactionDate;
        row.Description = request.Description.Trim();
        row.ReferenceNumber = string.IsNullOrWhiteSpace(request.ReferenceNumber) ? null : request.ReferenceNumber.Trim();
        row.Amount = request.Amount;
        audit.Add(CurrentUserId(context), "BankTransactionUpdated", "BankTransaction", id.ToString(),
            $"Transaksi bank {row.TransactionNumber} diubah (Draft, total Rp{row.Amount:N2}).", context);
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
        return Results.Ok(new ApiResponse<object>(true, "Transaksi bank diperbarui.", dto));
    }

    private static async Task<IResult> DeleteTransactionAsync(Guid id, FinoraDbContext db, AuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        var row = await db.BankTransactions.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return TxNotFound();
        if (row.Status != JournalStatus.Draft)
            return Results.Conflict(new ApiResponse<object>(false, row.Status == JournalStatus.Posted
                ? "Transaksi berstatus Posted tidak dapat dihapus. Gunakan reversal untuk koreksi."
                : "Transaksi berstatus Reversed tidak dapat dihapus.", null));

        var number = row.TransactionNumber;
        db.BankTransactions.Remove(row);
        audit.Add(CurrentUserId(context), "BankTransactionDeleted", "BankTransaction", id.ToString(),
            $"Transaksi bank {number} (Draft) dihapus permanen.", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Transaksi telah diposting oleh pengguna lain dan tidak dapat dihapus.", null));
        }
        return Results.Ok(new ApiResponse<object>(true, "Transaksi bank dihapus.", new { id }));
    }

    // ========================= Posting atomik =========================

    private static async Task<IResult> PostTransactionAsync(Guid id, FinoraDbContext db, AuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;

        var row = await db.BankTransactions.AsNoTracking()
            .Include(x => x.BankAccount).ThenInclude(a => a!.Account)
            .Include(x => x.CounterpartAccount)
            .Include(x => x.TransferSourceAccount)
            .Include(x => x.TransferDestinationAccount)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return TxNotFound();
        if (row.Status != JournalStatus.Draft)
            return Results.Conflict(new ApiResponse<object>(false, "Hanya transaksi Draft yang dapat diposting.", null));
        if (!row.BankAccount!.IsActive)
            return Invalid("Rekening bank tidak aktif. Aktifkan kembali sebelum posting.");

        // Sisi jurnal (Debit, Credit) mengikuti jenis transaksi (§7.1–7.5).
        Guid debitAccountId;
        Guid creditAccountId;
        Guid? counterpartId = null;
        switch (row.Type)
        {
            case BankTransactionType.Receipt:
                if (row.CounterpartAccount is null || row.BankAccount.Account is null)
                    return Invalid("Akun COA transaksi tidak ditemukan.");
                debitAccountId = row.BankAccount.AccountId;
                creditAccountId = row.CounterpartAccountId!.Value;
                counterpartId = creditAccountId;
                break;
            case BankTransactionType.Payment:
                if (row.CounterpartAccount is null || row.BankAccount.Account is null)
                    return Invalid("Akun COA transaksi tidak ditemukan.");
                debitAccountId = row.CounterpartAccountId!.Value;
                creditAccountId = row.BankAccount.AccountId;
                counterpartId = debitAccountId;
                break;
            default:
                if (row.TransferSourceAccount is null || row.TransferDestinationAccount is null ||
                    row.BankAccount.Account is null)
                    return Invalid("Akun COA transfer tidak ditemukan.");
                debitAccountId = row.TransferDestinationAccountId!.Value;
                creditAccountId = row.TransferSourceAccountId!.Value;
                break;
        }

        var amountIssue = CashBankRules.ValidateAmount(row.Amount);
        if (amountIssue is not null) return Invalid(amountIssue);
        var bankIssue = await CashBankPosting.ValidateUsableAccountAsync(db, row.BankAccount.AccountId, true, ct);
        if (bankIssue is not null) return Invalid(bankIssue);
        if (counterpartId is Guid otherAccountId)
        {
            // Penerimaan/pengeluaran bank: akun lawan boleh non-Aset (pendapatan, beban, utang, dst).
            var counterpartIssue = await CashBankPosting.ValidateUsableAccountAsync(db, otherAccountId, false, ct);
            if (counterpartIssue is not null) return Invalid(counterpartIssue);
        }
        else
        {
            // Transfer: kedua sisi wajib akun Aset aktif non-header (registry kas/bank sudah divalidasi saat create).
            var sourceIssue = await CashBankPosting.ValidateUsableAccountAsync(db, creditAccountId, true, ct);
            if (sourceIssue is not null) return Invalid($"Sumber: {sourceIssue}");
            var destinationIssue = await CashBankPosting.ValidateUsableAccountAsync(db, debitAccountId, true, ct);
            if (destinationIssue is not null) return Invalid($"Tujuan: {destinationIssue}");
        }
        var period = await CashBankPosting.FindPeriodAsync(db, row.TransactionDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk tanggal transaksi.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal tanggal transaksi harus berstatus Open untuk posting.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var journalNumber = JournalRules.FormatNumber(row.TransactionDate.Year,
            await CashBankPosting.AllocateJournalNumberAsync(db, row.TransactionDate.Year, now, ct));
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

        var claimed = await db.BankTransactions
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
            var current = await db.BankTransactions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (current is null) return TxNotFound();
            return current.Status != JournalStatus.Draft
                ? Results.Conflict(new ApiResponse<object>(false, "Hanya transaksi Draft yang dapat diposting.", null))
                : Results.Conflict(new ApiResponse<object>(false,
                    "Transaksi telah berubah oleh pengguna lain. Muat ulang dan coba lagi.", null));
        }

        var action = row.Type == BankTransactionType.Transfer ? "BankTransferPosted" : "BankTransactionPosted";
        audit.Add(userId, action, "BankTransaction", id.ToString(),
            $"{(row.Type == BankTransactionType.Transfer ? "Transfer" : row.Type == BankTransactionType.Receipt ? "Penerimaan" : "Pengeluaran")} bank " +
            $"{row.TransactionNumber} diposting melalui jurnal {journalNumber} (Rp{row.Amount:N2}).", context);
        audit.Add(userId, "JournalCreated", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} dibuat otomatis dari transaksi bank {row.TransactionNumber}.", context);
        audit.Add(userId, "JournalPosted", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} diposting otomatis dari transaksi bank {row.TransactionNumber} (total Rp{row.Amount:N2}).", context);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var dto = await MapDetailAsync(db, id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Transaksi bank diposting.", dto));
    }

    // ========================= Reversal =========================

    private static async Task<IResult> ReverseTransactionAsync(Guid id, TransactionReverseRequest request,
        FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;

        var row = await db.BankTransactions.AsNoTracking()
            .Include(x => x.JournalEntry).ThenInclude(j => j!.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return TxNotFound();
        if (row.Status == JournalStatus.Draft)
            return Results.Conflict(new ApiResponse<object>(false, "Hanya transaksi Posted yang dapat di-reverse.", null));
        if (row.Status == JournalStatus.Reversed)
            return Results.Conflict(new ApiResponse<object>(false, "Transaksi sudah pernah di-reverse.", null));
        // Pembayaran yang sudah dialokasikan ke piutang/utang tidak boleh di-reverse sebelum
        // alokasinya dilepas — mencegah subledger menunjuk pembayaran yang jurnalnya dibalik (§9.4).
        if (await db.PaymentAllocations.AnyAsync(x => x.BankTransactionId == id, ct))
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
        var claimedTransaction = await db.BankTransactions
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
            audit.Add(userId, "BankTransactionReversed", "BankTransaction", id.ToString(),
                $"Transaksi bank {row.TransactionNumber} di-reverse melalui jurnal {journalNumber} pada {reversalDate:yyyy-MM-dd}.", context);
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
        return Results.Ok(new ApiResponse<object>(true, "Transaksi bank di-reverse.", dto));
    }

    // ========================= Pemetaan detail =========================

    private static async Task<BankTransactionDto?> MapDetailAsync(FinoraDbContext db, Guid id, CancellationToken ct)
    {
        var row = await db.BankTransactions.AsNoTracking()
            .Include(x => x.BankAccount).ThenInclude(a => a!.Account)
            .Include(x => x.CounterpartAccount)
            .Include(x => x.TransferSourceAccount)
            .Include(x => x.TransferDestinationAccount)
            .Include(x => x.JournalEntry)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return null;

        var names = await CashBankPosting.LoadUserNamesAsync(db,
            [row.CreatedBy, row.PostedBy, row.ReversedBy], ct);
        Guid? reversalJournalId = null;
        string? reversalJournalNumber = null;
        if (row.JournalEntryId is Guid journalId)
        {
            var reversal = await db.JournalEntries.AsNoTracking()
                .Where(x => x.ReversalOfJournalId == journalId)
                .Select(x => new { x.Id, x.JournalNumber })
                .FirstOrDefaultAsync(ct);
            reversalJournalId = reversal?.Id;
            reversalJournalNumber = reversal?.JournalNumber;
        }

        return new BankTransactionDto(
            row.Id, row.TransactionNumber, row.Type, row.TransferType,
            row.BankAccountId, row.BankAccount!.BankName, Mask(row.BankAccount.AccountNumber),
            row.CounterpartAccountId, row.CounterpartAccount?.AccountCode, row.CounterpartAccount?.AccountName,
            row.TransferSourceAccountId, row.TransferSourceAccount?.AccountCode, row.TransferSourceAccount?.AccountName,
            row.TransferDestinationAccountId, row.TransferDestinationAccount?.AccountCode,
            row.TransferDestinationAccount?.AccountName,
            row.TransactionDate, row.Description, row.ReferenceNumber, row.Amount,
            row.Status, row.JournalEntryId, row.JournalEntry?.JournalNumber,
            CashBankPosting.NameOf(names, row.CreatedBy), row.CreatedAt,
            CashBankPosting.NameOf(names, row.PostedBy), row.PostedAt,
            CashBankPosting.NameOf(names, row.ReversedBy), row.ReversedAt,
            reversalJournalId, reversalJournalNumber);
    }
}
