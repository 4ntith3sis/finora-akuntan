using System.Security.Claims;
using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Accounts Payable (Phase 7 §7): utang usaha manual Draft → Posted → Reversed.
/// Posting atomik membuat General Journal 2 baris (Debit akun lawan / Credit akun utang)
/// tanpa hardcode akun. Lifecycle &amp; otorisasi cermin receivable.
/// </summary>
public static class PayableEndpoints
{
    public static void MapPayableEndpoints(this WebApplication app)
    {
        var payables = app.MapGroup("/api/v1/payables").RequireAuthorization("Authenticated");
        payables.MapGet("", ListAsync);
        payables.MapGet("/{id:guid}", GetAsync);
        payables.MapGet("/{id:guid}/payments", PaymentsAsync);
        payables.MapPost("", CreateAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        payables.MapPost("/{id:guid}/post", PostAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        payables.MapPost("/{id:guid}/reverse", ReverseAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static Guid? CurrentUserId(HttpContext context) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static IResult NotFoundResult() =>
        Results.NotFound(new ApiResponse<object>(false, "Payable tidak ditemukan.", null));

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    // ---------- Daftar ----------

    private static async Task<IResult> ListAsync(FinoraDbContext db, string? search, Guid? supplierId,
        SubledgerStatus? status, bool? overdue, DateOnly? startDate, DateOnly? endDate,
        int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var today = Today;

        IQueryable<Payable> query = db.Payables.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.PayableNumber.Contains(term) || x.Description.Contains(term) ||
                (x.ReferenceNumber != null && x.ReferenceNumber.Contains(term)) ||
                x.Supplier!.Name.Contains(term));
        }
        if (supplierId.HasValue) query = query.Where(x => x.SupplierId == supplierId.Value);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        if (overdue == true)
            query = query.Where(x => x.DueDate < today &&
                (x.Status == SubledgerStatus.Open || x.Status == SubledgerStatus.PartiallyPaid));
        else if (overdue == false)
            query = query.Where(x => x.DueDate >= today ||
                (x.Status != SubledgerStatus.Open && x.Status != SubledgerStatus.PartiallyPaid));
        if (startDate.HasValue) query = query.Where(x => x.TransactionDate >= startDate.Value);
        if (endDate.HasValue) query = query.Where(x => x.TransactionDate <= endDate.Value);

        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(x => x.TransactionDate).ThenByDescending(x => x.PayableNumber)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Include(x => x.Supplier)
            .Include(x => x.PayableAccount)
            .Include(x => x.CounterpartAccount)
            .Include(x => x.JournalEntry)
            .AsSplitQuery()
            .ToListAsync(ct);

        var creatorNames = await CashBankPosting.LoadUserNamesAsync(db,
            rows.Select(x => (Guid?)x.CreatedBy).ToList(), ct);
        var items = rows.Select(x => new PayableListItemDto(
            x.Id, x.PayableNumber, x.SupplierId, x.Supplier!.SupplierCode, x.Supplier.Name,
            x.TransactionDate, x.DueDate, x.Description, x.ReferenceNumber, x.OriginalAmount,
            x.OutstandingAmount, x.Status, ArApRules.IsOverdue(x.Status, x.DueDate, today),
            x.PayableAccountId, x.PayableAccount!.AccountCode, x.PayableAccount.AccountName,
            x.CounterpartAccountId, x.CounterpartAccount!.AccountCode, x.CounterpartAccount.AccountName,
            x.JournalEntryId, x.JournalEntry?.JournalNumber,
            CashBankPosting.NameOf(creatorNames, x.CreatedBy), x.CreatedAt)).ToList();
        return Results.Ok(new ApiResponse<object>(true, "Daftar payable.",
            new { items, total, page, pageSize }));
    }

    // ---------- Detail & riwayat pembayaran ----------

    private static async Task<IResult> GetAsync(Guid id, FinoraDbContext db, CancellationToken ct)
    {
        var dto = await MapDetailAsync(db, id, ct);
        return dto is null ? NotFoundResult()
            : Results.Ok(new ApiResponse<object>(true, "Detail payable.", dto));
    }

    private static async Task<IResult> PaymentsAsync(Guid id, FinoraDbContext db, CancellationToken ct)
    {
        if (!await db.Payables.AsNoTracking().AnyAsync(x => x.Id == id, ct)) return NotFoundResult();
        var payments = await ArApShared.Project(db, ArApShared.ByPaymentDescending(
                db.PaymentAllocations.AsNoTracking().Where(x => x.PayableId == id)))
            .ToListAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Riwayat pembayaran payable.",
            new { items = payments, total = payments.Count }));
    }

    // ---------- Create (Draft) ----------

    private static async Task<IResult> CreateAsync(PayableRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var validation = await ValidateRequestAsync(db, request, ct);
        if (validation.Issue is not null) return Invalid(validation.Issue);
        var supplier = validation.Supplier;
        var payableAccountId = validation.PayableAccountId;

        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var lastNumber = await CashBankPosting.AllocateTransactionNumberAsync(db,
            ArApRules.PayablePrefix, request.TransactionDate.Year, now, ct);
        var row = new Payable
        {
            Id = Guid.NewGuid(),
            PayableNumber = ArApRules.FormatNumber(ArApRules.PayablePrefix,
                request.TransactionDate.Year, lastNumber),
            SupplierId = supplier!.Id,
            TransactionDate = request.TransactionDate,
            DueDate = ResolveDueDate(request, supplier),
            Description = request.Description.Trim(),
            ReferenceNumber = string.IsNullOrWhiteSpace(request.ReferenceNumber)
                ? null : request.ReferenceNumber.Trim(),
            OriginalAmount = request.Amount,
            OutstandingAmount = request.Amount,
            Status = SubledgerStatus.Draft,
            PayableAccountId = payableAccountId!.Value,
            CounterpartAccountId = request.CounterpartAccountId,
            CreatedBy = userId
        };
        db.Payables.Add(row);
        audit.Add(userId, "PayableCreated", "Payable", row.Id.ToString(),
            $"Utang {row.PayableNumber} dibuat sebagai Draft (Rp{row.OriginalAmount:N2}, " +
            $"pemasok {supplier!.SupplierCode}).", context);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ArApShared.IsPayableNumberConflict(ex))
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Nomor payable bentrok. Silakan coba lagi.", null));
        }
        var dto = await MapDetailAsync(db, row.Id, ct);
        return Results.Created($"/api/v1/payables/{row.Id}",
            new ApiResponse<object>(true, "Payable dibuat sebagai Draft.", dto));
    }

    // ---------- Posting atomik ----------

    private static async Task<IResult> PostAsync(Guid id, FinoraDbContext db, AuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;

        var row = await db.Payables.AsNoTracking()
            .Include(x => x.Supplier)
            .Include(x => x.PayableAccount)
            .Include(x => x.CounterpartAccount)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        if (row.Status != SubledgerStatus.Draft)
            return Results.Conflict(new ApiResponse<object>(false, "Hanya payable Draft yang dapat diposting.", null));

        var amountIssue = ArApRules.ValidateAmount(row.OriginalAmount);
        if (amountIssue is not null) return Invalid(amountIssue);
        var apIssue = await ValidateApAccountAsync(db, row.PayableAccountId, ct);
        if (apIssue is not null) return Invalid(apIssue);
        var counterpartIssue = await CashBankPosting.ValidateUsableAccountAsync(db,
            row.CounterpartAccountId, false, ct);
        if (counterpartIssue is not null) return Invalid(counterpartIssue);
        var period = await CashBankPosting.FindPeriodAsync(db, row.TransactionDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk tanggal transaksi.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal tanggal transaksi harus berstatus Open untuk posting.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var journalNumber = JournalRules.FormatNumber(row.TransactionDate.Year,
            await CashBankPosting.AllocateJournalNumberAsync(db, row.TransactionDate.Year, now, ct));
        // Jurnal pengakuan: Debit akun lawan (mis. beban) / Credit akun utang (§7.3).
        var journal = CashBankPosting.BuildPostedJournal(journalNumber, row.TransactionDate,
            $"[{row.PayableNumber}] {row.Description}", row.ReferenceNumber, row.OriginalAmount,
            row.CounterpartAccountId, row.PayableAccountId, period.Id, userId, now);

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

        var claimed = await db.Payables
            .Where(x => x.Id == id && x.Status == SubledgerStatus.Draft && x.UpdatedAt == row.UpdatedAt)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, SubledgerStatus.Open)
                .SetProperty(x => x.JournalEntryId, (Guid?)journal.Id)
                .SetProperty(x => x.PostedBy, userId)
                .SetProperty(x => x.PostedAt, now)
                .SetProperty(x => x.UpdatedAt, now), ct);
        if (claimed == 0)
        {
            await transaction.RollbackAsync(ct);
            var current = await db.Payables.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (current is null) return NotFoundResult();
            return current.Status != SubledgerStatus.Draft
                ? Results.Conflict(new ApiResponse<object>(false, "Hanya payable Draft yang dapat diposting.", null))
                : Results.Conflict(new ApiResponse<object>(false,
                    "Payable telah berubah oleh pengguna lain. Muat ulang dan coba lagi.", null));
        }

        audit.Add(userId, "PayablePosted", "Payable", id.ToString(),
            $"Utang {row.PayableNumber} diposting melalui jurnal {journalNumber} " +
            $"(Rp{row.OriginalAmount:N2}).", context);
        audit.Add(userId, "JournalCreated", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} dibuat otomatis dari payable {row.PayableNumber}.", context);
        audit.Add(userId, "JournalPosted", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} diposting otomatis dari payable {row.PayableNumber} " +
            $"(total Rp{row.OriginalAmount:N2}).", context);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var dto = await MapDetailAsync(db, id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Payable diposting.", dto));
    }

    // ---------- Reversal ----------

    private static async Task<IResult> ReverseAsync(Guid id, TransactionReverseRequest request,
        FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;

        var row = await db.Payables.AsNoTracking()
            .Include(x => x.JournalEntry).ThenInclude(j => j!.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        if (row.Status == SubledgerStatus.Draft)
            return Results.Conflict(new ApiResponse<object>(false,
                "Hanya payable Posted yang dapat di-reverse.", null));
        if (row.Status == SubledgerStatus.Reversed)
            return Results.Conflict(new ApiResponse<object>(false, "Payable sudah pernah di-reverse.", null));
        if (await db.PaymentAllocations.AnyAsync(x => x.PayableId == id, ct))
            return Results.Conflict(new ApiResponse<object>(false,
                "Payable memiliki alokasi pembayaran. Lepas seluruh alokasi sebelum melakukan reversal.", null));
        var original = row.JournalEntry;
        if (original is null || original.Status != JournalStatus.Posted)
            return Results.Conflict(new ApiResponse<object>(false, "Jurnal payable tidak berstatus Posted.", null));

        var reversalDate = request.ReversalDate ?? row.TransactionDate;
        var period = await CashBankPosting.FindPeriodAsync(db, reversalDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk tanggal reversal.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal tanggal reversal harus berstatus Open.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var claimedRow = await db.Payables
            .Where(x => x.Id == id && x.Status == SubledgerStatus.Open)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, SubledgerStatus.Reversed)
                .SetProperty(x => x.OutstandingAmount, 0m)
                .SetProperty(x => x.ReversedBy, userId)
                .SetProperty(x => x.ReversedAt, now)
                .SetProperty(x => x.UpdatedAt, now), ct);
        if (claimedRow == 0)
        {
            await transaction.RollbackAsync(ct);
            return Results.Conflict(new ApiResponse<object>(false,
                "Payable tidak berstatus Open atau sudah berubah. Muat ulang dan coba lagi.", null));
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
                "Jurnal payable tidak berstatus Posted atau sudah pernah di-reverse.", null));
        }

        try
        {
            var journalNumber = JournalRules.FormatNumber(reversalDate.Year,
                await CashBankPosting.AllocateJournalNumberAsync(db, reversalDate.Year, now, ct));
            var reversal = CashBankPosting.BuildReversalJournal(journalNumber, original, reversalDate,
                period.Id, userId, now);
            db.JournalEntries.Add(reversal);
            audit.Add(userId, "PayableReversed", "Payable", id.ToString(),
                $"Utang {row.PayableNumber} di-reverse melalui jurnal {journalNumber} " +
                $"pada {reversalDate:yyyy-MM-dd}.", context);
            audit.Add(userId, "JournalReversed", "JournalEntry", original.Id.ToString(),
                $"Jurnal {original.JournalNumber} di-reverse oleh {journalNumber} pada {reversalDate:yyyy-MM-dd}.",
                context);
            audit.Add(userId, "JournalCreated", "JournalEntry", reversal.Id.ToString(),
                $"Jurnal {journalNumber} dibuat sebagai reversal dari {original.JournalNumber} " +
                $"pada {reversalDate:yyyy-MM-dd}.", context);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (CashBankPosting.IsJournalNumberConflict(ex))
        {
            return Results.Conflict(new ApiResponse<object>(false, "Nomor jurnal bentrok. Silakan coba lagi.", null));
        }
        var dto = await MapDetailAsync(db, id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Payable di-reverse.", dto));
    }

    // ---------- Validasi create ----------

    private static async Task<(string? Issue, Supplier? Supplier, Guid? PayableAccountId)> ValidateRequestAsync(
        FinoraDbContext db, PayableRequest request, CancellationToken ct)
    {
        Supplier? supplier = null;
        Guid? payableAccountId = null;
        if (request.TransactionDate == default) return ("Tanggal transaksi wajib diisi.", null, null);
        if (string.IsNullOrWhiteSpace(request.Description)) return ("Deskripsi transaksi wajib diisi.", null, null);
        if (request.Description.Trim().Length > 500) return ("Deskripsi transaksi maksimal 500 karakter.", null, null);
        if (request.ReferenceNumber is { Length: > 100 })
            return ("Nomor referensi maksimal 100 karakter.", null, null);
        var amountIssue = ArApRules.ValidateAmount(request.Amount);
        if (amountIssue is not null) return (amountIssue, null, null);

        supplier = await db.Suppliers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.SupplierId, ct);
        if (supplier is null) return ("Pemasok tidak ditemukan.", null, null);
        if (!supplier.IsActive)
            return ("Pemasok nonaktif. Aktifkan kembali sebelum membuat transaksi baru.", null, null);

        payableAccountId = request.PayableAccountId ?? supplier.PayableAccountId;
        if (payableAccountId is not Guid accountId)
            return ("Akun utang wajib dipilih (pada transaksi atau pada pemasok).", null, null);
        var apIssue = await ValidateApAccountAsync(db, accountId, ct);
        if (apIssue is not null) return (apIssue, null, null);
        var counterpartIssue = await CashBankPosting.ValidateUsableAccountAsync(db,
            request.CounterpartAccountId, false, ct);
        if (counterpartIssue is not null) return (counterpartIssue, null, null);
        if (request.CounterpartAccountId == accountId)
            return ("Akun lawan harus berbeda dari akun utang.", null, null);

        if (request.DueDate is DateOnly dueDate)
        {
            var dueIssue = ArApRules.ValidateDueDate(request.TransactionDate, dueDate);
            if (dueIssue is not null) return (dueIssue, null, null);
        }
        if (await CashBankPosting.FindPeriodAsync(db, request.TransactionDate, ct) is null)
            return ("Tidak ada periode fiskal untuk tanggal transaksi.", null, null);
        return (null, supplier, payableAccountId);
    }

    /// <summary>Akun utang transaksi: ada, aktif, non-header, bertipe Liability (§7.4).</summary>
    private static async Task<string?> ValidateApAccountAsync(FinoraDbContext db, Guid accountId,
        CancellationToken ct)
    {
        var issue = await CashBankPosting.ValidateUsableAccountAsync(db, accountId, false, ct);
        if (issue is not null) return issue;
        var account = await db.Accounts.AsNoTracking().FirstAsync(x => x.Id == accountId, ct);
        return account.AccountType == AccountType.Liability
            ? null
            : $"Akun {account.AccountCode} harus bertipe Liabilitas.";
    }

    private static DateOnly ResolveDueDate(PayableRequest request, Supplier supplier) =>
        request.DueDate ?? ArApRules.ComputeDueDate(request.TransactionDate, supplier.PaymentTermsDays);

    // ---------- Pemetaan detail ----------

    private static async Task<PayableDetailDto?> MapDetailAsync(FinoraDbContext db, Guid id,
        CancellationToken ct)
    {
        var row = await db.Payables.AsNoTracking()
            .Include(x => x.Supplier)
            .Include(x => x.PayableAccount)
            .Include(x => x.CounterpartAccount)
            .Include(x => x.JournalEntry)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return null;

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

        var names = await CashBankPosting.LoadUserNamesAsync(db,
            [row.CreatedBy, row.PostedBy, row.ReversedBy], ct);
        var payments = await ArApShared.Project(db, ArApShared.ByPaymentDescending(
                db.PaymentAllocations.AsNoTracking().Where(x => x.PayableId == id)))
            .ToListAsync(ct);

        return new PayableDetailDto(
            row.Id, row.PayableNumber, row.SupplierId, row.Supplier!.SupplierCode, row.Supplier.Name,
            row.TransactionDate, row.DueDate, row.Description, row.ReferenceNumber, row.OriginalAmount,
            row.OutstandingAmount, row.Status, ArApRules.IsOverdue(row.Status, row.DueDate, Today),
            row.PayableAccountId, row.PayableAccount!.AccountCode, row.PayableAccount.AccountName,
            row.CounterpartAccountId, row.CounterpartAccount!.AccountCode, row.CounterpartAccount.AccountName,
            row.JournalEntryId, row.JournalEntry?.JournalNumber, reversalJournalId, reversalJournalNumber,
            CashBankPosting.NameOf(names, row.CreatedBy), row.CreatedAt,
            CashBankPosting.NameOf(names, row.PostedBy), row.PostedAt,
            CashBankPosting.NameOf(names, row.ReversedBy), row.ReversedAt,
            payments);
    }
}
