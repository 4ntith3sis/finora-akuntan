using System.Security.Claims;
using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Accounts Receivable (Phase 7 §6): piutang usaha manual Draft → Posted → Reversed.
/// Posting atomik membuat General Journal 2 baris (Debit akun piutang / Credit akun
/// lawan) tanpa hardcode akun. Tanpa PUT/DELETE — lifecycle mengikuti daftar endpoint
/// §11.3 (koreksi lewat reversal, §8.5 Phase 3). Create/post/reverse = AccountingWriter.
/// </summary>
public static class ReceivableEndpoints
{
    public static void MapReceivableEndpoints(this WebApplication app)
    {
        var receivables = app.MapGroup("/api/v1/receivables").RequireAuthorization("Authenticated");
        receivables.MapGet("", ListAsync);
        receivables.MapGet("/{id:guid}", GetAsync);
        receivables.MapGet("/{id:guid}/payments", PaymentsAsync);
        receivables.MapPost("", CreateAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        receivables.MapPost("/{id:guid}/post", PostAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        receivables.MapPost("/{id:guid}/reverse", ReverseAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static Guid? CurrentUserId(HttpContext context) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static IResult NotFoundResult() =>
        Results.NotFound(new ApiResponse<object>(false, "Receivable tidak ditemukan.", null));

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    // ---------- Daftar ----------

    private static async Task<IResult> ListAsync(FinoraDbContext db, string? search, Guid? customerId,
        SubledgerStatus? status, bool? overdue, DateOnly? startDate, DateOnly? endDate,
        int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var today = Today;

        IQueryable<Receivable> query = db.Receivables.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.ReceivableNumber.Contains(term) || x.Description.Contains(term) ||
                (x.ReferenceNumber != null && x.ReferenceNumber.Contains(term)) ||
                x.Customer!.Name.Contains(term));
        }
        if (customerId.HasValue) query = query.Where(x => x.CustomerId == customerId.Value);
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
            .OrderByDescending(x => x.TransactionDate).ThenByDescending(x => x.ReceivableNumber)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Include(x => x.Customer)
            .Include(x => x.ReceivableAccount)
            .Include(x => x.CounterpartAccount)
            .Include(x => x.JournalEntry)
            .AsSplitQuery()
            .ToListAsync(ct);

        var creatorNames = await CashBankPosting.LoadUserNamesAsync(db,
            rows.Select(x => (Guid?)x.CreatedBy).ToList(), ct);
        var items = rows.Select(x => new ReceivableListItemDto(
            x.Id, x.ReceivableNumber, x.CustomerId, x.Customer!.CustomerCode, x.Customer.Name,
            x.TransactionDate, x.DueDate, x.Description, x.ReferenceNumber, x.OriginalAmount,
            x.OutstandingAmount, x.Status, ArApRules.IsOverdue(x.Status, x.DueDate, today),
            x.ReceivableAccountId, x.ReceivableAccount!.AccountCode, x.ReceivableAccount.AccountName,
            x.CounterpartAccountId, x.CounterpartAccount!.AccountCode, x.CounterpartAccount.AccountName,
            x.JournalEntryId, x.JournalEntry?.JournalNumber,
            CashBankPosting.NameOf(creatorNames, x.CreatedBy), x.CreatedAt)).ToList();
        return Results.Ok(new ApiResponse<object>(true, "Daftar receivable.",
            new { items, total, page, pageSize }));
    }

    // ---------- Detail & riwayat pembayaran ----------

    private static async Task<IResult> GetAsync(Guid id, FinoraDbContext db, CancellationToken ct)
    {
        var dto = await MapDetailAsync(db, id, ct);
        return dto is null ? NotFoundResult()
            : Results.Ok(new ApiResponse<object>(true, "Detail receivable.", dto));
    }

    private static async Task<IResult> PaymentsAsync(Guid id, FinoraDbContext db, CancellationToken ct)
    {
        if (!await db.Receivables.AsNoTracking().AnyAsync(x => x.Id == id, ct)) return NotFoundResult();
        var payments = await ArApShared.Project(db, ArApShared.ByPaymentDescending(
                db.PaymentAllocations.AsNoTracking().Where(x => x.ReceivableId == id)))
            .ToListAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Riwayat pembayaran receivable.",
            new { items = payments, total = payments.Count }));
    }

    // ---------- Create (Draft) ----------

    private static async Task<IResult> CreateAsync(ReceivableRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var validation = await ValidateRequestAsync(db, request, ct);
        if (validation.Issue is not null) return Invalid(validation.Issue);
        var customer = validation.Customer;
        var receivableAccountId = validation.ReceivableAccountId;

        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var lastNumber = await CashBankPosting.AllocateTransactionNumberAsync(db,
            ArApRules.ReceivablePrefix, request.TransactionDate.Year, now, ct);
        var row = new Receivable
        {
            Id = Guid.NewGuid(),
            ReceivableNumber = ArApRules.FormatNumber(ArApRules.ReceivablePrefix,
                request.TransactionDate.Year, lastNumber),
            CustomerId = customer!.Id,
            TransactionDate = request.TransactionDate,
            DueDate = ResolveDueDate(request, customer),
            Description = request.Description.Trim(),
            ReferenceNumber = string.IsNullOrWhiteSpace(request.ReferenceNumber)
                ? null : request.ReferenceNumber.Trim(),
            OriginalAmount = request.Amount,
            // Draft memegang outstanding = original; TIDAK memengaruhi saldo karena seluruh
            // laporan/rekonsiliasi menyaring Draft (§6.4).
            OutstandingAmount = request.Amount,
            Status = SubledgerStatus.Draft,
            ReceivableAccountId = receivableAccountId!.Value,
            CounterpartAccountId = request.CounterpartAccountId,
            CreatedBy = userId
        };
        db.Receivables.Add(row);
        audit.Add(userId, "ReceivableCreated", "Receivable", row.Id.ToString(),
            $"Piutang {row.ReceivableNumber} dibuat sebagai Draft (Rp{row.OriginalAmount:N2}, " +
            $"pelanggan {customer!.CustomerCode}).", context);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ArApShared.IsReceivableNumberConflict(ex))
        {
            return Results.Conflict(new ApiResponse<object>(false,
                "Nomor receivable bentrok. Silakan coba lagi.", null));
        }
        var dto = await MapDetailAsync(db, row.Id, ct);
        return Results.Created($"/api/v1/receivables/{row.Id}",
            new ApiResponse<object>(true, "Receivable dibuat sebagai Draft.", dto));
    }

    // ---------- Posting atomik (transaksi + jurnal dalam satu transaksi database) ----------

    private static async Task<IResult> PostAsync(Guid id, FinoraDbContext db, AuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;

        // Baca & validasi penuh lebih dulu tanpa mengubah apa pun (pola Phase 3 §8.2).
        var row = await db.Receivables.AsNoTracking()
            .Include(x => x.Customer)
            .Include(x => x.ReceivableAccount)
            .Include(x => x.CounterpartAccount)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        if (row.Status != SubledgerStatus.Draft)
            return Results.Conflict(new ApiResponse<object>(false, "Hanya receivable Draft yang dapat diposting.", null));

        var amountIssue = ArApRules.ValidateAmount(row.OriginalAmount);
        if (amountIssue is not null) return Invalid(amountIssue);
        var arIssue = await ValidateArAccountAsync(db, row.ReceivableAccountId, ct);
        if (arIssue is not null) return Invalid(arIssue);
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
        // Jurnal pengakuan: Debit akun piutang / Credit akun lawan (§6.3) — akun dipilih
        // pengguna dari COA, tidak pernah di-hardcode.
        var journal = CashBankPosting.BuildPostedJournal(journalNumber, row.TransactionDate,
            $"[{row.ReceivableNumber}] {row.Description}", row.ReferenceNumber, row.OriginalAmount,
            row.ReceivableAccountId, row.CounterpartAccountId, period.Id, userId, now);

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

        // Klaim atomik Draft → Open (UpdatedAt = penjaga optimis; 0 baris = 409 anti double-post).
        var claimed = await db.Receivables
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
            var current = await db.Receivables.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (current is null) return NotFoundResult();
            return current.Status != SubledgerStatus.Draft
                ? Results.Conflict(new ApiResponse<object>(false, "Hanya receivable Draft yang dapat diposting.", null))
                : Results.Conflict(new ApiResponse<object>(false,
                    "Receivable telah berubah oleh pengguna lain. Muat ulang dan coba lagi.", null));
        }

        audit.Add(userId, "ReceivablePosted", "Receivable", id.ToString(),
            $"Piutang {row.ReceivableNumber} diposting melalui jurnal {journalNumber} " +
            $"(Rp{row.OriginalAmount:N2}).", context);
        audit.Add(userId, "JournalCreated", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} dibuat otomatis dari receivable {row.ReceivableNumber}.", context);
        audit.Add(userId, "JournalPosted", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} diposting otomatis dari receivable {row.ReceivableNumber} " +
            $"(total Rp{row.OriginalAmount:N2}).", context);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var dto = await MapDetailAsync(db, id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Receivable diposting.", dto));
    }

    // ---------- Reversal (koreksi transaksi Posted, §6.4) ----------

    private static async Task<IResult> ReverseAsync(Guid id, TransactionReverseRequest request,
        FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;

        var row = await db.Receivables.AsNoTracking()
            .Include(x => x.JournalEntry).ThenInclude(j => j!.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        if (row.Status == SubledgerStatus.Draft)
            return Results.Conflict(new ApiResponse<object>(false,
                "Hanya receivable Posted yang dapat di-reverse.", null));
        if (row.Status == SubledgerStatus.Reversed)
            return Results.Conflict(new ApiResponse<object>(false, "Receivable sudah pernah di-reverse.", null));
        // Reversal membatalkan pengakuan utuh — pembayaran yang sudah dialokasikan harus
        // dilepas lebih dulu agar subledger tetap identik dengan jurnal (§9.4).
        if (await db.PaymentAllocations.AnyAsync(x => x.ReceivableId == id, ct))
            return Results.Conflict(new ApiResponse<object>(false,
                "Receivable memiliki alokasi pembayaran. Lepas seluruh alokasi sebelum melakukan reversal.", null));
        var original = row.JournalEntry;
        if (original is null || original.Status != JournalStatus.Posted)
            return Results.Conflict(new ApiResponse<object>(false, "Jurnal receivable tidak berstatus Posted.", null));

        var reversalDate = request.ReversalDate ?? row.TransactionDate;
        var period = await CashBankPosting.FindPeriodAsync(db, reversalDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk tanggal reversal.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal tanggal reversal harus berstatus Open.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var claimedRow = await db.Receivables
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
                "Receivable tidak berstatus Open atau sudah berubah. Muat ulang dan coba lagi.", null));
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
                "Jurnal receivable tidak berstatus Posted atau sudah pernah di-reverse.", null));
        }

        try
        {
            var journalNumber = JournalRules.FormatNumber(reversalDate.Year,
                await CashBankPosting.AllocateJournalNumberAsync(db, reversalDate.Year, now, ct));
            var reversal = CashBankPosting.BuildReversalJournal(journalNumber, original, reversalDate,
                period.Id, userId, now);
            db.JournalEntries.Add(reversal);
            audit.Add(userId, "ReceivableReversed", "Receivable", id.ToString(),
                $"Piutang {row.ReceivableNumber} di-reverse melalui jurnal {journalNumber} " +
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
        return Results.Ok(new ApiResponse<object>(true, "Receivable di-reverse.", dto));
    }

    // ---------- Validasi create ----------

    private static async Task<(string? Issue, Customer? Customer, Guid? ReceivableAccountId)> ValidateRequestAsync(
        FinoraDbContext db, ReceivableRequest request, CancellationToken ct)
    {
        Customer? customer = null;
        Guid? receivableAccountId = null;
        if (request.TransactionDate == default) return ("Tanggal transaksi wajib diisi.", null, null);
        if (string.IsNullOrWhiteSpace(request.Description)) return ("Deskripsi transaksi wajib diisi.", null, null);
        if (request.Description.Trim().Length > 500) return ("Deskripsi transaksi maksimal 500 karakter.", null, null);
        if (request.ReferenceNumber is { Length: > 100 })
            return ("Nomor referensi maksimal 100 karakter.", null, null);
        var amountIssue = ArApRules.ValidateAmount(request.Amount);
        if (amountIssue is not null) return (amountIssue, null, null);

        customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.CustomerId, ct);
        if (customer is null) return ("Pelanggan tidak ditemukan.", null, null);
        if (!customer.IsActive)
            return ("Pelanggan nonaktif. Aktifkan kembali sebelum membuat transaksi baru.", null, null);

        // Akun piutang: pilihan transaksi → fallback pemetaan pelanggan (§4.1/§6.4).
        receivableAccountId = request.ReceivableAccountId ?? customer.ReceivableAccountId;
        if (receivableAccountId is not Guid accountId)
            return ("Akun piutang wajib dipilih (pada transaksi atau pada pelanggan).", null, null);
        var arIssue = await ValidateArAccountAsync(db, accountId, ct);
        if (arIssue is not null) return (arIssue, null, null);
        var counterpartIssue = await CashBankPosting.ValidateUsableAccountAsync(db,
            request.CounterpartAccountId, false, ct);
        if (counterpartIssue is not null) return (counterpartIssue, null, null);
        if (request.CounterpartAccountId == accountId)
            return ("Akun lawan harus berbeda dari akun piutang.", null, null);

        if (request.DueDate is DateOnly dueDate)
        {
            var dueIssue = ArApRules.ValidateDueDate(request.TransactionDate, dueDate);
            if (dueIssue is not null) return (dueIssue, null, null);
        }
        if (await CashBankPosting.FindPeriodAsync(db, request.TransactionDate, ct) is null)
            return ("Tidak ada periode fiskal untuk tanggal transaksi.", null, null);
        return (null, customer, receivableAccountId);
    }

    /// <summary>Akun piutang transaksi: ada, aktif, non-header, bertipe Aset (§6.4).</summary>
    private static async Task<string?> ValidateArAccountAsync(FinoraDbContext db, Guid accountId,
        CancellationToken ct) =>
        await CashBankPosting.ValidateUsableAccountAsync(db, accountId, true, ct);

    private static DateOnly ResolveDueDate(ReceivableRequest request, Customer customer) =>
        request.DueDate ?? ArApRules.ComputeDueDate(request.TransactionDate, customer.PaymentTermsDays);

    // ---------- Pemetaan detail ----------

    private static async Task<ReceivableDetailDto?> MapDetailAsync(FinoraDbContext db, Guid id,
        CancellationToken ct)
    {
        var row = await db.Receivables.AsNoTracking()
            .Include(x => x.Customer)
            .Include(x => x.ReceivableAccount)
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
                db.PaymentAllocations.AsNoTracking().Where(x => x.ReceivableId == id)))
            .ToListAsync(ct);

        return new ReceivableDetailDto(
            row.Id, row.ReceivableNumber, row.CustomerId, row.Customer!.CustomerCode, row.Customer.Name,
            row.TransactionDate, row.DueDate, row.Description, row.ReferenceNumber, row.OriginalAmount,
            row.OutstandingAmount, row.Status, ArApRules.IsOverdue(row.Status, row.DueDate, Today),
            row.ReceivableAccountId, row.ReceivableAccount!.AccountCode, row.ReceivableAccount.AccountName,
            row.CounterpartAccountId, row.CounterpartAccount!.AccountCode, row.CounterpartAccount.AccountName,
            row.JournalEntryId, row.JournalEntry?.JournalNumber, reversalJournalId, reversalJournalNumber,
            CashBankPosting.NameOf(names, row.CreatedBy), row.CreatedAt,
            CashBankPosting.NameOf(names, row.PostedBy), row.PostedAt,
            CashBankPosting.NameOf(names, row.ReversedBy), row.ReversedAt,
            payments);
    }
}
