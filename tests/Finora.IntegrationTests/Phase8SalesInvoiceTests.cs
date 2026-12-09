using System.Net;
using System.Text.Json;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.IntegrationTests;

/// <summary>
/// Phase 8 §15.8 — Faktur penjualan: Draft tanpa GL, nomor SI immutable, posting atomik yang
/// membuat tepat satu Receivable + satu jurnal multi-baris, integrasi pembayaran/AR,
/// reversal dengan jurnal pembalik, guard alokasi, otorisasi, audit, periode fiskal,
/// idempotensi posting bersamaan, dan constraint database.
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase8SalesInvoiceTests : Phase7TestBase
{
    private static readonly string SiPattern = @"^SI-2026-\d{6}$";

    private static object Line(string description, decimal quantity, decimal unitPrice, Guid accountId,
        decimal discountAmount = 0m, string? unit = null) => new
    {
        description,
        quantity,
        unit,
        unitPrice,
        discountAmount,
        revenueAccountId = accountId
    };

    private static object Payload(Guid customerId, DateOnly invoiceDate, object[] lines,
        decimal discountAmount = 0m, DateOnly? dueDate = null, Guid? receivableAccountId = null,
        string description = "Faktur penjualan", string? referenceNumber = null) => new
    {
        customerId,
        invoiceDate,
        dueDate,
        description,
        referenceNumber,
        discountAmount,
        receivableAccountId,
        lines
    };

    private static Guid Id(JsonElement data) => Guid.Parse(data.GetProperty("id").GetString()!);

    [Fact]
    public async Task SalesInvoice_Anonim_Ditolak401()
    {
        using var list = await SendAnonAsync("/api/v1/sales/invoices", method: HttpMethod.Get);
        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        using var create = await SendAnonAsync("/api/v1/sales/invoices",
            Payload(Guid.NewGuid(), new DateOnly(2026, 1, 10),
                [Line("Jasa", 1m, 100m, PendapatanCoa)]));
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);
    }

    [Fact]
    public async Task SalesInvoice_Viewer_HanyaBaca()
    {
        var customerId = await CreateCustomerAsync("CUS-SV01", "PT Viewer Faktur", PiutangCoa);
        await LoginAsAsync(ViewerEmail);
        using var list = await SendWithCsrfAsync("/api/v1/sales/invoices", method: HttpMethod.Get);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        await ExpectStatusAsync("/api/v1/sales/invoices",
            Payload(customerId, new DateOnly(2026, 1, 10), [Line("Jasa", 1m, 100m, PendapatanCoa)]),
            HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"/api/v1/sales/invoices/{Guid.NewGuid()}/post", null, HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"/api/v1/sales/invoices/{Guid.NewGuid()}/reverse", null, HttpStatusCode.Forbidden);
        await LoginAsAsync(AdminEmail);
    }

    [Fact]
    public async Task SalesInvoice_CreateDraft_NomorDueDateTanpaJurnalDanUpdate()
    {
        var customerId = await CreateCustomerAsync("CUS-SD01", "PT Draft Faktur", PiutangCoa,
            paymentTermsDays: 30);
        var created = await CreateSalesInvoiceAsync(customerId, new DateOnly(2026, 1, 15),
            [
                Line("Jasa konsultasi", 2m, 100m, PendapatanJasaCoa),
                Line("Barang pendukung", 1m, 50m, PendapatanBarangCoa)
            ], discountAmount: 10m, referenceNumber: "PO-001");
        var id = Id(created);

        Assert.Matches(SiPattern, created.GetProperty("invoiceNumber").GetString());
        Assert.Equal("Draft", created.GetProperty("status").GetString());
        Assert.Equal("Unpaid", created.GetProperty("paymentStatus").GetString());
        Assert.Equal(new DateOnly(2026, 2, 14),
            DateOnly.Parse(created.GetProperty("dueDate").GetString()!));
        Assert.Equal(250m, DecimalOf(created, "subtotal"));
        Assert.Equal(10m, DecimalOf(created, "discountAmount"));
        Assert.Equal(240m, DecimalOf(created, "totalAmount"));
        Assert.Equal(0m, DecimalOf(created, "outstandingAmount"));
        Assert.Equal(JsonValueKind.Null, created.GetProperty("receivableId").ValueKind);
        Assert.Equal(JsonValueKind.Null, created.GetProperty("journalId").ValueKind);
        Assert.Equal(2, created.GetProperty("lines").GetArrayLength());
        var lines = created.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(2, lines.Count);
        Assert.Equal(200m, DecimalOf(lines[0], "lineTotal"));
        Assert.Equal(50m, DecimalOf(lines[1], "lineTotal"));
        Assert.Equal("4002", lines[0].GetProperty("revenueAccountCode").GetString());
        Assert.Equal("4003", lines[1].GetProperty("revenueAccountCode").GetString());

        var counts = await WithDbAsync(async db => new
        {
            Journals = await db.JournalEntries.CountAsync(),
            Receivables = await db.Receivables.CountAsync()
        });
        Assert.Equal(0, counts.Journals);
        Assert.Equal(0, counts.Receivables);
        Assert.Equal(new[] { "SalesInvoiceCreated" }, await AuditActionsAsync("SalesInvoice", id));

        var updated = await PostAndGetDataAsync($"/api/v1/sales/invoices/{id}", Payload(
            customerId, new DateOnly(2026, 1, 15),
            [Line("Jasa konsultasi diperbarui", 3m, 100m, PendapatanJasaCoa)],
            discountAmount: 20m, referenceNumber: "PO-001"), HttpStatusCode.OK, HttpMethod.Put);
        Assert.Equal(created.GetProperty("invoiceNumber").GetString(),
            updated.GetProperty("invoiceNumber").GetString());
        Assert.Equal(300m, DecimalOf(updated, "subtotal"));
        Assert.Equal(280m, DecimalOf(updated, "totalAmount"));
        Assert.Single(updated.GetProperty("lines").EnumerateArray());
        Assert.Equal(new[] { "SalesInvoiceCreated", "SalesInvoiceUpdated" },
            await AuditActionsAsync("SalesInvoice", id));
    }

    [Fact]
    public async Task SalesInvoice_Create_MenolakInputTidakValid()
    {
        var customerId = await CreateCustomerAsync("CUS-SI01", "PT Invalid Faktur", PiutangCoa);
        var date = new DateOnly(2026, 1, 15);
        var validLines = new[] { Line("Jasa", 1m, 100m, PendapatanCoa) };

        await ExpectMessageAsync("/api/v1/sales/invoices",
            Payload(Guid.NewGuid(), date, validLines), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/sales/invoices",
            Payload(customerId, date, validLines, description: "  "), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/sales/invoices",
            Payload(customerId, date, []), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/sales/invoices",
            Payload(customerId, date, [Line("Jasa", 0m, 100m, PendapatanCoa)]), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/sales/invoices",
            Payload(customerId, date, [Line("Jasa", 1m, -1m, PendapatanCoa)]), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/sales/invoices",
            Payload(customerId, date, [Line("Jasa", 1m, 100.123m, PendapatanCoa)]), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/sales/invoices",
            Payload(customerId, date, [Line("Jasa", 1m, 100m, PendapatanCoa, 100.01m)]),
            HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/sales/invoices",
            Payload(customerId, date, validLines, discountAmount: 100.01m), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/sales/invoices",
            Payload(customerId, date, [Line("Jasa", 1m, 100m, BebanCoa)]), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/sales/invoices",
            Payload(customerId, date, [Line("Jasa", 1m, 100m, Guid.NewGuid())]), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/sales/invoices",
            Payload(customerId, date, [Line("Jasa", 1m, 100m, await HeaderAccountIdAsync())]),
            HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/sales/invoices",
            Payload(customerId, date, validLines, dueDate: date.AddDays(-1)), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/sales/invoices",
            Payload(customerId, date, validLines, referenceNumber: new string('X', 101)),
            HttpStatusCode.BadRequest);

        var inactive = await CreateCustomerAsync("CUS-SI02", "PT Nonaktif Faktur", PiutangCoa);
        await PostAndGetDataAsync($"/api/v1/customers/{inactive}/status", new { isActive = false },
            HttpStatusCode.OK, new HttpMethod("PATCH"));
        var blocked = await ExpectMessageAsync("/api/v1/sales/invoices",
            Payload(inactive, date, validLines), HttpStatusCode.BadRequest);
        Assert.Contains("nonaktif", blocked);
    }

    [Fact]
    public async Task SalesInvoice_Post_MembuatSatuPiutangDanJurnalMultiBaris()
    {
        var customerId = await CreateCustomerAsync("CUS-SP01", "PT Posting Faktur", PiutangCoa);
        var created = await CreateSalesInvoiceAsync(customerId, new DateOnly(2026, 1, 15),
            [
                Line("Jasa konsultasi", 1m, 100m, PendapatanJasaCoa),
                Line("Barang pendukung", 1m, 50m, PendapatanBarangCoa)
            ], discountAmount: 10m);
        var id = Id(created);
        var journalCountBefore = await JournalCountAsync();

        var posted = await PostSalesInvoiceAsync(id);
        Assert.Equal("Posted", posted.GetProperty("status").GetString());
        Assert.Equal("Unpaid", posted.GetProperty("paymentStatus").GetString());
        Assert.Equal(140m, DecimalOf(posted, "totalAmount"));
        Assert.Equal(140m, DecimalOf(posted, "outstandingAmount"));
        Assert.Matches(@"^AR-2026-\d{6}$", posted.GetProperty("receivableNumber").GetString());
        Assert.Matches(@"^JV-2026-\d{6}$", posted.GetProperty("journalNumber").GetString());
        Assert.NotNull(posted.GetProperty("postedAt").GetString());

        var receivableId = Guid.Parse(posted.GetProperty("receivableId").GetString()!);
        var journalId = Guid.Parse(posted.GetProperty("journalId").GetString()!);
        var journal = await GetAsync($"/api/v1/journals/{journalId}");
        Assert.Equal(140m, DecimalOf(journal, "totalDebit"));
        Assert.Equal(140m, DecimalOf(journal, "totalCredit"));
        var journalLines = journal.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(3, journalLines.Count);
        var debit = journalLines.Single(x => DecimalOf(x, "debit") > 0m);
        Assert.Equal("1104", debit.GetProperty("accountCode").GetString());
        Assert.Equal(140m, DecimalOf(debit, "debit"));
        var credits = journalLines.Where(x => DecimalOf(x, "credit") > 0m)
            .ToDictionary(x => x.GetProperty("accountCode").GetString()!, x => DecimalOf(x, "credit"));
        Assert.Equal(93.33m, credits["4002"]);
        Assert.Equal(46.67m, credits["4003"]);

        var receivable = await GetAsync($"/api/v1/receivables/{receivableId}");
        Assert.Equal(140m, DecimalOf(receivable, "originalAmount"));
        Assert.Equal(140m, DecimalOf(receivable, "outstandingAmount"));
        Assert.Equal("4002", receivable.GetProperty("counterpartCode").GetString());
        Assert.Equal(journalId, Guid.Parse(receivable.GetProperty("journalId").GetString()!));

        var counts = await WithDbAsync(async db => new
        {
            LinkedReceivables = await db.Receivables.CountAsync(x => x.Id == receivableId),
            Journals = await db.JournalEntries.CountAsync(x => x.Id == journalId),
            JournalLines = await db.JournalLines.CountAsync(x => x.JournalEntryId == journalId),
            LinkedInvoices = await db.SalesInvoices.CountAsync(x => x.Id == id &&
                x.ReceivableId == receivableId && x.JournalEntryId == journalId)
        });
        Assert.Equal(1, counts.LinkedReceivables);
        Assert.Equal(1, counts.Journals);
        Assert.Equal(3, counts.JournalLines);
        Assert.Equal(1, counts.LinkedInvoices);
        Assert.Equal(journalCountBefore + 1, await JournalCountAsync());

        Assert.Equal(new[] { "SalesInvoiceCreated", "SalesInvoicePosted" },
            await AuditActionsAsync("SalesInvoice", id));
        var receivableActions = await AuditActionsAsync("Receivable", receivableId);
        Assert.Equal(2, receivableActions.Count);
        Assert.Contains("ReceivableCreated", receivableActions);
        Assert.Contains("ReceivablePosted", receivableActions);
        var journalActions = await AuditActionsAsync("JournalEntry", journalId);
        Assert.Equal(2, journalActions.Count);
        Assert.Contains("JournalCreated", journalActions);
        Assert.Contains("JournalPosted", journalActions);

        var conflict = await ExpectMessageAsync($"/api/v1/sales/invoices/{id}/post", null,
            HttpStatusCode.Conflict);
        Assert.Equal("Hanya faktur penjualan Draft yang dapat diposting.", conflict);
        Assert.Equal(journalCountBefore + 1, await JournalCountAsync());

        var immutable = await ExpectMessageAsync($"/api/v1/sales/invoices/{id}",
            Payload(customerId, new DateOnly(2026, 1, 15),
                [Line("Ubah", 1m, 100m, PendapatanCoa)]), HttpStatusCode.Conflict, HttpMethod.Put);
        Assert.Contains("Draft", immutable);
    }

    [Fact]
    public async Task SalesInvoice_Post_MenolakPeriodeTertutup()
    {
        var customerId = await CreateCustomerAsync("CUS-SC01", "PT Tertutup Faktur", PiutangCoa);
        var created = await CreateSalesInvoiceAsync(customerId, new DateOnly(2025, 10, 15),
            [Line("Jasa", 1m, 500m, PendapatanCoa)]);
        var blocked = await ExpectMessageAsync($"/api/v1/sales/invoices/{Id(created)}/post", null,
            HttpStatusCode.BadRequest);
        Assert.Contains("Open", blocked);
    }

    [Fact]
    public async Task SalesInvoice_Reverse_MenukarJurnalDanMencatatAudit()
    {
        var customerId = await CreateCustomerAsync("CUS-SR01", "PT Reverse Faktur", PiutangCoa);
        var posted = await PostSalesInvoiceAsync(Id(await CreateSalesInvoiceAsync(customerId,
            new DateOnly(2026, 1, 15), [Line("Jasa", 1m, 300m, PendapatanCoa)])));
        var id = Id(posted);
        var originalJournalId = Guid.Parse(posted.GetProperty("journalId").GetString()!);
        var receivableId = Guid.Parse(posted.GetProperty("receivableId").GetString()!);

        var reversed = await PostAndGetDataAsync($"/api/v1/sales/invoices/{id}/reverse",
            new { reversalDate = (DateOnly?)null });
        Assert.Equal("Reversed", reversed.GetProperty("status").GetString());
        Assert.Equal("Unpaid", reversed.GetProperty("paymentStatus").GetString());
        Assert.Equal(0m, DecimalOf(reversed, "outstandingAmount"));
        Assert.NotNull(reversed.GetProperty("reversedAt").GetString());
        var reversalJournalId = Guid.Parse(reversed.GetProperty("reversalJournalId").GetString()!);
        Assert.NotEqual(originalJournalId, reversalJournalId);

        var reversalJournal = await GetAsync($"/api/v1/journals/{reversalJournalId}");
        AssertJournalSides(reversalJournal, "4001", "1104", 300m);
        var original = await GetAsync($"/api/v1/journals/{originalJournalId}");
        Assert.Equal("Reversed", original.GetProperty("status").GetString());
        var receivable = await GetAsync($"/api/v1/receivables/{receivableId}");
        Assert.Equal("Reversed", receivable.GetProperty("status").GetString());
        Assert.Equal(0m, DecimalOf(receivable, "outstandingAmount"));

        Assert.Equal(new[] { "SalesInvoiceCreated", "SalesInvoicePosted", "SalesInvoiceReversed" },
            await AuditActionsAsync("SalesInvoice", id));
        var reversalActions = await AuditActionsAsync("JournalEntry", reversalJournalId);
        Assert.Contains("JournalCreated", reversalActions);
        var again = await ExpectMessageAsync($"/api/v1/sales/invoices/{id}/reverse",
            new { reversalDate = (DateOnly?)null }, HttpStatusCode.Conflict);
        Assert.Contains("sudah pernah", again);
    }

    [Fact]
    public async Task SalesInvoice_PaymentStatus_MengikutiARDanReversalDitolakSaatAdaAlokasi()
    {
        var customerId = await CreateCustomerAsync("CUS-SPAY01", "PT Pembayaran Faktur", PiutangCoa);
        var posted = await PostSalesInvoiceAsync(Id(await CreateSalesInvoiceAsync(customerId,
            new DateOnly(2026, 1, 15), [Line("Jasa", 1m, 100m, PendapatanCoa)])));
        var id = Id(posted);
        var receivableId = Guid.Parse(posted.GetProperty("receivableId").GetString()!);
        var firstCashId = await PostNewCashReceiptAsync(50m, new DateOnly(2026, 1, 16));

        await AllocateAsync(PaymentKind.Cash, firstCashId, receivableId, customerId, 50m);
        var partial = await GetAsync($"/api/v1/sales/invoices/{id}");
        Assert.Equal("PartiallyPaid", partial.GetProperty("paymentStatus").GetString());
        Assert.Equal(50m, DecimalOf(partial, "outstandingAmount"));
        var arPartial = await GetAsync($"/api/v1/receivables/{receivableId}");
        Assert.Equal("PartiallyPaid", arPartial.GetProperty("status").GetString());

        var blocked = await ExpectMessageAsync($"/api/v1/sales/invoices/{id}/reverse",
            new { reversalDate = (DateOnly?)null }, HttpStatusCode.Conflict);
        Assert.Contains("alokasi pembayaran", blocked);

        // Satu transaksi kas hanya boleh dialokasikan sekali ke piutang yang sama; pelunasan
        // memakai transaksi kas kedua lewat mekanisme pembayaran Phase 6/7 yang sama.
        var secondCashId = await PostNewCashReceiptAsync(50m, new DateOnly(2026, 1, 17));
        await AllocateAsync(PaymentKind.Cash, secondCashId, receivableId, customerId, 50m);
        var paid = await GetAsync($"/api/v1/sales/invoices/{id}");
        Assert.Equal("Paid", paid.GetProperty("paymentStatus").GetString());
        Assert.Equal(0m, DecimalOf(paid, "outstandingAmount"));
        var arPaid = await GetAsync($"/api/v1/receivables/{receivableId}");
        Assert.Equal("Paid", arPaid.GetProperty("status").GetString());

        // Alokasi sendiri tidak membuat jurnal tambahan.
        var journalCount = await JournalCountAsync();
        Assert.Equal(3, journalCount); // jurnal faktur + dua jurnal kas
    }

    [Fact]
    public async Task SalesInvoice_ConcurrentPost_HanyaSatuBerhasil()
    {
        var customerId = await CreateCustomerAsync("CUS-SCON01", "PT Concurrent Faktur", PiutangCoa);
        var created = await CreateSalesInvoiceAsync(customerId, new DateOnly(2026, 1, 15),
            [Line("Jasa", 1m, 100m, PendapatanCoa)]);
        var id = Id(created);

        var responses = await Task.WhenAll(
            SendWithCsrfAsync($"/api/v1/sales/invoices/{id}/post"),
            SendWithCsrfAsync($"/api/v1/sales/invoices/{id}/post"));
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        foreach (var response in responses) response.Dispose();

        var counts = await WithDbAsync(async db => new
        {
            Receivables = await db.Receivables.CountAsync(x => x.ReferenceNumber ==
                created.GetProperty("invoiceNumber").GetString()),
            Journals = await db.JournalEntries.CountAsync(x => x.ReferenceNumber ==
                created.GetProperty("invoiceNumber").GetString())
        });
        Assert.Equal(1, counts.Receivables);
        Assert.Equal(1, counts.Journals);
    }

    [Fact]
    public async Task SalesInvoice_List_FilterStatusPembayaranPihakTanggalDanPaginasi()
    {
        var customerA = await CreateCustomerAsync("CUS-SL01", "PT Daftar A", PiutangCoa);
        var customerB = await CreateCustomerAsync("CUS-SL02", "PT Daftar B", PiutangCoa);
        var january = await PostSalesInvoiceAsync(Id(await CreateSalesInvoiceAsync(customerA,
            new DateOnly(2026, 1, 10), [Line("Jasa A1", 1m, 100m, PendapatanCoa)])));
        var february = await PostSalesInvoiceAsync(Id(await CreateSalesInvoiceAsync(customerA,
            new DateOnly(2026, 2, 10), [Line("Jasa A2", 1m, 200m, PendapatanCoa)])));
        var draft = await CreateSalesInvoiceAsync(customerB, new DateOnly(2026, 1, 20),
            [Line("Draft B", 1m, 300m, PendapatanCoa)]);

        var receivableId = Guid.Parse(january.GetProperty("receivableId").GetString()!);
        var cashId = await PostNewCashReceiptAsync(100m, new DateOnly(2026, 1, 11));
        await AllocateAsync(PaymentKind.Cash, cashId, receivableId, customerA, 100m);

        var draftOnly = await GetAsync($"/api/v1/sales/invoices?status=Draft&customerId={customerB}");
        Assert.Equal(1, draftOnly.GetProperty("total").GetInt32());
        Assert.Equal(Id(draft), Guid.Parse(draftOnly.GetProperty("items")[0]
            .GetProperty("id").GetString()!));

        var paid = await GetAsync("/api/v1/sales/invoices?paymentStatus=Paid");
        Assert.Equal(1, paid.GetProperty("total").GetInt32());
        Assert.Equal(january.GetProperty("invoiceNumber").GetString(),
            paid.GetProperty("items")[0].GetProperty("invoiceNumber").GetString());
        Assert.Equal("Paid", paid.GetProperty("items")[0].GetProperty("paymentStatus").GetString());

        var unpaid = await GetAsync("/api/v1/sales/invoices?paymentStatus=Unpaid");
        Assert.Equal(2, unpaid.GetProperty("total").GetInt32());
        Assert.Contains(unpaid.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetString() == Id(february).ToString());

        var filteredDate = await GetAsync("/api/v1/sales/invoices?startDate=2026-02-01");
        Assert.Equal(1, filteredDate.GetProperty("total").GetInt32());
        Assert.Equal(Id(february), Guid.Parse(filteredDate.GetProperty("items")[0]
            .GetProperty("id").GetString()!));

        var paged = await GetAsync("/api/v1/sales/invoices?page=1&pageSize=1");
        Assert.Equal(3, paged.GetProperty("total").GetInt32());
        Assert.Equal(1, paged.GetProperty("items").GetArrayLength());

        var search = await GetAsync($"/api/v1/sales/invoices?search={Uri.EscapeDataString("CUS-SL01")}");
        Assert.Equal(2, search.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task SalesInvoice_ConstraintDatabase_MenolakStatusDiLuarRentang()
    {
        var customerId = await CreateCustomerAsync("CUS-SCHK01", "PT Constraint Faktur", PiutangCoa);
        var created = await CreateSalesInvoiceAsync(customerId, new DateOnly(2026, 1, 15),
            [Line("Jasa", 1m, 100m, PendapatanCoa)]);
        var id = Id(created);

        var exception = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => WithDbAsync(db =>
            db.Database.ExecuteSqlAsync(
                $"UPDATE \"SalesInvoices\" SET \"Status\" = 9 WHERE \"Id\" = {id}")));
        Assert.Equal("23514", exception.SqlState);
        Assert.Contains("CK_SalesInvoices_Status", exception.ConstraintName);
    }
}
