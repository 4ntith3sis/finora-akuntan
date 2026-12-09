using System.Net;
using System.Text.Json;
using Finora.Domain;
using Finora.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Finora.IntegrationTests;

/// <summary>
/// Phase 8 §15.8 — Faktur pembelian: Draft tanpa GL, nomor PI immutable, posting atomik yang
/// membuat tepat satu Payable + satu jurnal multi-baris (debit beban/aset per baris / credit
/// utang), keunikan nomor faktur pemasok per pemasok, integrasi pembayaran/AP, reversal,
/// otorisasi, audit, periode fiskal, dan idempotensi posting bersamaan.
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase8PurchaseInvoiceTests : Phase7TestBase
{
    private static readonly string PiPattern = @"^PI-2026-\d{6}$";

    private static object Line(string description, decimal quantity, decimal unitPrice, Guid accountId,
        decimal discountAmount = 0m, string? unit = null) => new
    {
        description,
        quantity,
        unit,
        unitPrice,
        discountAmount,
        accountId
    };

    private static object Payload(Guid supplierId, DateOnly invoiceDate, object[] lines,
        decimal discountAmount = 0m, DateOnly? dueDate = null, Guid? payableAccountId = null,
        string description = "Faktur pembelian", string? referenceNumber = null,
        string? supplierInvoiceReference = null) => new
    {
        supplierId,
        supplierInvoiceReference,
        invoiceDate,
        dueDate,
        description,
        referenceNumber,
        discountAmount,
        payableAccountId,
        lines
    };

    private static Guid Id(JsonElement data) => Guid.Parse(data.GetProperty("id").GetString()!);

    [Fact]
    public async Task PurchaseInvoice_Anonim_Ditolak401()
    {
        using var list = await SendAnonAsync("/api/v1/purchases/invoices", method: HttpMethod.Get);
        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        using var create = await SendAnonAsync("/api/v1/purchases/invoices",
            Payload(Guid.NewGuid(), new DateOnly(2026, 1, 10),
                [Line("Beban", 1m, 100m, BebanCoa)]));
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);
    }

    [Fact]
    public async Task PurchaseInvoice_Viewer_HanyaBaca()
    {
        var supplierId = await CreateSupplierAsync("SUP-PV01", "PT Viewer Pembelian", UtangCoa);
        await LoginAsAsync(ViewerEmail);
        using var list = await SendWithCsrfAsync("/api/v1/purchases/invoices", method: HttpMethod.Get);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        await ExpectStatusAsync("/api/v1/purchases/invoices",
            Payload(supplierId, new DateOnly(2026, 1, 10), [Line("Beban", 1m, 100m, BebanCoa)]),
            HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"/api/v1/purchases/invoices/{Guid.NewGuid()}/post", null,
            HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"/api/v1/purchases/invoices/{Guid.NewGuid()}/reverse", null,
            HttpStatusCode.Forbidden);
        await LoginAsAsync(AdminEmail);
    }

    [Fact]
    public async Task PurchaseInvoice_CreateDraft_NomorDueDateSupplierReferenceDanUpdate()
    {
        var supplierId = await CreateSupplierAsync("SUP-PD01", "PT Draft Pembelian", UtangCoa,
            paymentTermsDays: 14);
        var created = await CreatePurchaseInvoiceAsync(supplierId, new DateOnly(2026, 1, 15),
            [
                Line("Listrik", 2m, 100m, BebanListrikCoa),
                Line("Peralatan", 1m, 50m, PeralatanCoa)
            ], discountAmount: 10m, supplierInvoiceReference: "SUP/INV/001");
        var id = Id(created);

        Assert.Matches(PiPattern, created.GetProperty("invoiceNumber").GetString());
        Assert.Equal("Draft", created.GetProperty("status").GetString());
        Assert.Equal("Unpaid", created.GetProperty("paymentStatus").GetString());
        Assert.Equal("SUP/INV/001", created.GetProperty("supplierInvoiceReference").GetString());
        Assert.Equal(new DateOnly(2026, 1, 29),
            DateOnly.Parse(created.GetProperty("dueDate").GetString()!));
        Assert.Equal(250m, DecimalOf(created, "subtotal"));
        Assert.Equal(240m, DecimalOf(created, "totalAmount"));
        Assert.Equal(0m, DecimalOf(created, "outstandingAmount"));
        Assert.Equal(JsonValueKind.Null, created.GetProperty("payableId").ValueKind);
        Assert.Equal(JsonValueKind.Null, created.GetProperty("journalId").ValueKind);
        Assert.Equal("5002", created.GetProperty("lines")[0].GetProperty("accountCode").GetString());
        Assert.Equal("1201", created.GetProperty("lines")[1].GetProperty("accountCode").GetString());

        var counts = await WithDbAsync(async db => new
        {
            Journals = await db.JournalEntries.CountAsync(),
            Payables = await db.Payables.CountAsync()
        });
        Assert.Equal(0, counts.Journals);
        Assert.Equal(0, counts.Payables);
        Assert.Equal(new[] { "PurchaseInvoiceCreated" }, await AuditActionsAsync("PurchaseInvoice", id));

        var updated = await PostAndGetDataAsync($"/api/v1/purchases/invoices/{id}", Payload(
            supplierId, new DateOnly(2026, 1, 15),
            [Line("Listrik diperbarui", 3m, 100m, BebanListrikCoa)],
            discountAmount: 20m, supplierInvoiceReference: "SUP/INV/001"), HttpStatusCode.OK,
            HttpMethod.Put);
        Assert.Equal(created.GetProperty("invoiceNumber").GetString(),
            updated.GetProperty("invoiceNumber").GetString());
        Assert.Equal(280m, DecimalOf(updated, "totalAmount"));
        Assert.Equal(new[] { "PurchaseInvoiceCreated", "PurchaseInvoiceUpdated" },
            await AuditActionsAsync("PurchaseInvoice", id));
    }

    [Fact]
    public async Task PurchaseInvoice_Create_MenolakInputTidakValid()
    {
        var supplierId = await CreateSupplierAsync("SUP-PI01", "PT Invalid Pembelian", UtangCoa);
        var date = new DateOnly(2026, 1, 15);
        var validLines = new[] { Line("Beban", 1m, 100m, BebanCoa) };

        await ExpectMessageAsync("/api/v1/purchases/invoices",
            Payload(Guid.NewGuid(), date, validLines), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/purchases/invoices",
            Payload(supplierId, date, validLines, description: "  "), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/purchases/invoices",
            Payload(supplierId, date, []), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/purchases/invoices",
            Payload(supplierId, date, [Line("Beban", 0m, 100m, BebanCoa)]), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/purchases/invoices",
            Payload(supplierId, date, [Line("Beban", 1m, -1m, BebanCoa)]), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/purchases/invoices",
            Payload(supplierId, date, [Line("Beban", 1m, 100.123m, BebanCoa)]),
            HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/purchases/invoices",
            Payload(supplierId, date, [Line("Beban", 1m, 100m, BebanCoa, 100.01m)]),
            HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/purchases/invoices",
            Payload(supplierId, date, validLines, discountAmount: 100.01m), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/purchases/invoices",
            Payload(supplierId, date, [Line("Pendapatan", 1m, 100m, PendapatanCoa)]),
            HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/purchases/invoices",
            Payload(supplierId, date, [Line("Beban", 1m, 100m, Guid.NewGuid())]), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/purchases/invoices",
            Payload(supplierId, date, [Line("Beban", 1m, 100m, await HeaderAccountIdAsync())]),
            HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/purchases/invoices",
            Payload(supplierId, date, validLines, dueDate: date.AddDays(-1)), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/purchases/invoices",
            Payload(supplierId, date, validLines, supplierInvoiceReference: new string('X', 101)),
            HttpStatusCode.BadRequest);

        var inactive = await CreateSupplierAsync("SUP-PI02", "PT Nonaktif Pembelian", UtangCoa);
        await PostAndGetDataAsync($"/api/v1/suppliers/{inactive}/status", new { isActive = false },
            HttpStatusCode.OK, new HttpMethod("PATCH"));
        var blocked = await ExpectMessageAsync("/api/v1/purchases/invoices",
            Payload(inactive, date, validLines), HttpStatusCode.BadRequest);
        Assert.Contains("nonaktif", blocked);
    }

    [Fact]
    public async Task PurchaseInvoice_SupplierReference_UnikPerPemasok()
    {
        var supplierId = await CreateSupplierAsync("SUP-PR01", "PT Referensi Pembelian", UtangCoa);
        var otherSupplier = await CreateSupplierAsync("SUP-PR02", "PT Referensi Lain", UtangCoa);
        var date = new DateOnly(2026, 1, 15);
        var line = new[] { Line("Beban", 1m, 100m, BebanCoa) };

        var first = await CreatePurchaseInvoiceAsync(supplierId, date, line,
            supplierInvoiceReference: "SUP/INV/100");
        var duplicate = await ExpectMessageAsync("/api/v1/purchases/invoices",
            Payload(supplierId, date, line, supplierInvoiceReference: "SUP/INV/100"),
            HttpStatusCode.Conflict);
        Assert.Contains("sudah tercatat", duplicate);

        // Nomor sama pada pemasok berbeda diizinkan.
        await CreatePurchaseInvoiceAsync(otherSupplier, date, line,
            supplierInvoiceReference: "SUP/INV/100");

        // Banyak faktur tanpa nomor pemasok diizinkan.
        await CreatePurchaseInvoiceAsync(supplierId, date, line, supplierInvoiceReference: null);
        await CreatePurchaseInvoiceAsync(supplierId, date, line, supplierInvoiceReference: null);

        // Update Draft tidak boleh menabrak nomor pemasok milik faktur lain.
        var other = await CreatePurchaseInvoiceAsync(supplierId, date, line,
            supplierInvoiceReference: "SUP/INV/200");
        var conflict = await ExpectMessageAsync($"/api/v1/purchases/invoices/{Id(other)}",
            Payload(supplierId, date, line, supplierInvoiceReference: "SUP/INV/100"),
            HttpStatusCode.Conflict, HttpMethod.Put);
        Assert.Contains("sudah tercatat", conflict);
        Assert.Equal("SUP/INV/200", (await GetAsync($"/api/v1/purchases/invoices/{Id(other)}"))
            .GetProperty("supplierInvoiceReference").GetString());
        Assert.Equal("SUP/INV/100", (await GetAsync($"/api/v1/purchases/invoices/{Id(first)}"))
            .GetProperty("supplierInvoiceReference").GetString());
    }

    [Fact]
    public async Task PurchaseInvoice_Post_MembuatSatuPayableDanJurnalMultiBaris()
    {
        var supplierId = await CreateSupplierAsync("SUP-PP01", "PT Posting Pembelian", UtangCoa);
        var created = await CreatePurchaseInvoiceAsync(supplierId, new DateOnly(2026, 1, 15),
            [
                Line("Listrik", 1m, 100m, BebanListrikCoa),
                Line("Peralatan", 1m, 50m, PeralatanCoa)
            ], discountAmount: 10m);
        var id = Id(created);
        var journalCountBefore = await JournalCountAsync();

        var posted = await PostPurchaseInvoiceAsync(id);
        Assert.Equal("Posted", posted.GetProperty("status").GetString());
        Assert.Equal("Unpaid", posted.GetProperty("paymentStatus").GetString());
        Assert.Equal(140m, DecimalOf(posted, "totalAmount"));
        Assert.Equal(140m, DecimalOf(posted, "outstandingAmount"));
        Assert.Matches(@"^AP-2026-\d{6}$", posted.GetProperty("payableNumber").GetString());
        Assert.Matches(@"^JV-2026-\d{6}$", posted.GetProperty("journalNumber").GetString());

        var payableId = Guid.Parse(posted.GetProperty("payableId").GetString()!);
        var journalId = Guid.Parse(posted.GetProperty("journalId").GetString()!);
        var journal = await GetAsync($"/api/v1/journals/{journalId}");
        Assert.Equal(140m, DecimalOf(journal, "totalDebit"));
        Assert.Equal(140m, DecimalOf(journal, "totalCredit"));
        var journalLines = journal.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(3, journalLines.Count);
        var credit = journalLines.Single(x => DecimalOf(x, "credit") > 0m);
        Assert.Equal("2101", credit.GetProperty("accountCode").GetString());
        Assert.Equal(140m, DecimalOf(credit, "credit"));
        var debits = journalLines.Where(x => DecimalOf(x, "debit") > 0m)
            .ToDictionary(x => x.GetProperty("accountCode").GetString()!, x => DecimalOf(x, "debit"));
        Assert.Equal(93.33m, debits["5002"]);
        Assert.Equal(46.67m, debits["1201"]);

        var payable = await GetAsync($"/api/v1/payables/{payableId}");
        Assert.Equal(140m, DecimalOf(payable, "originalAmount"));
        Assert.Equal(140m, DecimalOf(payable, "outstandingAmount"));
        Assert.Equal("5002", payable.GetProperty("counterpartCode").GetString());

        var counts = await WithDbAsync(async db => new
        {
            Payables = await db.Payables.CountAsync(x => x.Id == payableId),
            Journals = await db.JournalEntries.CountAsync(x => x.Id == journalId),
            JournalLines = await db.JournalLines.CountAsync(x => x.JournalEntryId == journalId),
            LinkedInvoices = await db.PurchaseInvoices.CountAsync(x => x.Id == id &&
                x.PayableId == payableId && x.JournalEntryId == journalId)
        });
        Assert.Equal(1, counts.Payables);
        Assert.Equal(1, counts.Journals);
        Assert.Equal(3, counts.JournalLines);
        Assert.Equal(1, counts.LinkedInvoices);
        Assert.Equal(journalCountBefore + 1, await JournalCountAsync());

        Assert.Equal(new[] { "PurchaseInvoiceCreated", "PurchaseInvoicePosted" },
            await AuditActionsAsync("PurchaseInvoice", id));
        var payableActions = await AuditActionsAsync("Payable", payableId);
        Assert.Equal(2, payableActions.Count);
        Assert.Contains("PayableCreated", payableActions);
        Assert.Contains("PayablePosted", payableActions);

        var conflict = await ExpectMessageAsync($"/api/v1/purchases/invoices/{id}/post", null,
            HttpStatusCode.Conflict);
        Assert.Equal("Hanya faktur pembelian Draft yang dapat diposting.", conflict);
        Assert.Equal(journalCountBefore + 1, await JournalCountAsync());
    }

    [Fact]
    public async Task PurchaseInvoice_Post_MenolakPeriodeTertutup()
    {
        var supplierId = await CreateSupplierAsync("SUP-PC01", "PT Tertutup Pembelian", UtangCoa);
        var created = await CreatePurchaseInvoiceAsync(supplierId, new DateOnly(2025, 10, 15),
            [Line("Beban", 1m, 500m, BebanCoa)]);
        var blocked = await ExpectMessageAsync($"/api/v1/purchases/invoices/{Id(created)}/post", null,
            HttpStatusCode.BadRequest);
        Assert.Contains("Open", blocked);
    }

    [Fact]
    public async Task PurchaseInvoice_Reverse_PaymentStatusDanGuardAlokasi()
    {
        var supplierId = await CreateSupplierAsync("SUP-PRVS01", "PT Reverse Pembelian", UtangCoa);
        var posted = await PostPurchaseInvoiceAsync(Id(await CreatePurchaseInvoiceAsync(supplierId,
            new DateOnly(2026, 1, 15), [Line("Beban", 1m, 100m, BebanCoa)])));
        var id = Id(posted);
        var payableId = Guid.Parse(posted.GetProperty("payableId").GetString()!);
        var firstPayment = await CreateCashPaymentAsync(50m, new DateOnly(2026, 1, 16), UtangCoa);
        var firstCashId = IdOf(await PostCashAsync(IdOf(firstPayment)));

        await AllocateAsync(PaymentKind.Cash, firstCashId, payableId, supplierId, 50m,
            isReceivable: false);
        var partial = await GetAsync($"/api/v1/purchases/invoices/{id}");
        Assert.Equal("PartiallyPaid", partial.GetProperty("paymentStatus").GetString());
        Assert.Equal(50m, DecimalOf(partial, "outstandingAmount"));
        var blocked = await ExpectMessageAsync($"/api/v1/purchases/invoices/{id}/reverse",
            new { reversalDate = (DateOnly?)null }, HttpStatusCode.Conflict);
        Assert.Contains("alokasi pembayaran", blocked);

        // Pelunasan memakai transaksi kas kedua (satu pembayaran tidak boleh dialokasikan
        // dua kali ke utang yang sama).
        var secondPayment = await CreateCashPaymentAsync(50m, new DateOnly(2026, 1, 17), UtangCoa);
        var secondCashId = IdOf(await PostCashAsync(IdOf(secondPayment)));
        await AllocateAsync(PaymentKind.Cash, secondCashId, payableId, supplierId, 50m,
            isReceivable: false);
        var paid = await GetAsync($"/api/v1/purchases/invoices/{id}");
        Assert.Equal("Paid", paid.GetProperty("paymentStatus").GetString());
        Assert.Equal(0m, DecimalOf(paid, "outstandingAmount"));
        Assert.Equal(3, await JournalCountAsync()); // faktur + dua transaksi kas
    }

    [Fact]
    public async Task PurchaseInvoice_Reverse_MenukarJurnalDanMencatatAudit()
    {
        var supplierId = await CreateSupplierAsync("SUP-PR01B", "PT Reverse Jurnal Pembelian", UtangCoa);
        var posted = await PostPurchaseInvoiceAsync(Id(await CreatePurchaseInvoiceAsync(supplierId,
            new DateOnly(2026, 1, 15), [Line("Beban", 1m, 300m, BebanCoa)])));
        var id = Id(posted);
        var originalJournalId = Guid.Parse(posted.GetProperty("journalId").GetString()!);
        var payableId = Guid.Parse(posted.GetProperty("payableId").GetString()!);

        var reversed = await PostAndGetDataAsync($"/api/v1/purchases/invoices/{id}/reverse",
            new { reversalDate = (DateOnly?)null });
        Assert.Equal("Reversed", reversed.GetProperty("status").GetString());
        Assert.Equal("Unpaid", reversed.GetProperty("paymentStatus").GetString());
        Assert.Equal(0m, DecimalOf(reversed, "outstandingAmount"));
        var reversalJournalId = Guid.Parse(reversed.GetProperty("reversalJournalId").GetString()!);
        var reversalJournal = await GetAsync($"/api/v1/journals/{reversalJournalId}");
        AssertJournalSides(reversalJournal, "2101", "5001", 300m);
        var original = await GetAsync($"/api/v1/journals/{originalJournalId}");
        Assert.Equal("Reversed", original.GetProperty("status").GetString());
        var payable = await GetAsync($"/api/v1/payables/{payableId}");
        Assert.Equal("Reversed", payable.GetProperty("status").GetString());

        Assert.Equal(new[] { "PurchaseInvoiceCreated", "PurchaseInvoicePosted", "PurchaseInvoiceReversed" },
            await AuditActionsAsync("PurchaseInvoice", id));
        var again = await ExpectMessageAsync($"/api/v1/purchases/invoices/{id}/reverse",
            new { reversalDate = (DateOnly?)null }, HttpStatusCode.Conflict);
        Assert.Contains("sudah pernah", again);
    }

    [Fact]
    public async Task PurchaseInvoice_List_FilterStatusPembayaranDanPemasok()
    {
        var supplierA = await CreateSupplierAsync("SUP-PL01", "PT Daftar Beli A", UtangCoa);
        var supplierB = await CreateSupplierAsync("SUP-PL02", "PT Daftar Beli B", UtangCoa);
        var posted = await PostPurchaseInvoiceAsync(Id(await CreatePurchaseInvoiceAsync(supplierA,
            new DateOnly(2026, 1, 10), [Line("Beban A1", 1m, 150m, BebanCoa)],
            supplierInvoiceReference: "SUP/LIST/001")));
        await CreatePurchaseInvoiceAsync(supplierB, new DateOnly(2026, 1, 20),
            [Line("Draft B", 1m, 300m, BebanCoa)], supplierInvoiceReference: "SUP/LIST/002");

        var payableId = Guid.Parse(posted.GetProperty("payableId").GetString()!);
        var payment = await CreateCashPaymentAsync(50m, new DateOnly(2026, 1, 11), UtangCoa);
        var cashId = IdOf(await PostCashAsync(IdOf(payment)));
        await AllocateAsync(PaymentKind.Cash, cashId, payableId, supplierA, 50m, isReceivable: false);

        var partial = await GetAsync("/api/v1/purchases/invoices?paymentStatus=PartiallyPaid");
        Assert.Equal(1, partial.GetProperty("total").GetInt32());
        Assert.Equal("PartiallyPaid", partial.GetProperty("items")[0]
            .GetProperty("paymentStatus").GetString());
        Assert.Equal(100m, DecimalOf(partial.GetProperty("items")[0], "outstandingAmount"));

        var draft = await GetAsync($"/api/v1/purchases/invoices?status=Draft&supplierId={supplierB}");
        Assert.Equal(1, draft.GetProperty("total").GetInt32());
        Assert.Equal("SUP/LIST/002", draft.GetProperty("items")[0]
            .GetProperty("supplierInvoiceReference").GetString());

        var search = await GetAsync(
            $"/api/v1/purchases/invoices?search={Uri.EscapeDataString("SUP/LIST/001")}");
        Assert.Equal(1, search.GetProperty("total").GetInt32());
        Assert.Equal(Id(posted), Guid.Parse(search.GetProperty("items")[0]
            .GetProperty("id").GetString()!));
    }

    [Fact]
    public async Task PurchaseInvoice_ConcurrentPost_HanyaSatuBerhasil()
    {
        var supplierId = await CreateSupplierAsync("SUP-PCON01", "PT Concurrent Pembelian", UtangCoa);
        var created = await CreatePurchaseInvoiceAsync(supplierId, new DateOnly(2026, 1, 15),
            [Line("Beban", 1m, 100m, BebanCoa)]);
        var id = Id(created);

        var responses = await Task.WhenAll(
            SendWithCsrfAsync($"/api/v1/purchases/invoices/{id}/post"),
            SendWithCsrfAsync($"/api/v1/purchases/invoices/{id}/post"));
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        foreach (var response in responses) response.Dispose();

        var invoiceNumber = created.GetProperty("invoiceNumber").GetString();
        var counts = await WithDbAsync(async db => new
        {
            Payables = await db.Payables.CountAsync(x => x.ReferenceNumber == invoiceNumber),
            Journals = await db.JournalEntries.CountAsync(x => x.ReferenceNumber == invoiceNumber)
        });
        Assert.Equal(1, counts.Payables);
        Assert.Equal(1, counts.Journals);
    }
}
