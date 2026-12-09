using System.Security.Claims;
using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Payment Allocation (Phase 7 §8): penghubung subledger antara transaksi kas/bank
/// Posted, pihak, dan receivable/payable. TIDAK PERNAH membuat jurnal (§8.5) — jurnal
/// sudah dimiliki pembayaran. Seluruh validasi &amp; pembaruan outstanding berjalan di
/// dalam satu transaksi DB dengan kunci advisory (pembayaran → subjek) sehingga aman
/// terhadap permintaan bersamaan. Mutation = AccountingWriter + CSRF.
/// </summary>
public static class PaymentAllocationEndpoints
{
    public static void MapPaymentAllocationEndpoints(this WebApplication app)
    {
        var allocations = app.MapGroup("/api/v1/payment-allocations").RequireAuthorization("Authenticated");
        allocations.MapGet("", ListAsync);
        allocations.MapPost("", CreateAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        allocations.MapDelete("/{id:guid}", DeleteAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static Guid? CurrentUserId(HttpContext context) =>
        Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static IResult Conflict(string message) =>
        Results.Conflict(new ApiResponse<object>(false, message, null));

    // ---------- Daftar alokasi ----------

    private static async Task<IResult> ListAsync(FinoraDbContext db, PaymentKind? paymentKind,
        Guid? receivableId, Guid? payableId, Guid? customerId, Guid? supplierId,
        int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        IQueryable<PaymentAllocation> query = db.PaymentAllocations.AsNoTracking();
        if (paymentKind.HasValue) query = query.Where(x => x.PaymentKind == paymentKind.Value);
        if (receivableId.HasValue) query = query.Where(x => x.ReceivableId == receivableId.Value);
        if (payableId.HasValue) query = query.Where(x => x.PayableId == payableId.Value);
        if (customerId.HasValue) query = query.Where(x => x.CustomerId == customerId.Value);
        if (supplierId.HasValue) query = query.Where(x => x.SupplierId == supplierId.Value);

        var total = await query.CountAsync(ct);
        var items = await ArApShared.Project(db,
                query.OrderByDescending(x => x.AllocationDate).ThenByDescending(x => x.Id))
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Daftar alokasi pembayaran.",
            new { items, total, page, pageSize }));
    }

    // ---------- Buat alokasi (atomik + serialisasi bersamaan) ----------

    private static async Task<IResult> CreateAsync(PaymentAllocationRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        // Tepat satu subjek + pihak yang konsisten (§8.3 pengguna memilih pihak & subjek).
        var isReceivable = request.ReceivableId is not null;
        if (isReceivable == (request.PayableId is not null))
            return Invalid("Pilih tepat satu receivable atau payable sebagai subjek alokasi.");
        if (isReceivable && (request.CustomerId is null || request.SupplierId is not null))
            return Invalid("Customer wajib diisi dan supplier harus kosong untuk alokasi receivable.");
        if (!isReceivable && (request.SupplierId is null || request.CustomerId is not null))
            return Invalid("Supplier wajib diisi dan customer harus kosong untuk alokasi payable.");
        var subjectId = isReceivable ? request.ReceivableId!.Value : request.PayableId!.Value;
        var partyId = isReceivable ? request.CustomerId!.Value : request.SupplierId!.Value;

        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Kunci advisory dengan urutan tetap pembayaran → subjek (bebas deadlock, §8.4).
        await ArApShared.AcquireAllocationLocksAsync(db, request.PaymentKind, request.PaymentId,
            isReceivable, subjectId, ct);

        // ---- beban pembayaran ----
        string paymentNumber;
        DateOnly paymentDate;
        decimal paymentAmount;
        JournalStatus paymentStatus;
        Guid? counterpartAccountId;
        if (request.PaymentKind == PaymentKind.Cash)
        {
            var payment = await db.CashTransactions.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == request.PaymentId, ct);
            if (payment is null) return NotFoundPayment();
            paymentNumber = payment.TransactionNumber;
            paymentDate = payment.TransactionDate;
            paymentAmount = payment.Amount;
            paymentStatus = payment.Status;
            counterpartAccountId = payment.CounterpartAccountId;
            var expected = isReceivable ? CashTransactionType.Receipt : CashTransactionType.Payment;
            if (payment.Type != expected) return InvalidDirection(isReceivable);
        }
        else
        {
            var payment = await db.BankTransactions.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == request.PaymentId, ct);
            if (payment is null) return NotFoundPayment();
            paymentNumber = payment.TransactionNumber;
            paymentDate = payment.TransactionDate;
            paymentAmount = payment.Amount;
            paymentStatus = payment.Status;
            counterpartAccountId = payment.CounterpartAccountId;
            var expected = isReceivable ? BankTransactionType.Receipt : BankTransactionType.Payment;
            if (payment.Type != expected) return InvalidDirection(isReceivable);
        }
        if (paymentStatus != JournalStatus.Posted)
            return Conflict("Pembayaran harus berstatus Posted untuk dialokasikan.");

        // ---- beban subjek ----
        decimal outstanding;
        decimal originalAmount;
        SubledgerStatus status;
        Guid receivableAccountId;
        string partyCode;
        string subjectNumber;
        if (isReceivable)
        {
            var receivable = await db.Receivables.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == request.ReceivableId, ct);
            if (receivable is null) return NotFoundSubject("Receivable tidak ditemukan.");
            if (receivable.CustomerId != partyId)
                return Invalid("Customer pada pembayaran harus sesuai dengan customer receivable.");
            outstanding = receivable.OutstandingAmount;
            originalAmount = receivable.OriginalAmount;
            status = receivable.Status;
            receivableAccountId = receivable.ReceivableAccountId;
            subjectNumber = receivable.ReceivableNumber;
            partyCode = await db.Customers.AsNoTracking().Where(x => x.Id == partyId)
                .Select(x => x.CustomerCode).FirstAsync(ct);
            var statusIssue = SubjectStatusIssue(status, "Receivable");
            if (statusIssue is not null) return Conflict(statusIssue);
            if (counterpartAccountId != receivableAccountId)
                return Invalid("Akun lawan pembayaran harus sama dengan akun piutang receivable yang dialokasikan.");
        }
        else
        {
            var payable = await db.Payables.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == request.PayableId, ct);
            if (payable is null) return NotFoundSubject("Payable tidak ditemukan.");
            if (payable.SupplierId != partyId)
                return Invalid("Supplier pada pembayaran harus sesuai dengan supplier payable.");
            outstanding = payable.OutstandingAmount;
            originalAmount = payable.OriginalAmount;
            status = payable.Status;
            receivableAccountId = payable.PayableAccountId;
            subjectNumber = payable.PayableNumber;
            partyCode = await db.Suppliers.AsNoTracking().Where(x => x.Id == partyId)
                .Select(x => x.SupplierCode).FirstAsync(ct);
            var statusIssue = SubjectStatusIssue(status, "Payable");
            if (statusIssue is not null) return Conflict(statusIssue);
            if (counterpartAccountId != receivableAccountId)
                return Invalid("Akun lawan pembayaran harus sama dengan akun utang payable yang dialokasikan.");
        }

        // ---- nominal tersedia (Σ alokasi pembayaran ini, di bawah kunci yang sama) ----
        var allocated = await db.PaymentAllocations.AsNoTracking()
            .Where(x => request.PaymentKind == PaymentKind.Cash
                ? x.CashTransactionId == request.PaymentId
                : x.BankTransactionId == request.PaymentId)
            .SumAsync(x => (decimal?)x.Amount, ct) ?? 0m;
        var available = paymentAmount - allocated;
        var allocationIssue = ArApRules.ValidateAllocation(request.Amount, available, outstanding);
        if (allocationIssue is not null) return Invalid(allocationIssue);

        // Pasangan (pembayaran, subjek) unik — ditolak juga oleh unique index saat balapan.
        if (await db.PaymentAllocations.AsNoTracking().AnyAsync(x =>
                (request.PaymentKind == PaymentKind.Cash
                    ? x.CashTransactionId == request.PaymentId
                    : x.BankTransactionId == request.PaymentId) &&
                (isReceivable ? x.ReceivableId == request.ReceivableId : x.PayableId == request.PayableId), ct))
            return Conflict("Pembayaran sudah dialokasikan untuk transaksi ini. Ubah atau lepas alokasi yang ada.");

        var allocation = new PaymentAllocation
        {
            Id = Guid.NewGuid(),
            PaymentKind = request.PaymentKind,
            CashTransactionId = request.PaymentKind == PaymentKind.Cash ? request.PaymentId : null,
            BankTransactionId = request.PaymentKind == PaymentKind.Bank ? request.PaymentId : null,
            CustomerId = isReceivable ? partyId : null,
            SupplierId = isReceivable ? null : partyId,
            ReceivableId = isReceivable ? request.ReceivableId : null,
            PayableId = isReceivable ? null : request.PayableId,
            Amount = request.Amount,
            AllocationDate = paymentDate,
            CreatedBy = userId
        };
        db.PaymentAllocations.Add(allocation);
        audit.Add(userId, "PaymentAllocated", "PaymentAllocation", allocation.Id.ToString(),
            $"Pembayaran {paymentNumber} dialokasikan ke {subjectNumber} sebesar Rp{request.Amount:N2} " +
            $"({(isReceivable ? "pelanggan" : "pemasok")} {partyCode}).", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ArApShared.IsAllocationConflict(ex))
        {
            await transaction.RollbackAsync(ct);
            return Conflict("Pembayaran sudah dialokasikan untuk transaksi ini. Ubah atau lepas alokasi yang ada.");
        }

        // ---- kurangi outstanding + transisi status secara atomik ----
        var claimed = isReceivable
            ? await db.Receivables
                .Where(x => x.Id == request.ReceivableId &&
                    (x.Status == SubledgerStatus.Open || x.Status == SubledgerStatus.PartiallyPaid))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, x => x.OutstandingAmount - request.Amount <= 0m
                        ? SubledgerStatus.Paid : SubledgerStatus.PartiallyPaid)
                    .SetProperty(x => x.OutstandingAmount, x => x.OutstandingAmount - request.Amount)
                    .SetProperty(x => x.UpdatedAt, now), ct)
            : await db.Payables
                .Where(x => x.Id == request.PayableId &&
                    (x.Status == SubledgerStatus.Open || x.Status == SubledgerStatus.PartiallyPaid))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, x => x.OutstandingAmount - request.Amount <= 0m
                        ? SubledgerStatus.Paid : SubledgerStatus.PartiallyPaid)
                    .SetProperty(x => x.OutstandingAmount, x => x.OutstandingAmount - request.Amount)
                    .SetProperty(x => x.UpdatedAt, now), ct);
        if (claimed == 0)
        {
            // Rollback menghapus INSERT alokasi & audit di atas — tidak ada jejak setengah jadi.
            await transaction.RollbackAsync(ct);
            return Conflict($"{(isReceivable ? "Receivable" : "Payable")} telah berubah oleh pengguna lain. " +
                "Muat ulang dan coba lagi.");
        }

        await transaction.CommitAsync(ct);
        var dto = await ArApShared.Project(db, db.PaymentAllocations.AsNoTracking()
                .Where(x => x.Id == allocation.Id))
            .FirstAsync(ct);
        return Results.Created($"/api/v1/payment-allocations/{allocation.Id}",
            new ApiResponse<object>(true, "Alokasi pembayaran dibuat.", new
            {
                allocation = dto,
                outstanding = outstanding - request.Amount,
                status = ArApRules.StatusAfterAllocation(originalAmount, outstanding - request.Amount)
            }));
    }

    // ---------- Lepas alokasi (memulihkan outstanding) ----------

    private static async Task<IResult> DeleteAsync(Guid id, FinoraDbContext db, AuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        var userId = CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        var probe = await db.PaymentAllocations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (probe is null) return NotFoundAllocation();
        var isReceivable = probe.ReceivableId is not null;
        var paymentId = (probe.CashTransactionId ?? probe.BankTransactionId)!.Value;
        var subjectId = (probe.ReceivableId ?? probe.PayableId)!.Value;

        // Urutan kunci sama dengan pembuatan — serialisasi per pembayaran & subjek.
        await ArApShared.AcquireAllocationLocksAsync(db, probe.PaymentKind, paymentId, isReceivable,
            subjectId, ct);

        // Baca ulang di bawah kunci: alokasi bisa saja baru saja dilepas permintaan lain.
        var allocation = await db.PaymentAllocations.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (allocation is null)
        {
            await transaction.RollbackAsync(ct);
            return NotFoundAllocation();
        }

        if (isReceivable)
        {
            var receivable = await db.Receivables.FirstAsync(x => x.Id == allocation.ReceivableId, ct);
            var restored = Math.Min(receivable.OutstandingAmount + allocation.Amount,
                receivable.OriginalAmount);
            receivable.OutstandingAmount = restored;
            receivable.Status = ArApRules.StatusAfterAllocation(receivable.OriginalAmount, restored);
        }
        else
        {
            var payable = await db.Payables.FirstAsync(x => x.Id == allocation.PayableId, ct);
            var restored = Math.Min(payable.OutstandingAmount + allocation.Amount, payable.OriginalAmount);
            payable.OutstandingAmount = restored;
            payable.Status = ArApRules.StatusAfterAllocation(payable.OriginalAmount, restored);
        }
        db.PaymentAllocations.Remove(allocation);

        var paymentNumber = allocation.PaymentKind == PaymentKind.Cash
            ? await db.CashTransactions.AsNoTracking().Where(x => x.Id == paymentId)
                .Select(x => x.TransactionNumber).FirstAsync(ct)
            : await db.BankTransactions.AsNoTracking().Where(x => x.Id == paymentId)
                .Select(x => x.TransactionNumber).FirstAsync(ct);
        var subjectNumber = isReceivable
            ? await db.Receivables.AsNoTracking().Where(x => x.Id == subjectId)
                .Select(x => x.ReceivableNumber).FirstAsync(ct)
            : await db.Payables.AsNoTracking().Where(x => x.Id == subjectId)
                .Select(x => x.PayableNumber).FirstAsync(ct);
        audit.Add(userId, "PaymentUnallocated", "PaymentAllocation", id.ToString(),
            $"Alokasi Rp{allocation.Amount:N2} dari pembayaran {paymentNumber} ke {subjectNumber} dilepas.",
            context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(ct);
            return Conflict("Alokasi telah berubah oleh pengguna lain. Muat ulang dan coba lagi.");
        }
        await transaction.CommitAsync(ct);
        return Results.Ok(new ApiResponse<object>(true, "Alokasi pembayaran dilepas.", new { id }));
    }

    // ---------- Pesan ----------

    private static IResult NotFoundPayment() =>
        Results.NotFound(new ApiResponse<object>(false, "Transaksi pembayaran tidak ditemukan.", null));

    private static IResult NotFoundSubject(string message) =>
        Results.NotFound(new ApiResponse<object>(false, message, null));

    private static IResult NotFoundAllocation() =>
        Results.NotFound(new ApiResponse<object>(false, "Alokasi pembayaran tidak ditemukan.", null));

    private static IResult InvalidDirection(bool isReceivable) => Invalid(isReceivable
        ? "Arah transaksi pembayaran tidak sesuai: piutang memerlukan transaksi penerimaan (Receipt)."
        : "Arah transaksi pembayaran tidak sesuai: utang memerlukan transaksi pengeluaran (Payment).");

    private static string? SubjectStatusIssue(SubledgerStatus status, string label) => status switch
    {
        SubledgerStatus.Draft => $"{label} masih Draft dan belum dapat dialokasikan. Post terlebih dahulu.",
        SubledgerStatus.Paid => $"{label} sudah lunas dan tidak dapat dialokasikan.",
        SubledgerStatus.Reversed => $"{label} telah di-reverse dan tidak dapat dialokasikan.",
        _ => null
    };
}
