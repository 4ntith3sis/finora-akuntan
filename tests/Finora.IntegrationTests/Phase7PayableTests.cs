using System.Net;
using System.Text.Json;

namespace Finora.IntegrationTests;

/// <summary>
/// Phase 7 §15.4 — Payable: cermin receivable. Draft dengan nomor AP &amp; default Due Date,
/// validasi pemasok/akun/periode, posting (Debit beban / Credit utang) + audit, guard
/// double-post &amp; periode tertutup, reversal yang menukar sisi jurnal, filter daftar,
/// serta otorisasi Viewer/anon.
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase7PayableTests : Phase7TestBase
{
    private object PayablePayload(Guid supplierId, decimal amount, DateOnly date,
        DateOnly? dueDate = null, Guid? payableAccountId = null, Guid? counterpartAccountId = null,
        string description = "Pembelian jasa") => new
    {
        supplierId,
        transactionDate = date,
        dueDate,
        description,
        referenceNumber = (string?)null,
        amount,
        payableAccountId,
        counterpartAccountId = counterpartAccountId ?? BebanCoa
    };

    [Fact]
    public async Task Payable_Anonim_Ditolak401()
    {
        using var list = await SendAnonAsync("/api/v1/payables", method: HttpMethod.Get);
        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        using var create = await SendAnonAsync("/api/v1/payables",
            PayablePayload(Guid.NewGuid(), 1_000m, new DateOnly(2026, 1, 10)));
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);
    }

    [Fact]
    public async Task Payable_Viewer_HanyaBaca()
    {
        var supplierId = await CreateSupplierAsync("SUP-V01", "PT Viewer Utang", UtangCoa);
        await LoginAsAsync(ViewerEmail);
        using var list = await SendWithCsrfAsync("/api/v1/payables", method: HttpMethod.Get);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        await ExpectStatusAsync("/api/v1/payables",
            PayablePayload(supplierId, 1_000m, new DateOnly(2026, 1, 10)), HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"/api/v1/payables/{Guid.NewGuid()}/post", null, HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"/api/v1/payables/{Guid.NewGuid()}/reverse", null, HttpStatusCode.Forbidden);
        await LoginAsAsync(AdminEmail);
    }

    [Fact]
    public async Task Payable_Create_MembuatDraftDenganNomorDanDefaultDueDate()
    {
        var supplierId = await CreateSupplierAsync("SUP-D01", "PT Draft Utang", UtangCoa, paymentTermsDays: 14);
        var data = await CreatePayableAsync(supplierId, 2_400_000m, new DateOnly(2026, 1, 15));
        var id = IdOf(data);

        Assert.Matches(ApNumberPattern, data.GetProperty("payableNumber").GetString());
        Assert.Equal("Draft", data.GetProperty("status").GetString());
        Assert.Equal(new DateOnly(2026, 1, 29),
            DateOnly.Parse(data.GetProperty("dueDate").GetString()!));
        Assert.Equal(2_400_000m, DecimalOf(data, "originalAmount"));
        Assert.Equal(2_400_000m, DecimalOf(data, "outstandingAmount"));
        Assert.Equal("2101", data.GetProperty("payableAccountCode").GetString());
        Assert.Equal("5001", data.GetProperty("counterpartCode").GetString());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("journalId").ValueKind);
        Assert.False(data.GetProperty("isOverdue").GetBoolean());
        Assert.Equal(new[] { "PayableCreated" }, await AuditActionsAsync("Payable", id));

        // Default tanpa syarat bayar = hari yang sama.
        var immediateSupplier = await CreateSupplierAsync("SUP-D03", "PT Bayar Kontan", UtangCoa, paymentTermsDays: 0);
        var immediate = await CreatePayableAsync(immediateSupplier, 100_000m, new DateOnly(2026, 2, 1));
        Assert.Equal(new DateOnly(2026, 2, 1),
            DateOnly.Parse(immediate.GetProperty("dueDate").GetString()!));
    }

    [Fact]
    public async Task Payable_Create_MenolakInputTidakValid()
    {
        var supplierId = await CreateSupplierAsync("SUP-I01", "PT Invalid Utang", UtangCoa);
        var date = new DateOnly(2026, 1, 15);

        await ExpectMessageAsync("/api/v1/payables",
            PayablePayload(Guid.NewGuid(), 1_000m, date), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/payables",
            PayablePayload(supplierId, 1_000m, date, description: " "), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/payables",
            PayablePayload(supplierId, 0m, date), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/payables",
            PayablePayload(supplierId, 1_000.999m, date), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/payables",
            PayablePayload(supplierId, 1_000m, date, dueDate: date.AddDays(-1)), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/payables",
            PayablePayload(supplierId, 1_000m, new DateOnly(2024, 5, 5)), HttpStatusCode.BadRequest);

        // Pemasok tanpa pemetaan akun + transaksi tanpa akun.
        var bare = await CreateSupplierAsync("SUP-I02", "PT Tanpa Pemetaan");
        var noAccount = await ExpectMessageAsync("/api/v1/payables",
            PayablePayload(bare, 1_000m, date), HttpStatusCode.BadRequest);
        Assert.Contains("wajib dipilih", noAccount);

        // Tipe akun salah (akun piutang/aset untuk utang).
        var wrongType = await ExpectMessageAsync("/api/v1/payables",
            PayablePayload(supplierId, 1_000m, date, payableAccountId: PiutangCoa), HttpStatusCode.BadRequest);
        Assert.Contains("Liabilitas", wrongType);

        await ExpectMessageAsync("/api/v1/payables",
            PayablePayload(supplierId, 1_000m, date, payableAccountId: Guid.NewGuid()),
            HttpStatusCode.BadRequest);
        var sameAccount = await ExpectMessageAsync("/api/v1/payables",
            PayablePayload(supplierId, 1_000m, date, counterpartAccountId: UtangCoa), HttpStatusCode.BadRequest);
        Assert.Equal("Akun lawan harus berbeda dari akun utang.", sameAccount);
        await ExpectMessageAsync("/api/v1/payables",
            PayablePayload(supplierId, 1_000m, date, counterpartAccountId: Guid.NewGuid()),
            HttpStatusCode.BadRequest);

        var inactive = await CreateSupplierAsync("SUP-I03", "PT Nonaktif", UtangCoa);
        await PostAndGetDataAsync($"/api/v1/suppliers/{inactive}/status", new { isActive = false },
            HttpStatusCode.OK, new HttpMethod("PATCH"));
        var blocked = await ExpectMessageAsync("/api/v1/payables",
            PayablePayload(inactive, 1_000m, date), HttpStatusCode.BadRequest);
        Assert.Contains("nonaktif", blocked);
    }

    [Fact]
    public async Task Payable_Post_MembuatJurnalDuaSisiDanAudit()
    {
        var supplierId = await CreateSupplierAsync("SUP-P01", "PT Posting Utang", UtangCoa);
        var created = await CreatePayableAsync(supplierId, 3_000_000m, new DateOnly(2026, 1, 15));
        var id = IdOf(created);

        var posted = await PostPayableAsync(id);
        Assert.Equal("Open", posted.GetProperty("status").GetString());
        Assert.Equal(3_000_000m, DecimalOf(posted, "outstandingAmount"));
        Assert.NotNull(posted.GetProperty("postedAt").GetString());
        Assert.Matches(JournalPattern, posted.GetProperty("journalNumber").GetString());

        var journal = await GetAsync($"/api/v1/journals/{posted.GetProperty("journalId").GetString()}");
        AssertJournalSides(journal, "5001", "2101", 3_000_000m);

        Assert.Equal(new[] { "PayableCreated", "PayablePosted" }, await AuditActionsAsync("Payable", id));
        // JournalCreated & JournalPosted masuk SATU SaveChanges (CreatedAt sama) — keduanya
        // wajib tercatat; urutan di antara baris bertimestamp identik tidak dijamin.
        var journalActions = await AuditActionsAsync("JournalEntry",
            Guid.Parse(posted.GetProperty("journalId").GetString()!));
        Assert.Equal(2, journalActions.Count);
        Assert.Contains("JournalCreated", journalActions);
        Assert.Contains("JournalPosted", journalActions);

        var conflict = await ExpectMessageAsync($"/api/v1/payables/{id}/post", null, HttpStatusCode.Conflict);
        Assert.Equal("Hanya payable Draft yang dapat diposting.", conflict);
    }

    [Fact]
    public async Task Payable_Post_MenolakPeriodeTertutup()
    {
        var supplierId = await CreateSupplierAsync("SUP-C01", "PT Tertutup Utang", UtangCoa);
        var created = await CreatePayableAsync(supplierId, 500_000m, new DateOnly(2025, 10, 15));
        var blocked = await ExpectMessageAsync($"/api/v1/payables/{IdOf(created)}/post", null,
            HttpStatusCode.BadRequest);
        Assert.Contains("Open", blocked);
    }

    [Fact]
    public async Task Payable_Reverse_MenukarSisiJurnalDanMencatatAudit()
    {
        var supplierId = await CreateSupplierAsync("SUP-R01", "PT Reverse Utang", UtangCoa);
        var payable = await CreatePayableAsync(supplierId, 600_000m, new DateOnly(2026, 1, 16));
        var id = IdOf(payable);
        var postedPayable = await PostPayableAsync(id);
        var originalJournalId = Guid.Parse(postedPayable.GetProperty("journalId").GetString()!);

        var reversed = await PostAndGetDataAsync($"/api/v1/payables/{id}/reverse",
            new { reversalDate = (DateOnly?)null });
        Assert.Equal("Reversed", reversed.GetProperty("status").GetString());
        Assert.Equal(0m, DecimalOf(reversed, "outstandingAmount"));
        Assert.NotNull(reversed.GetProperty("reversedAt").GetString());

        var reversalJournalId = Guid.Parse(reversed.GetProperty("reversalJournalId").GetString()!);
        Assert.NotEqual(originalJournalId, reversalJournalId);
        var reversalJournal = await GetAsync($"/api/v1/journals/{reversalJournalId}");
        AssertJournalSides(reversalJournal, "2101", "5001", 600_000m);

        Assert.Equal(new[] { "PayableCreated", "PayablePosted", "PayableReversed" },
            await AuditActionsAsync("Payable", id));
        Assert.Contains("JournalReversed", await AuditActionsAsync("JournalEntry", originalJournalId));
        Assert.Equal(new[] { "JournalCreated" }, await AuditActionsAsync("JournalEntry", reversalJournalId));

        var again = await ExpectMessageAsync($"/api/v1/payables/{id}/reverse",
            new { reversalDate = (DateOnly?)null }, HttpStatusCode.Conflict);
        Assert.Equal("Payable sudah pernah di-reverse.", again);
    }

    [Fact]
    public async Task Payable_Reverse_MenolakDraftDanDoubleReverse()
    {
        var supplierId = await CreateSupplierAsync("SUP-R02", "PT Draft Reverse Utang", UtangCoa);
        var created = await CreatePayableAsync(supplierId, 100_000m, new DateOnly(2026, 1, 15));
        var blocked = await ExpectMessageAsync($"/api/v1/payables/{IdOf(created)}/reverse",
            new { reversalDate = (DateOnly?)null }, HttpStatusCode.Conflict);
        Assert.Contains("Posted", blocked);
    }

    [Fact]
    public async Task Payable_List_FilterStatusDanPagination()
    {
        var supplierId = await CreateSupplierAsync("SUP-L01", "PT List Utang", UtangCoa);
        await PostNewPayableAsync(supplierId, 1_000_000m, new DateOnly(2026, 1, 15));
        await CreatePayableAsync(supplierId, 2_000_000m, new DateOnly(2026, 1, 20));

        var open = await GetAsync($"/api/v1/payables?supplierId={supplierId}&status=Open");
        Assert.Single(ItemsOf(open));
        var draft = await GetAsync($"/api/v1/payables?supplierId={supplierId}&status=Draft");
        Assert.Single(ItemsOf(draft));

        var overdue = await GetAsync($"/api/v1/payables?supplierId={supplierId}&overdue=true");
        var overdueItem = ItemsOf(overdue).Single();
        Assert.True(overdueItem.GetProperty("isOverdue").GetBoolean());
        Assert.Equal("Open", overdueItem.GetProperty("status").GetString());

        var all = await GetAsync($"/api/v1/payables?supplierId={supplierId}");
        Assert.Equal(2, all.GetProperty("total").GetInt32());
        var page = await GetAsync($"/api/v1/payables?supplierId={supplierId}&page=1&pageSize=1");
        Assert.Equal(2, page.GetProperty("total").GetInt32());
        Assert.Single(ItemsOf(page));
    }

    [Fact]
    public async Task Payable_Detail_MenampilkanRiwayatPembayaranKosong()
    {
        var supplierId = await CreateSupplierAsync("SUP-D02", "PT Detail Utang", UtangCoa);
        var posted = await PostNewPayableAsync(supplierId, 450_000m, new DateOnly(2026, 1, 15));
        var id = IdOf(posted);

        var detail = await GetAsync($"/api/v1/payables/{id}");
        Assert.Empty(detail.GetProperty("payments").EnumerateArray().ToList());
        Assert.Equal("Phase7 admin", detail.GetProperty("createdByName").GetString());
        Assert.NotNull(detail.GetProperty("postedByName").GetString());

        using var missing = await SendWithCsrfAsync($"/api/v1/payables/{Guid.NewGuid()}", null, HttpMethod.Get);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
