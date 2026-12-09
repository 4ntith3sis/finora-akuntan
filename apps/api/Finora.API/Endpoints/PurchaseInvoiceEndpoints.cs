using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Faktur pembelian (Phase 8 §6): Draft → Posted → Reversed. Posting atomik membuat tepat
/// satu Payable dan satu jurnal multi-baris (Debit beban/aset per baris / Credit utang).
/// SupplierInvoiceReference unik per pemasok bila diisi untuk mencegah pencatatan ganda.
/// </summary>
public static class PurchaseInvoiceEndpoints
{
    public static void MapPurchaseInvoiceEndpoints(this WebApplication app)
    {
        var invoices = app.MapGroup("/api/v1/purchases/invoices").RequireAuthorization("Authenticated");
        invoices.MapGet("", ListAsync);
        invoices.MapGet("/{id:guid}", GetAsync);
        invoices.MapPost("", CreateAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        invoices.MapPut("/{id:guid}", UpdateAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        invoices.MapPost("/{id:guid}/post", PostAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
        invoices.MapPost("/{id:guid}/reverse", ReverseAsync)
            .RequireAuthorization("AccountingWriter").AddEndpointFilter<CsrfEndpointFilter>();
    }

    private static IResult Invalid(string message) =>
        Results.BadRequest(new ApiResponse<object>(false, message, null));

    private static IResult NotFoundResult() =>
        Results.NotFound(new ApiResponse<object>(false, "Faktur pembelian tidak ditemukan.", null));

    private static IResult Conflict(string message) =>
        Results.Conflict(new ApiResponse<object>(false, message, null));

    // ---------- Daftar ----------

    private static async Task<IResult> ListAsync(FinoraDbContext db, string? search, Guid? supplierId,
        InvoiceStatus? status, InvoicePaymentStatus? paymentStatus, DateOnly? startDate, DateOnly? endDate,
        int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var today = InvoiceShared.Today;

        IQueryable<PurchaseInvoice> query = db.PurchaseInvoices.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.InvoiceNumber.Contains(term) || x.Description.Contains(term) ||
                (x.ReferenceNumber != null && x.ReferenceNumber.Contains(term)) ||
                (x.SupplierInvoiceReference != null && x.SupplierInvoiceReference.Contains(term)) ||
                x.Supplier!.Name.Contains(term) || x.Supplier.SupplierCode.Contains(term));
        }
        if (supplierId.HasValue) query = query.Where(x => x.SupplierId == supplierId.Value);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        if (paymentStatus.HasValue)
        {
            query = paymentStatus.Value switch
            {
                InvoicePaymentStatus.Unpaid => query.Where(x => x.Status != InvoiceStatus.Posted ||
                    x.Payable == null || x.Payable.Status == SubledgerStatus.Open),
                InvoicePaymentStatus.PartiallyPaid => query.Where(x => x.Status == InvoiceStatus.Posted &&
                    x.Payable != null && x.Payable.Status == SubledgerStatus.PartiallyPaid),
                InvoicePaymentStatus.Paid => query.Where(x => x.Status == InvoiceStatus.Posted &&
                    x.Payable != null && x.Payable.Status == SubledgerStatus.Paid),
                _ => query
            };
        }
        if (startDate.HasValue) query = query.Where(x => x.InvoiceDate >= startDate.Value);
        if (endDate.HasValue) query = query.Where(x => x.InvoiceDate <= endDate.Value);

        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(x => x.InvoiceDate).ThenByDescending(x => x.InvoiceNumber)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Include(x => x.Supplier)
            .Include(x => x.PayableAccount)
            .Include(x => x.Payable)
            .Include(x => x.JournalEntry)
            .AsSplitQuery()
            .ToListAsync(ct);
        var names = await CashBankPosting.LoadUserNamesAsync(db,
            rows.Select(x => (Guid?)x.CreatedBy).ToList(), ct);
        var items = rows.Select(row =>
        {
            var subledgerStatus = row.Payable?.Status;
            return new PurchaseInvoiceListItemDto(
                row.Id, row.InvoiceNumber, row.SupplierId, row.Supplier!.SupplierCode, row.Supplier.Name,
                row.SupplierInvoiceReference, row.InvoiceDate, row.DueDate, row.Description,
                row.ReferenceNumber, row.Subtotal, row.DiscountAmount, row.TotalAmount, row.Status,
                InvoiceShared.PaymentStatus(row.Status, subledgerStatus),
                InvoiceShared.Outstanding(row.Payable?.OutstandingAmount),
                row.PayableAccountId, row.PayableAccount!.AccountCode, row.PayableAccount.AccountName,
                row.PayableId, row.Payable?.PayableNumber, subledgerStatus,
                InvoiceShared.IsOverdue(subledgerStatus, row.DueDate, today),
                row.JournalEntryId, row.JournalEntry?.JournalNumber,
                CashBankPosting.NameOf(names, row.CreatedBy), row.CreatedAt);
        }).ToList();

        return Results.Ok(new ApiResponse<object>(true, "Daftar faktur pembelian.",
            new { items, total, page, pageSize }));
    }

    private static async Task<IResult> GetAsync(Guid id, FinoraDbContext db, CancellationToken ct)
    {
        var dto = await MapDetailAsync(db, id, ct);
        return dto is null ? NotFoundResult()
            : Results.Ok(new ApiResponse<object>(true, "Detail faktur pembelian.", dto));
    }

    // ---------- Create & update Draft ----------

    private static async Task<IResult> CreateAsync(PurchaseInvoiceRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var validation = await ValidateRequestAsync(db, request, ct);
        if (validation.Issue is not null) return Invalid(validation.Issue);
        var supplierReference = InvoiceShared.NormalizeOptional(request.SupplierInvoiceReference, 100);
        if (supplierReference is not null && await db.PurchaseInvoices.AsNoTracking().AnyAsync(x =>
                x.SupplierId == validation.Supplier!.Id && x.SupplierInvoiceReference == supplierReference, ct))
            return Conflict("Nomor faktur pemasok tersebut sudah tercatat untuk pemasok ini.");

        var userId = InvoiceShared.CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var sequence = await CashBankPosting.AllocateTransactionNumberAsync(db, InvoiceRules.PurchasePrefix,
            request.InvoiceDate.Year, now, ct);
        var invoice = new PurchaseInvoice
        {
            Id = Guid.NewGuid(),
            InvoiceNumber = InvoiceRules.FormatNumber(InvoiceRules.PurchasePrefix, request.InvoiceDate.Year, sequence),
            SupplierId = validation.Supplier!.Id,
            SupplierInvoiceReference = supplierReference,
            InvoiceDate = request.InvoiceDate,
            DueDate = validation.DueDate,
            Description = request.Description.Trim(),
            ReferenceNumber = InvoiceShared.NormalizeOptional(request.ReferenceNumber, 100),
            Subtotal = validation.Subtotal,
            DiscountAmount = validation.DiscountAmount,
            TotalAmount = validation.TotalAmount,
            Status = InvoiceStatus.Draft,
            PayableAccountId = validation.PayableAccountId,
            CreatedBy = userId,
            Lines = validation.Lines
        };
        db.PurchaseInvoices.Add(invoice);
        audit.Add(userId, "PurchaseInvoiceCreated", "PurchaseInvoice", invoice.Id.ToString(),
            $"Faktur pembelian {invoice.InvoiceNumber} dibuat sebagai Draft " +
            $"({InvoiceShared.FormatMoney(invoice.TotalAmount)}, pemasok {validation.Supplier.SupplierCode}).",
            context);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (InvoiceShared.IsPurchaseInvoiceNumberConflict(ex))
        {
            return Conflict("Nomor faktur pembelian bentrok. Silakan coba lagi.");
        }
        catch (DbUpdateException ex) when (InvoiceShared.IsPurchaseSupplierReferenceConflict(ex))
        {
            return Conflict("Nomor faktur pemasok tersebut sudah tercatat untuk pemasok ini.");
        }
        var dto = await MapDetailAsync(db, invoice.Id, ct);
        return Results.Created($"/api/v1/purchases/invoices/{invoice.Id}",
            new ApiResponse<object>(true, "Faktur pembelian dibuat sebagai Draft.", dto));
    }

    private static async Task<IResult> UpdateAsync(Guid id, PurchaseInvoiceRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var row = await db.PurchaseInvoices.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        if (row.Status != InvoiceStatus.Draft)
            return Conflict("Hanya faktur pembelian Draft yang dapat diubah.");

        var validation = await ValidateRequestAsync(db, request, ct);
        if (validation.Issue is not null) return Invalid(validation.Issue);
        var supplierReference = InvoiceShared.NormalizeOptional(request.SupplierInvoiceReference, 100);
        if (supplierReference is not null && await db.PurchaseInvoices.AsNoTracking().AnyAsync(x =>
                x.Id != id && x.SupplierId == validation.Supplier!.Id &&
                x.SupplierInvoiceReference == supplierReference, ct))
            return Conflict("Nomor faktur pemasok tersebut sudah tercatat untuk pemasok ini.");

        var userId = InvoiceShared.CurrentUserId(context);
        row.SupplierId = validation.Supplier!.Id;
        row.SupplierInvoiceReference = supplierReference;
        row.InvoiceDate = request.InvoiceDate;
        row.DueDate = validation.DueDate;
        row.Description = request.Description.Trim();
        row.ReferenceNumber = InvoiceShared.NormalizeOptional(request.ReferenceNumber, 100);
        row.Subtotal = validation.Subtotal;
        row.DiscountAmount = validation.DiscountAmount;
        row.TotalAmount = validation.TotalAmount;
        row.PayableAccountId = validation.PayableAccountId;

        db.PurchaseInvoiceLines.RemoveRange(row.Lines);
        row.Lines.Clear();
        foreach (var line in validation.Lines)
        {
            line.PurchaseInvoiceId = row.Id;
            // Tambahkan lewat DbSet agar EF menandai baris baru sebagai Added. Menambahkan ke
            // navigasi koleksi setelah RemoveRange dapat membuat EF salah mendeteksi baris
            // baru sebagai Modified (UPDATE ke Id yang belum ada).
            db.PurchaseInvoiceLines.Add(line);
        }

        audit.Add(userId, "PurchaseInvoiceUpdated", "PurchaseInvoice", row.Id.ToString(),
            $"Faktur pembelian {row.InvoiceNumber} diperbarui sebagai Draft " +
            $"({InvoiceShared.FormatMoney(row.TotalAmount)}).", context);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (InvoiceShared.IsPurchaseSupplierReferenceConflict(ex))
        {
            return Conflict("Nomor faktur pemasok tersebut sudah tercatat untuk pemasok ini.");
        }
        var dto = await MapDetailAsync(db, id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Faktur pembelian diperbarui.", dto));
    }

    // ---------- Posting atomik ----------

    private static async Task<IResult> PostAsync(Guid id, FinoraDbContext db, AuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        var row = await db.PurchaseInvoices.AsNoTracking()
            .Include(x => x.Supplier)
            .Include(x => x.PayableAccount)
            .Include(x => x.Lines).ThenInclude(x => x.Account)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        if (row.Status != InvoiceStatus.Draft) return Conflict("Hanya faktur pembelian Draft yang dapat diposting.");

        var postIssue = await ValidateStoredInvoiceAsync(db, row, ct);
        if (postIssue is not null) return Invalid(postIssue);
        var period = await CashBankPosting.FindPeriodAsync(db, row.InvoiceDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk tanggal faktur.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal tanggal faktur harus berstatus Open untuk posting.");

        var orderedLines = row.Lines.OrderBy(x => x.LineNumber).ToList();
        var lineTotals = orderedLines.Select(x => x.LineTotal).ToList();
        var netAmounts = InvoiceRules.AllocateNetAmounts(lineTotals, row.DiscountAmount);
        var expenseAmounts = orderedLines
            .Select((line, index) => (line.AccountId, Net: netAmounts[index]))
            .GroupBy(x => x.AccountId)
            .Select(group => (AccountId: group.Key, Net: group.Sum(x => x.Net)))
            .Where(x => x.Net > 0m)
            .ToList();
        if (expenseAmounts.Count == 0)
            return Invalid("Tidak ada nilai beban/aset yang dapat diposting.");

        var userId = InvoiceShared.CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var journalNumber = JournalRules.FormatNumber(row.InvoiceDate.Year,
            await CashBankPosting.AllocateJournalNumberAsync(db, row.InvoiceDate.Year, now, ct));
        var journalLines = expenseAmounts
            .Select(x => (x.AccountId, Debit: x.Net, Credit: 0m, (string?)"Beban/aset"))
            .ToList();
        journalLines.Add((row.PayableAccountId, 0m, row.TotalAmount, "Utang usaha"));
        var journal = CashBankPosting.BuildPostedJournal(journalNumber, row.InvoiceDate,
            $"[{row.InvoiceNumber}] {row.Description}", row.InvoiceNumber, period.Id, userId, now, journalLines);

        var payableSequence = await CashBankPosting.AllocateTransactionNumberAsync(db,
            ArApRules.PayablePrefix, row.InvoiceDate.Year, now, ct);
        var payable = new Payable
        {
            Id = Guid.NewGuid(),
            PayableNumber = ArApRules.FormatNumber(ArApRules.PayablePrefix, row.InvoiceDate.Year, payableSequence),
            SupplierId = row.SupplierId,
            TransactionDate = row.InvoiceDate,
            DueDate = row.DueDate,
            Description = InvoiceShared.NormalizeOptional($"[{row.InvoiceNumber}] {row.Description}", 500)!,
            ReferenceNumber = row.InvoiceNumber,
            OriginalAmount = row.TotalAmount,
            OutstandingAmount = row.TotalAmount,
            Status = SubledgerStatus.Open,
            PayableAccountId = row.PayableAccountId,
            CounterpartAccountId = orderedLines[0].AccountId,
            JournalEntryId = journal.Id,
            CreatedBy = userId,
            PostedBy = userId,
            PostedAt = now
        };

        db.JournalEntries.Add(journal);
        db.Payables.Add(payable);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (CashBankPosting.IsJournalNumberConflict(ex))
        {
            await transaction.RollbackAsync(ct);
            return Conflict("Nomor jurnal bentrok. Silakan coba lagi.");
        }
        catch (DbUpdateException ex) when (ArApShared.IsPayableNumberConflict(ex))
        {
            await transaction.RollbackAsync(ct);
            return Conflict("Nomor payable bentrok. Silakan coba lagi.");
        }

        var claimed = await db.PurchaseInvoices
            .Where(x => x.Id == id && x.Status == InvoiceStatus.Draft && x.UpdatedAt == row.UpdatedAt)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, InvoiceStatus.Posted)
                .SetProperty(x => x.PayableId, (Guid?)payable.Id)
                .SetProperty(x => x.JournalEntryId, (Guid?)journal.Id)
                .SetProperty(x => x.PostedBy, userId)
                .SetProperty(x => x.PostedAt, now)
                .SetProperty(x => x.UpdatedAt, now), ct);
        if (claimed == 0)
        {
            await transaction.RollbackAsync(ct);
            var current = await db.PurchaseInvoices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (current is null) return NotFoundResult();
            return current.Status != InvoiceStatus.Draft
                ? Conflict("Hanya faktur pembelian Draft yang dapat diposting.")
                : Conflict("Faktur pembelian telah berubah oleh pengguna lain. Muat ulang dan coba lagi.");
        }

        audit.Add(userId, "PurchaseInvoicePosted", "PurchaseInvoice", id.ToString(),
            $"Faktur pembelian {row.InvoiceNumber} diposting melalui jurnal {journalNumber} " +
            $"dan payable {payable.PayableNumber} ({InvoiceShared.FormatMoney(row.TotalAmount)}).", context);
        audit.Add(userId, "PayableCreated", "Payable", payable.Id.ToString(),
            $"Utang {payable.PayableNumber} dibuat dari faktur pembelian {row.InvoiceNumber}.", context);
        audit.Add(userId, "PayablePosted", "Payable", payable.Id.ToString(),
            $"Utang {payable.PayableNumber} diposting melalui jurnal {journalNumber} " +
            $"({InvoiceShared.FormatMoney(row.TotalAmount)}).", context);
        audit.Add(userId, "JournalCreated", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} dibuat otomatis dari faktur pembelian {row.InvoiceNumber}.", context);
        audit.Add(userId, "JournalPosted", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} diposting otomatis dari faktur pembelian {row.InvoiceNumber} " +
            $"({InvoiceShared.FormatMoney(row.TotalAmount)}).", context);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        var dto = await MapDetailAsync(db, id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Faktur pembelian diposting.", dto));
    }

    // ---------- Reversal ----------

    private static async Task<IResult> ReverseAsync(Guid id, TransactionReverseRequest request,
        FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var row = await db.PurchaseInvoices.AsNoTracking()
            .Include(x => x.Payable).ThenInclude(x => x!.JournalEntry).ThenInclude(x => x!.Lines)
            .Include(x => x.JournalEntry).ThenInclude(x => x!.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        if (row.Status == InvoiceStatus.Draft)
            return Conflict("Hanya faktur pembelian Posted yang dapat di-reverse.");
        if (row.Status == InvoiceStatus.Reversed)
            return Conflict("Faktur pembelian sudah pernah di-reverse.");
        if (await db.FixedAssets.AnyAsync(x => x.PurchaseInvoiceId == id &&
                x.Status != FixedAssetStatus.Draft && x.Status != FixedAssetStatus.Reversed, ct))
            return Conflict("Faktur pembelian sudah dikapitalisasi menjadi aset tetap. " +
                "Reversal faktur tidak diizinkan agar jurnal aset dan pembelian tetap konsisten.");
        var payable = row.Payable;
        if (payable is null) return Conflict("Faktur pembelian tidak memiliki payable.");
        if (await db.PaymentAllocations.AnyAsync(x => x.PayableId == payable.Id, ct))
            return Conflict("Faktur pembelian memiliki alokasi pembayaran. Lepas seluruh alokasi sebelum melakukan reversal.");
        if (payable.Status != SubledgerStatus.Open)
            return Conflict("Payable faktur tidak berstatus Open atau sudah berubah. Muat ulang dan coba lagi.");
        var original = row.JournalEntry;
        if (original is null || original.Status != JournalStatus.Posted)
            return Conflict("Jurnal faktur pembelian tidak berstatus Posted.");

        var reversalDate = request.ReversalDate ?? row.InvoiceDate;
        var period = await CashBankPosting.FindPeriodAsync(db, reversalDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk tanggal reversal.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal tanggal reversal harus berstatus Open.");

        var userId = InvoiceShared.CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var journalNumber = JournalRules.FormatNumber(reversalDate.Year,
                await CashBankPosting.AllocateJournalNumberAsync(db, reversalDate.Year, now, ct));
            var reversal = CashBankPosting.BuildReversalJournal(journalNumber, original, reversalDate,
                period.Id, userId, now);
            // Jurnal pembalik harus sudah ada sebelum FK ReversalJournalId pada faktur diisi.
            // ExecuteUpdate berjalan langsung sehingga tidak ikut urutan insert/update EF.
            db.JournalEntries.Add(reversal);
            await db.SaveChangesAsync(ct);

            var claimedInvoice = await db.PurchaseInvoices
                .Where(x => x.Id == id && x.Status == InvoiceStatus.Posted && x.UpdatedAt == row.UpdatedAt)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, InvoiceStatus.Reversed)
                    .SetProperty(x => x.ReversalJournalId, (Guid?)reversal.Id)
                    .SetProperty(x => x.ReversedBy, userId)
                    .SetProperty(x => x.ReversedAt, now)
                    .SetProperty(x => x.UpdatedAt, now), ct);
            if (claimedInvoice == 0)
            {
                await transaction.RollbackAsync(ct);
                return Conflict("Faktur pembelian tidak berstatus Posted atau sudah berubah. Muat ulang dan coba lagi.");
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
                return Conflict("Jurnal faktur pembelian tidak berstatus Posted atau sudah pernah di-reverse.");
            }

            var claimedPayable = await db.Payables
                .Where(x => x.Id == payable.Id && x.Status == SubledgerStatus.Open)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, SubledgerStatus.Reversed)
                    .SetProperty(x => x.OutstandingAmount, 0m)
                    .SetProperty(x => x.ReversedBy, userId)
                    .SetProperty(x => x.ReversedAt, now)
                    .SetProperty(x => x.UpdatedAt, now), ct);
            if (claimedPayable == 0)
            {
                await transaction.RollbackAsync(ct);
                return Conflict("Payable faktur tidak berstatus Open atau sudah berubah. Muat ulang dan coba lagi.");
            }

            audit.Add(userId, "PurchaseInvoiceReversed", "PurchaseInvoice", id.ToString(),
                $"Faktur pembelian {row.InvoiceNumber} di-reverse melalui jurnal {journalNumber} " +
                $"pada {reversalDate:yyyy-MM-dd}.", context);
            audit.Add(userId, "PayableReversed", "Payable", payable.Id.ToString(),
                $"Utang {payable.PayableNumber} di-reverse melalui jurnal {journalNumber} " +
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
            return Conflict("Nomor jurnal bentrok. Silakan coba lagi.");
        }

        var dto = await MapDetailAsync(db, id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Faktur pembelian di-reverse.", dto));
    }

    // ---------- Validasi ----------

    private sealed record PurchaseValidation(string? Issue, Supplier? Supplier, Guid PayableAccountId,
        DateOnly DueDate, decimal Subtotal, decimal DiscountAmount, decimal TotalAmount,
        List<PurchaseInvoiceLine> Lines)
    {
        public static PurchaseValidation Fail(string issue) =>
            new(issue, null, Guid.Empty, default, 0m, 0m, 0m, []);
    }

    private static async Task<PurchaseValidation> ValidateRequestAsync(FinoraDbContext db,
        PurchaseInvoiceRequest request, CancellationToken ct)
    {
        var dateIssue = InvoiceShared.ValidateInvoiceDate(request.InvoiceDate);
        if (dateIssue is not null) return PurchaseValidation.Fail(dateIssue);
        var descriptionIssue = InvoiceShared.ValidateText(request.Description, "Deskripsi faktur", 500, true);
        if (descriptionIssue is not null) return PurchaseValidation.Fail(descriptionIssue);
        var referenceIssue = InvoiceShared.ValidateText(request.ReferenceNumber, "Nomor referensi", 100, false)
            ?? InvoiceShared.ValidateText(request.SupplierInvoiceReference, "Nomor faktur pemasok", 100, false);
        if (referenceIssue is not null) return PurchaseValidation.Fail(referenceIssue);
        var lines = request.Lines ?? [];
        var countIssue = InvoiceShared.ValidateLineCount(lines.Count);
        if (countIssue is not null) return PurchaseValidation.Fail(countIssue);

        var supplier = await db.Suppliers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.SupplierId, ct);
        if (supplier is null) return PurchaseValidation.Fail("Pemasok tidak ditemukan.");
        if (!supplier.IsActive)
            return PurchaseValidation.Fail("Pemasok nonaktif. Aktifkan kembali sebelum membuat faktur baru.");

        var payableAccountId = request.PayableAccountId ?? supplier.PayableAccountId;
        if (payableAccountId is not Guid accountId)
            return PurchaseValidation.Fail("Akun utang wajib dipilih (pada faktur atau pada pemasok).");
        var accountIssue = await InvoiceShared.ValidatePayableAccountAsync(db, accountId, ct);
        if (accountIssue is not null) return PurchaseValidation.Fail(accountIssue);

        var accounts = await InvoiceShared.LoadAccountsAsync(db, lines.Select(x => x.AccountId), ct);
        var entities = new List<PurchaseInvoiceLine>(lines.Count);
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var lineNumber = index + 1;
            var lineIssue = InvoiceShared.ValidateLineDescription(line.Description, lineNumber)
                ?? InvoiceShared.ValidateUnit(line.Unit)
                ?? InvoiceRules.ValidateLine(line.Quantity, line.UnitPrice, line.DiscountAmount, lineNumber)
                ?? InvoiceShared.ValidatePurchaseLineAccount(accounts, line.AccountId, lineNumber);
            if (lineIssue is not null) return PurchaseValidation.Fail(lineIssue);

            entities.Add(new PurchaseInvoiceLine
            {
                Id = Guid.NewGuid(),
                LineNumber = lineNumber,
                Description = line.Description.Trim(),
                Unit = InvoiceShared.NormalizeOptional(line.Unit, 20),
                Quantity = line.Quantity,
                UnitPrice = line.UnitPrice,
                DiscountAmount = line.DiscountAmount,
                LineTotal = InvoiceRules.ComputeLineTotal(line.Quantity, line.UnitPrice, line.DiscountAmount),
                AccountId = line.AccountId
            });
        }

        var subtotal = InvoiceRules.ComputeSubtotal(entities.Select(x => x.LineTotal));
        var discount = request.DiscountAmount;
        var discountIssue = InvoiceRules.ValidateHeaderDiscount(subtotal, discount);
        if (discountIssue is not null) return PurchaseValidation.Fail(discountIssue);
        var total = InvoiceRules.ComputeTotalAmount(subtotal, discount);
        if (total <= 0m) return PurchaseValidation.Fail("Total faktur harus lebih besar dari nol.");

        var dueDate = InvoiceShared.ResolveDueDate(request.InvoiceDate, request.DueDate, supplier.PaymentTermsDays);
        var dueIssue = InvoiceShared.ValidateDueDate(request.InvoiceDate, dueDate);
        if (dueIssue is not null) return PurchaseValidation.Fail(dueIssue);
        if (!await InvoiceShared.PeriodExistsAsync(db, request.InvoiceDate, ct))
            return PurchaseValidation.Fail("Tidak ada periode fiskal untuk tanggal faktur.");

        return new PurchaseValidation(null, supplier, accountId, dueDate, subtotal, discount, total, entities);
    }

    private static async Task<string?> ValidateStoredInvoiceAsync(FinoraDbContext db, PurchaseInvoice row,
        CancellationToken ct)
    {
        if (row.Supplier is null || !row.Supplier.IsActive)
            return "Pemasok faktur tidak ditemukan atau nonaktif.";
        var accountIssue = await InvoiceShared.ValidatePayableAccountAsync(db, row.PayableAccountId, ct);
        if (accountIssue is not null) return accountIssue;
        if (row.Lines.Count == 0) return "Faktur tidak memiliki baris.";
        var lineIssue = row.Lines.OrderBy(x => x.LineNumber).Select(line =>
            InvoiceShared.ValidateLineDescription(line.Description, line.LineNumber)
            ?? InvoiceShared.ValidateUnit(line.Unit)
            ?? InvoiceRules.ValidateLine(line.Quantity, line.UnitPrice, line.DiscountAmount, line.LineNumber)
            ?? InvoiceShared.ValidatePurchaseLineAccount(line.Account, line.LineNumber)
            ?? (InvoiceRules.ComputeLineTotal(line.Quantity, line.UnitPrice, line.DiscountAmount) == line.LineTotal
                ? null
                : $"Baris {line.LineNumber}: total baris tidak konsisten.")).FirstOrDefault(issue => issue is not null);
        if (lineIssue is not null) return lineIssue;
        var subtotal = InvoiceRules.ComputeSubtotal(row.Lines.Select(x => x.LineTotal));
        if (subtotal != row.Subtotal) return "Subtotal faktur tidak konsisten dengan baris.";
        var totalsIssue = InvoiceRules.ValidateTotals(row.Subtotal, row.DiscountAmount, row.TotalAmount);
        if (totalsIssue is not null) return totalsIssue;
        return InvoiceShared.ValidateDueDate(row.InvoiceDate, row.DueDate);
    }

    // ---------- Pemetaan detail ----------

    private static async Task<PurchaseInvoiceDetailDto?> MapDetailAsync(FinoraDbContext db, Guid id,
        CancellationToken ct)
    {
        var row = await db.PurchaseInvoices.AsNoTracking()
            .Include(x => x.Supplier)
            .Include(x => x.PayableAccount)
            .Include(x => x.Payable)
            .Include(x => x.JournalEntry)
            .Include(x => x.ReversalJournal)
            .Include(x => x.Lines).ThenInclude(x => x.Account)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return null;

        var names = await CashBankPosting.LoadUserNamesAsync(db,
            [row.CreatedBy, row.PostedBy, row.ReversedBy], ct);
        var payments = row.PayableId is Guid payableId
            ? await ArApShared.Project(db, ArApShared.ByPaymentDescending(
                db.PaymentAllocations.AsNoTracking().Where(x => x.PayableId == payableId)))
                .ToListAsync(ct)
            : new List<PaymentAllocationDto>();
        var subledgerStatus = row.Payable?.Status;
        var lines = row.Lines.OrderBy(x => x.LineNumber).Select(line => new PurchaseInvoiceLineDto(
            line.LineNumber, line.Description, line.Quantity, line.Unit, line.UnitPrice, line.DiscountAmount,
            line.LineTotal, line.AccountId, line.Account!.AccountCode, line.Account.AccountName)).ToList();

        return new PurchaseInvoiceDetailDto(
            row.Id, row.InvoiceNumber, row.SupplierId, row.Supplier!.SupplierCode, row.Supplier.Name,
            row.SupplierInvoiceReference, row.InvoiceDate, row.DueDate, row.Description, row.ReferenceNumber,
            row.Subtotal, row.DiscountAmount, row.TotalAmount, row.Status,
            InvoiceShared.PaymentStatus(row.Status, subledgerStatus),
            InvoiceShared.Outstanding(row.Payable?.OutstandingAmount),
            row.PayableAccountId, row.PayableAccount!.AccountCode, row.PayableAccount.AccountName,
            row.PayableId, row.Payable?.PayableNumber, subledgerStatus,
            InvoiceShared.IsOverdue(subledgerStatus, row.DueDate, InvoiceShared.Today),
            row.JournalEntryId, row.JournalEntry?.JournalNumber, row.ReversalJournalId,
            row.ReversalJournal?.JournalNumber, lines, payments,
            CashBankPosting.NameOf(names, row.CreatedBy), row.CreatedAt,
            CashBankPosting.NameOf(names, row.PostedBy), row.PostedAt,
            CashBankPosting.NameOf(names, row.ReversedBy), row.ReversedAt);
    }
}
