using Finora.API.Contracts;
using Finora.API.Services;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Endpoints;

/// <summary>
/// Faktur penjualan (Phase 8 §5): Draft → Posted → Reversed. Create/update hanya Draft;
/// posting atomik membuat tepat satu Receivable dan satu General Journal multi-baris;
/// reversal memakai jurnal pembalik dan ditolak selama masih ada alokasi pembayaran.
/// </summary>
public static class SalesInvoiceEndpoints
{
    public static void MapSalesInvoiceEndpoints(this WebApplication app)
    {
        var invoices = app.MapGroup("/api/v1/sales/invoices").RequireAuthorization("Authenticated");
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
        Results.NotFound(new ApiResponse<object>(false, "Faktur penjualan tidak ditemukan.", null));

    private static IResult Conflict(string message) =>
        Results.Conflict(new ApiResponse<object>(false, message, null));

    // ---------- Daftar ----------

    private static async Task<IResult> ListAsync(FinoraDbContext db, string? search, Guid? customerId,
        InvoiceStatus? status, InvoicePaymentStatus? paymentStatus, DateOnly? startDate, DateOnly? endDate,
        int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var today = InvoiceShared.Today;

        IQueryable<SalesInvoice> query = db.SalesInvoices.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.InvoiceNumber.Contains(term) || x.Description.Contains(term) ||
                (x.ReferenceNumber != null && x.ReferenceNumber.Contains(term)) ||
                x.Customer!.Name.Contains(term) || x.Customer.CustomerCode.Contains(term));
        }
        if (customerId.HasValue) query = query.Where(x => x.CustomerId == customerId.Value);
        if (status.HasValue) query = query.Where(x => x.Status == status.Value);
        if (paymentStatus.HasValue)
        {
            query = paymentStatus.Value switch
            {
                InvoicePaymentStatus.Unpaid => query.Where(x => x.Status != InvoiceStatus.Posted ||
                    x.Receivable == null || x.Receivable.Status == SubledgerStatus.Open),
                InvoicePaymentStatus.PartiallyPaid => query.Where(x => x.Status == InvoiceStatus.Posted &&
                    x.Receivable != null && x.Receivable.Status == SubledgerStatus.PartiallyPaid),
                InvoicePaymentStatus.Paid => query.Where(x => x.Status == InvoiceStatus.Posted &&
                    x.Receivable != null && x.Receivable.Status == SubledgerStatus.Paid),
                _ => query
            };
        }
        if (startDate.HasValue) query = query.Where(x => x.InvoiceDate >= startDate.Value);
        if (endDate.HasValue) query = query.Where(x => x.InvoiceDate <= endDate.Value);

        var total = await query.CountAsync(ct);
        var rows = await query
            .OrderByDescending(x => x.InvoiceDate).ThenByDescending(x => x.InvoiceNumber)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Include(x => x.Customer)
            .Include(x => x.ReceivableAccount)
            .Include(x => x.Receivable)
            .Include(x => x.JournalEntry)
            .AsSplitQuery()
            .ToListAsync(ct);
        var names = await CashBankPosting.LoadUserNamesAsync(db,
            rows.Select(x => (Guid?)x.CreatedBy).ToList(), ct);
        var items = rows.Select(row =>
        {
            var subledgerStatus = row.Receivable?.Status;
            return new SalesInvoiceListItemDto(
                row.Id, row.InvoiceNumber, row.CustomerId, row.Customer!.CustomerCode, row.Customer.Name,
                row.InvoiceDate, row.DueDate, row.Description, row.ReferenceNumber, row.Subtotal,
                row.DiscountAmount, row.TotalAmount, row.Status,
                InvoiceShared.PaymentStatus(row.Status, subledgerStatus),
                InvoiceShared.Outstanding(row.Receivable?.OutstandingAmount),
                row.ReceivableAccountId, row.ReceivableAccount!.AccountCode, row.ReceivableAccount.AccountName,
                row.ReceivableId, row.Receivable?.ReceivableNumber, subledgerStatus,
                InvoiceShared.IsOverdue(subledgerStatus, row.DueDate, today),
                row.JournalEntryId, row.JournalEntry?.JournalNumber,
                CashBankPosting.NameOf(names, row.CreatedBy), row.CreatedAt);
        }).ToList();

        return Results.Ok(new ApiResponse<object>(true, "Daftar faktur penjualan.",
            new { items, total, page, pageSize }));
    }

    private static async Task<IResult> GetAsync(Guid id, FinoraDbContext db, CancellationToken ct)
    {
        var dto = await MapDetailAsync(db, id, ct);
        return dto is null ? NotFoundResult()
            : Results.Ok(new ApiResponse<object>(true, "Detail faktur penjualan.", dto));
    }

    // ---------- Create & update Draft ----------

    private static async Task<IResult> CreateAsync(SalesInvoiceRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var validation = await ValidateRequestAsync(db, request, ct);
        if (validation.Issue is not null) return Invalid(validation.Issue);

        var userId = InvoiceShared.CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var sequence = await CashBankPosting.AllocateTransactionNumberAsync(db, InvoiceRules.SalesPrefix,
            request.InvoiceDate.Year, now, ct);
        var invoice = new SalesInvoice
        {
            Id = Guid.NewGuid(),
            InvoiceNumber = InvoiceRules.FormatNumber(InvoiceRules.SalesPrefix, request.InvoiceDate.Year, sequence),
            CustomerId = validation.Customer!.Id,
            InvoiceDate = request.InvoiceDate,
            DueDate = validation.DueDate,
            Description = request.Description.Trim(),
            ReferenceNumber = InvoiceShared.NormalizeOptional(request.ReferenceNumber, 100),
            Subtotal = validation.Subtotal,
            DiscountAmount = validation.DiscountAmount,
            TotalAmount = validation.TotalAmount,
            Status = InvoiceStatus.Draft,
            ReceivableAccountId = validation.ReceivableAccountId,
            CreatedBy = userId,
            Lines = validation.Lines
        };
        db.SalesInvoices.Add(invoice);
        audit.Add(userId, "SalesInvoiceCreated", "SalesInvoice", invoice.Id.ToString(),
            $"Faktur penjualan {invoice.InvoiceNumber} dibuat sebagai Draft " +
            $"({InvoiceShared.FormatMoney(invoice.TotalAmount)}, pelanggan {validation.Customer.CustomerCode}).",
            context);
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (InvoiceShared.IsSalesInvoiceNumberConflict(ex))
        {
            return Conflict("Nomor faktur penjualan bentrok. Silakan coba lagi.");
        }
        var dto = await MapDetailAsync(db, invoice.Id, ct);
        return Results.Created($"/api/v1/sales/invoices/{invoice.Id}",
            new ApiResponse<object>(true, "Faktur penjualan dibuat sebagai Draft.", dto));
    }

    private static async Task<IResult> UpdateAsync(Guid id, SalesInvoiceRequest request, FinoraDbContext db,
        AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var row = await db.SalesInvoices.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        if (row.Status != InvoiceStatus.Draft)
            return Conflict("Hanya faktur penjualan Draft yang dapat diubah.");

        var validation = await ValidateRequestAsync(db, request, ct);
        if (validation.Issue is not null) return Invalid(validation.Issue);

        var userId = InvoiceShared.CurrentUserId(context);
        row.CustomerId = validation.Customer!.Id;
        row.InvoiceDate = request.InvoiceDate;
        row.DueDate = validation.DueDate;
        row.Description = request.Description.Trim();
        row.ReferenceNumber = InvoiceShared.NormalizeOptional(request.ReferenceNumber, 100);
        row.Subtotal = validation.Subtotal;
        row.DiscountAmount = validation.DiscountAmount;
        row.TotalAmount = validation.TotalAmount;
        row.ReceivableAccountId = validation.ReceivableAccountId;

        db.SalesInvoiceLines.RemoveRange(row.Lines);
        row.Lines.Clear();
        foreach (var line in validation.Lines)
        {
            line.SalesInvoiceId = row.Id;
            // Tambahkan lewat DbSet agar EF menandai baris baru sebagai Added. Menambahkan ke
            // navigasi koleksi setelah RemoveRange dapat membuat EF salah mendeteksi baris
            // baru sebagai Modified (UPDATE ke Id yang belum ada).
            db.SalesInvoiceLines.Add(line);
        }

        audit.Add(userId, "SalesInvoiceUpdated", "SalesInvoice", row.Id.ToString(),
            $"Faktur penjualan {row.InvoiceNumber} diperbarui sebagai Draft " +
            $"({InvoiceShared.FormatMoney(row.TotalAmount)}).", context);
        await db.SaveChangesAsync(ct);
        var dto = await MapDetailAsync(db, id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Faktur penjualan diperbarui.", dto));
    }

    // ---------- Posting atomik ----------

    private static async Task<IResult> PostAsync(Guid id, FinoraDbContext db, AuditWriter audit,
        HttpContext context, CancellationToken ct)
    {
        var row = await db.SalesInvoices.AsNoTracking()
            .Include(x => x.Customer)
            .Include(x => x.ReceivableAccount)
            .Include(x => x.Lines).ThenInclude(x => x.RevenueAccount)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        if (row.Status != InvoiceStatus.Draft) return Conflict("Hanya faktur penjualan Draft yang dapat diposting.");

        var postIssue = await ValidateStoredInvoiceAsync(db, row, ct);
        if (postIssue is not null) return Invalid(postIssue);
        var period = await CashBankPosting.FindPeriodAsync(db, row.InvoiceDate, ct);
        if (period is null) return Invalid("Tidak ada periode fiskal untuk tanggal faktur.");
        if (period.Status != FiscalPeriodStatus.Open)
            return Invalid("Periode fiskal tanggal faktur harus berstatus Open untuk posting.");

        var orderedLines = row.Lines.OrderBy(x => x.LineNumber).ToList();
        var lineTotals = orderedLines.Select(x => x.LineTotal).ToList();
        var netAmounts = InvoiceRules.AllocateNetAmounts(lineTotals, row.DiscountAmount);
        var revenueAmounts = orderedLines
            .Select((line, index) => (line.RevenueAccountId, Net: netAmounts[index]))
            .GroupBy(x => x.RevenueAccountId)
            .Select(group => (AccountId: group.Key, Net: group.Sum(x => x.Net)))
            .Where(x => x.Net > 0m)
            .ToList();
        if (revenueAmounts.Count == 0)
            return Invalid("Tidak ada nilai pendapatan yang dapat diposting.");

        var userId = InvoiceShared.CurrentUserId(context);
        var now = DateTimeOffset.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var journalNumber = JournalRules.FormatNumber(row.InvoiceDate.Year,
            await CashBankPosting.AllocateJournalNumberAsync(db, row.InvoiceDate.Year, now, ct));
        var journalLines = new List<(Guid AccountId, decimal Debit, decimal Credit, string? Description)>
        {
            (row.ReceivableAccountId, row.TotalAmount, 0m, "Piutang usaha")
        };
        journalLines.AddRange(revenueAmounts.Select(x => (x.AccountId, 0m, x.Net, (string?)"Pendapatan")));
        var journal = CashBankPosting.BuildPostedJournal(journalNumber, row.InvoiceDate,
            $"[{row.InvoiceNumber}] {row.Description}", row.InvoiceNumber, period.Id, userId, now, journalLines);

        var receivableSequence = await CashBankPosting.AllocateTransactionNumberAsync(db,
            ArApRules.ReceivablePrefix, row.InvoiceDate.Year, now, ct);
        var receivable = new Receivable
        {
            Id = Guid.NewGuid(),
            ReceivableNumber = ArApRules.FormatNumber(ArApRules.ReceivablePrefix, row.InvoiceDate.Year,
                receivableSequence),
            CustomerId = row.CustomerId,
            TransactionDate = row.InvoiceDate,
            DueDate = row.DueDate,
            Description = InvoiceShared.NormalizeOptional($"[{row.InvoiceNumber}] {row.Description}", 500)!,
            ReferenceNumber = row.InvoiceNumber,
            OriginalAmount = row.TotalAmount,
            OutstandingAmount = row.TotalAmount,
            Status = SubledgerStatus.Open,
            ReceivableAccountId = row.ReceivableAccountId,
            CounterpartAccountId = orderedLines[0].RevenueAccountId,
            JournalEntryId = journal.Id,
            CreatedBy = userId,
            PostedBy = userId,
            PostedAt = now
        };

        db.JournalEntries.Add(journal);
        db.Receivables.Add(receivable);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (CashBankPosting.IsJournalNumberConflict(ex))
        {
            await transaction.RollbackAsync(ct);
            return Conflict("Nomor jurnal bentrok. Silakan coba lagi.");
        }
        catch (DbUpdateException ex) when (ArApShared.IsReceivableNumberConflict(ex))
        {
            await transaction.RollbackAsync(ct);
            return Conflict("Nomor receivable bentrok. Silakan coba lagi.");
        }

        var claimed = await db.SalesInvoices
            .Where(x => x.Id == id && x.Status == InvoiceStatus.Draft && x.UpdatedAt == row.UpdatedAt)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, InvoiceStatus.Posted)
                .SetProperty(x => x.ReceivableId, (Guid?)receivable.Id)
                .SetProperty(x => x.JournalEntryId, (Guid?)journal.Id)
                .SetProperty(x => x.PostedBy, userId)
                .SetProperty(x => x.PostedAt, now)
                .SetProperty(x => x.UpdatedAt, now), ct);
        if (claimed == 0)
        {
            await transaction.RollbackAsync(ct);
            var current = await db.SalesInvoices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            if (current is null) return NotFoundResult();
            return current.Status != InvoiceStatus.Draft
                ? Conflict("Hanya faktur penjualan Draft yang dapat diposting.")
                : Conflict("Faktur penjualan telah berubah oleh pengguna lain. Muat ulang dan coba lagi.");
        }

        audit.Add(userId, "SalesInvoicePosted", "SalesInvoice", id.ToString(),
            $"Faktur penjualan {row.InvoiceNumber} diposting melalui jurnal {journalNumber} " +
            $"dan receivable {receivable.ReceivableNumber} ({InvoiceShared.FormatMoney(row.TotalAmount)}).",
            context);
        audit.Add(userId, "ReceivableCreated", "Receivable", receivable.Id.ToString(),
            $"Piutang {receivable.ReceivableNumber} dibuat dari faktur penjualan {row.InvoiceNumber}.",
            context);
        audit.Add(userId, "ReceivablePosted", "Receivable", receivable.Id.ToString(),
            $"Piutang {receivable.ReceivableNumber} diposting melalui jurnal {journalNumber} " +
            $"({InvoiceShared.FormatMoney(row.TotalAmount)}).", context);
        audit.Add(userId, "JournalCreated", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} dibuat otomatis dari faktur penjualan {row.InvoiceNumber}.", context);
        audit.Add(userId, "JournalPosted", "JournalEntry", journal.Id.ToString(),
            $"Jurnal {journalNumber} diposting otomatis dari faktur penjualan {row.InvoiceNumber} " +
            $"({InvoiceShared.FormatMoney(row.TotalAmount)}).", context);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        var dto = await MapDetailAsync(db, id, ct);
        return Results.Ok(new ApiResponse<object>(true, "Faktur penjualan diposting.", dto));
    }

    // ---------- Reversal ----------

    private static async Task<IResult> ReverseAsync(Guid id, TransactionReverseRequest request,
        FinoraDbContext db, AuditWriter audit, HttpContext context, CancellationToken ct)
    {
        var row = await db.SalesInvoices.AsNoTracking()
            .Include(x => x.Receivable).ThenInclude(x => x!.JournalEntry).ThenInclude(x => x!.Lines)
            .Include(x => x.JournalEntry).ThenInclude(x => x!.Lines)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return NotFoundResult();
        if (row.Status == InvoiceStatus.Draft)
            return Conflict("Hanya faktur penjualan Posted yang dapat di-reverse.");
        if (row.Status == InvoiceStatus.Reversed)
            return Conflict("Faktur penjualan sudah pernah di-reverse.");
        var receivable = row.Receivable;
        if (receivable is null) return Conflict("Faktur penjualan tidak memiliki receivable.");
        if (await db.PaymentAllocations.AnyAsync(x => x.ReceivableId == receivable.Id, ct))
            return Conflict("Faktur penjualan memiliki alokasi pembayaran. Lepas seluruh alokasi sebelum melakukan reversal.");
        if (receivable.Status != SubledgerStatus.Open)
            return Conflict("Receivable faktur tidak berstatus Open atau sudah berubah. Muat ulang dan coba lagi.");
        var original = row.JournalEntry;
        if (original is null || original.Status != JournalStatus.Posted)
            return Conflict("Jurnal faktur penjualan tidak berstatus Posted.");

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

            var claimedInvoice = await db.SalesInvoices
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
                return Conflict("Faktur penjualan tidak berstatus Posted atau sudah berubah. Muat ulang dan coba lagi.");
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
                return Conflict("Jurnal faktur penjualan tidak berstatus Posted atau sudah pernah di-reverse.");
            }

            var claimedReceivable = await db.Receivables
                .Where(x => x.Id == receivable.Id && x.Status == SubledgerStatus.Open)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.Status, SubledgerStatus.Reversed)
                    .SetProperty(x => x.OutstandingAmount, 0m)
                    .SetProperty(x => x.ReversedBy, userId)
                    .SetProperty(x => x.ReversedAt, now)
                    .SetProperty(x => x.UpdatedAt, now), ct);
            if (claimedReceivable == 0)
            {
                await transaction.RollbackAsync(ct);
                return Conflict("Receivable faktur tidak berstatus Open atau sudah berubah. Muat ulang dan coba lagi.");
            }

            audit.Add(userId, "SalesInvoiceReversed", "SalesInvoice", id.ToString(),
                $"Faktur penjualan {row.InvoiceNumber} di-reverse melalui jurnal {journalNumber} " +
                $"pada {reversalDate:yyyy-MM-dd}.", context);
            audit.Add(userId, "ReceivableReversed", "Receivable", receivable.Id.ToString(),
                $"Piutang {receivable.ReceivableNumber} di-reverse melalui jurnal {journalNumber} " +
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
        return Results.Ok(new ApiResponse<object>(true, "Faktur penjualan di-reverse.", dto));
    }

    // ---------- Validasi ----------

    private sealed record SalesValidation(string? Issue, Customer? Customer, Guid ReceivableAccountId,
        DateOnly DueDate, decimal Subtotal, decimal DiscountAmount, decimal TotalAmount,
        List<SalesInvoiceLine> Lines)
    {
        public static SalesValidation Fail(string issue) =>
            new(issue, null, Guid.Empty, default, 0m, 0m, 0m, []);
    }

    private static async Task<SalesValidation> ValidateRequestAsync(FinoraDbContext db,
        SalesInvoiceRequest request, CancellationToken ct)
    {
        var dateIssue = InvoiceShared.ValidateInvoiceDate(request.InvoiceDate);
        if (dateIssue is not null) return SalesValidation.Fail(dateIssue);
        var descriptionIssue = InvoiceShared.ValidateText(request.Description, "Deskripsi faktur", 500, true);
        if (descriptionIssue is not null) return SalesValidation.Fail(descriptionIssue);
        var referenceIssue = InvoiceShared.ValidateText(request.ReferenceNumber, "Nomor referensi", 100, false);
        if (referenceIssue is not null) return SalesValidation.Fail(referenceIssue);
        var lines = request.Lines ?? [];
        var countIssue = InvoiceShared.ValidateLineCount(lines.Count);
        if (countIssue is not null) return SalesValidation.Fail(countIssue);

        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.CustomerId, ct);
        if (customer is null) return SalesValidation.Fail("Pelanggan tidak ditemukan.");
        if (!customer.IsActive)
            return SalesValidation.Fail("Pelanggan nonaktif. Aktifkan kembali sebelum membuat faktur baru.");

        var receivableAccountId = request.ReceivableAccountId ?? customer.ReceivableAccountId;
        if (receivableAccountId is not Guid accountId)
            return SalesValidation.Fail("Akun piutang wajib dipilih (pada faktur atau pada pelanggan).");
        var accountIssue = await InvoiceShared.ValidateReceivableAccountAsync(db, accountId, ct);
        if (accountIssue is not null) return SalesValidation.Fail(accountIssue);

        var accounts = await InvoiceShared.LoadAccountsAsync(db, lines.Select(x => x.RevenueAccountId), ct);
        var entities = new List<SalesInvoiceLine>(lines.Count);
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            var lineNumber = index + 1;
            var lineIssue = InvoiceShared.ValidateLineDescription(line.Description, lineNumber)
                ?? InvoiceShared.ValidateUnit(line.Unit)
                ?? InvoiceRules.ValidateLine(line.Quantity, line.UnitPrice, line.DiscountAmount, lineNumber)
                ?? InvoiceShared.ValidateRevenueLineAccount(accounts, line.RevenueAccountId, lineNumber);
            if (lineIssue is not null) return SalesValidation.Fail(lineIssue);

            entities.Add(new SalesInvoiceLine
            {
                Id = Guid.NewGuid(),
                LineNumber = lineNumber,
                Description = line.Description.Trim(),
                Unit = InvoiceShared.NormalizeOptional(line.Unit, 20),
                Quantity = line.Quantity,
                UnitPrice = line.UnitPrice,
                DiscountAmount = line.DiscountAmount,
                LineTotal = InvoiceRules.ComputeLineTotal(line.Quantity, line.UnitPrice, line.DiscountAmount),
                RevenueAccountId = line.RevenueAccountId
            });
        }

        var subtotal = InvoiceRules.ComputeSubtotal(entities.Select(x => x.LineTotal));
        var discount = request.DiscountAmount;
        var discountIssue = InvoiceRules.ValidateHeaderDiscount(subtotal, discount);
        if (discountIssue is not null) return SalesValidation.Fail(discountIssue);
        var total = InvoiceRules.ComputeTotalAmount(subtotal, discount);
        if (total <= 0m) return SalesValidation.Fail("Total faktur harus lebih besar dari nol.");

        var dueDate = InvoiceShared.ResolveDueDate(request.InvoiceDate, request.DueDate, customer.PaymentTermsDays);
        var dueIssue = InvoiceShared.ValidateDueDate(request.InvoiceDate, dueDate);
        if (dueIssue is not null) return SalesValidation.Fail(dueIssue);
        if (!await InvoiceShared.PeriodExistsAsync(db, request.InvoiceDate, ct))
            return SalesValidation.Fail("Tidak ada periode fiskal untuk tanggal faktur.");

        return new SalesValidation(null, customer, accountId, dueDate, subtotal, discount, total, entities);
    }

    private static async Task<string?> ValidateStoredInvoiceAsync(FinoraDbContext db, SalesInvoice row,
        CancellationToken ct)
    {
        if (row.Customer is null || !row.Customer.IsActive)
            return "Pelanggan faktur tidak ditemukan atau nonaktif.";
        var accountIssue = await InvoiceShared.ValidateReceivableAccountAsync(db, row.ReceivableAccountId, ct);
        if (accountIssue is not null) return accountIssue;
        if (row.Lines.Count == 0) return "Faktur tidak memiliki baris.";
        var lineIssue = row.Lines.OrderBy(x => x.LineNumber).Select(line =>
            InvoiceShared.ValidateLineDescription(line.Description, line.LineNumber)
            ?? InvoiceShared.ValidateUnit(line.Unit)
            ?? InvoiceRules.ValidateLine(line.Quantity, line.UnitPrice, line.DiscountAmount, line.LineNumber)
            ?? InvoiceShared.ValidateRevenueLineAccount(line.RevenueAccount, line.LineNumber)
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

    private static async Task<SalesInvoiceDetailDto?> MapDetailAsync(FinoraDbContext db, Guid id,
        CancellationToken ct)
    {
        var row = await db.SalesInvoices.AsNoTracking()
            .Include(x => x.Customer)
            .Include(x => x.ReceivableAccount)
            .Include(x => x.Receivable)
            .Include(x => x.JournalEntry)
            .Include(x => x.ReversalJournal)
            .Include(x => x.Lines).ThenInclude(x => x.RevenueAccount)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (row is null) return null;

        var names = await CashBankPosting.LoadUserNamesAsync(db,
            [row.CreatedBy, row.PostedBy, row.ReversedBy], ct);
        var payments = row.ReceivableId is Guid receivableId
            ? await ArApShared.Project(db, ArApShared.ByPaymentDescending(
                db.PaymentAllocations.AsNoTracking().Where(x => x.ReceivableId == receivableId)))
                .ToListAsync(ct)
            : [];
        var subledgerStatus = row.Receivable?.Status;
        var lines = row.Lines.OrderBy(x => x.LineNumber).Select(line => new SalesInvoiceLineDto(
            line.LineNumber, line.Description, line.Quantity, line.Unit, line.UnitPrice, line.DiscountAmount,
            line.LineTotal, line.RevenueAccountId, line.RevenueAccount!.AccountCode,
            line.RevenueAccount.AccountName)).ToList();

        return new SalesInvoiceDetailDto(
            row.Id, row.InvoiceNumber, row.CustomerId, row.Customer!.CustomerCode, row.Customer.Name,
            row.InvoiceDate, row.DueDate, row.Description, row.ReferenceNumber, row.Subtotal,
            row.DiscountAmount, row.TotalAmount, row.Status,
            InvoiceShared.PaymentStatus(row.Status, subledgerStatus),
            InvoiceShared.Outstanding(row.Receivable?.OutstandingAmount),
            row.ReceivableAccountId, row.ReceivableAccount!.AccountCode, row.ReceivableAccount.AccountName,
            row.ReceivableId, row.Receivable?.ReceivableNumber, subledgerStatus,
            InvoiceShared.IsOverdue(subledgerStatus, row.DueDate, InvoiceShared.Today),
            row.JournalEntryId, row.JournalEntry?.JournalNumber, row.ReversalJournalId,
            row.ReversalJournal?.JournalNumber, lines, payments,
            CashBankPosting.NameOf(names, row.CreatedBy), row.CreatedAt,
            CashBankPosting.NameOf(names, row.PostedBy), row.PostedAt,
            CashBankPosting.NameOf(names, row.ReversedBy), row.ReversedAt);
    }
}
