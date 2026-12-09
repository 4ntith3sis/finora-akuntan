using System.Net;
using System.Text.Json;

namespace Finora.IntegrationTests;

/// <summary>
/// Phase 7 §15.3 — Receivable: pembuatan Draft dengan nomor AR &amp; default Due Date dari
/// syarat bayar, validasi akun/piutang/periode, posting atomik yang membuat jurnal 2 baris
/// (Debit piutang / Credit pendapatan) + audit lengkap, guard double-post, reversal yang
/// menukar sisi jurnal, filter daftar + Overdue turunan, serta otorisasi Viewer/anon.
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase7ReceivableTests : Phase7TestBase
{
    private object ReceivablePayload(Guid customerId, decimal amount, DateOnly date,
        DateOnly? dueDate = null, Guid? receivableAccountId = null, Guid? counterpartAccountId = null,
        string description = "Penjualan jasa") => new
    {
        customerId,
        transactionDate = date,
        dueDate,
        description,
        referenceNumber = (string?)null,
        amount,
        receivableAccountId,
        counterpartAccountId = counterpartAccountId ?? PendapatanCoa
    };

    [Fact]
    public async Task Receivable_Anonim_Ditolak401()
    {
        using var list = await SendAnonAsync("/api/v1/receivables", method: HttpMethod.Get);
        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        using var create = await SendAnonAsync("/api/v1/receivables",
            ReceivablePayload(Guid.NewGuid(), 1_000m, new DateOnly(2026, 1, 10)));
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);
    }

    [Fact]
    public async Task Receivable_Viewer_HanyaBaca()
    {
        var customerId = await CreateCustomerAsync("CUS-V01", "PT Viewer Cek", PiutangCoa);
        await LoginAsAsync(ViewerEmail);
        using var list = await SendWithCsrfAsync("/api/v1/receivables", method: HttpMethod.Get);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        await ExpectStatusAsync("/api/v1/receivables",
            ReceivablePayload(customerId, 1_000m, new DateOnly(2026, 1, 10)), HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"/api/v1/receivables/{Guid.NewGuid()}/post", null, HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"/api/v1/receivables/{Guid.NewGuid()}/reverse", null, HttpStatusCode.Forbidden);
        await LoginAsAsync(AdminEmail);
    }

    [Fact]
    public async Task Receivable_Create_MembuatDraftDenganNomorDanDefaultDueDate()
    {
        var customerId = await CreateCustomerAsync("CUS-D01", "PT Draft", PiutangCoa, paymentTermsDays: 30);
        var data = await CreateReceivableAsync(customerId, 1_500_000m, new DateOnly(2026, 1, 15));
        var id = IdOf(data);

        Assert.Matches(ArNumberPattern, data.GetProperty("receivableNumber").GetString());
        Assert.Equal("Draft", data.GetProperty("status").GetString());
        Assert.Equal(new DateOnly(2026, 2, 14),
            DateOnly.Parse(data.GetProperty("dueDate").GetString()!));
        Assert.Equal(1_500_000m, DecimalOf(data, "originalAmount"));
        Assert.Equal(1_500_000m, DecimalOf(data, "outstandingAmount"));
        Assert.Equal("1104", data.GetProperty("receivableAccountCode").GetString());
        Assert.Equal("4001", data.GetProperty("counterpartCode").GetString());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("journalId").ValueKind);
        Assert.False(data.GetProperty("isOverdue").GetBoolean(), "Draft tidak pernah Overdue.");
        Assert.Equal(new[] { "ReceivableCreated" }, await AuditActionsAsync("Receivable", id));

        // Akun piutang eksplisit pada transaksi meng-override pemetaan pelanggan.
        var other = await CreateReceivableAsync(customerId, 2_000_000m, new DateOnly(2026, 1, 20),
            dueDate: new DateOnly(2026, 3, 1), receivableAccountId: PiutangCoa);
        Assert.Equal(new DateOnly(2026, 3, 1),
            DateOnly.Parse(other.GetProperty("dueDate").GetString()!));
    }

    [Fact]
    public async Task Receivable_Create_MenolakInputTidakValid()
    {
        var customerId = await CreateCustomerAsync("CUS-I01", "PT Invalid", PiutangCoa);
        var date = new DateOnly(2026, 1, 15);

        await ExpectMessageAsync("/api/v1/receivables",
            ReceivablePayload(Guid.NewGuid(), 1_000m, date), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/receivables",
            ReceivablePayload(customerId, 1_000m, date, description: "  "), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/receivables",
            ReceivablePayload(customerId, 0m, date), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/receivables",
            ReceivablePayload(customerId, 1_000.123m, date), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/receivables",
            ReceivablePayload(customerId, 1_000m, date, dueDate: date.AddDays(-1)), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/receivables",
            ReceivablePayload(customerId, 1_000m, new DateOnly(2024, 5, 5)), HttpStatusCode.BadRequest);

        // Pelanggan tanpa pemetaan akun + transaksi tanpa akun → wajib memilih akun.
        var bare = await CreateCustomerAsync("CUS-I02", "PT Tanpa Pemetaan");
        var noAccount = await ExpectMessageAsync("/api/v1/receivables",
            ReceivablePayload(bare, 1_000m, date), HttpStatusCode.BadRequest);
        Assert.Contains("wajib dipilih", noAccount);

        var wrongType = await ExpectMessageAsync("/api/v1/receivables",
            ReceivablePayload(customerId, 1_000m, date, receivableAccountId: UtangCoa), HttpStatusCode.BadRequest);
        Assert.Contains("Aset", wrongType);

        await ExpectMessageAsync("/api/v1/receivables",
            ReceivablePayload(customerId, 1_000m, date, receivableAccountId: Guid.NewGuid()),
            HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/receivables",
            ReceivablePayload(customerId, 1_000m, date, counterpartAccountId: PiutangCoa),
            HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/receivables",
            ReceivablePayload(customerId, 1_000m, date, counterpartAccountId: Guid.NewGuid()),
            HttpStatusCode.BadRequest);

        // Pelanggan nonaktif tidak dapat dipakai transaksi baru.
        var inactive = await CreateCustomerAsync("CUS-I03", "PT Nonaktif", PiutangCoa);
        await PostAndGetDataAsync($"/api/v1/customers/{inactive}/status", new { isActive = false },
            HttpStatusCode.OK, new HttpMethod("PATCH"));
        var blocked = await ExpectMessageAsync("/api/v1/receivables",
            ReceivablePayload(inactive, 1_000m, date), HttpStatusCode.BadRequest);
        Assert.Contains("nonaktif", blocked);
    }

    [Fact]
    public async Task Receivable_Post_MembuatJurnalDuaSisiDanAudit()
    {
        var customerId = await CreateCustomerAsync("CUS-P01", "PT Posting", PiutangCoa);
        var created = await CreateReceivableAsync(customerId, 1_000_000m, new DateOnly(2026, 1, 15));
        var id = IdOf(created);

        var posted = await PostReceivableAsync(id);
        Assert.Equal("Open", posted.GetProperty("status").GetString());
        Assert.Equal(1_000_000m, DecimalOf(posted, "outstandingAmount"));
        Assert.NotNull(posted.GetProperty("postedAt").GetString());
        Assert.Matches(JournalPattern, posted.GetProperty("journalNumber").GetString());

        var journal = await GetAsync($"/api/v1/journals/{posted.GetProperty("journalId").GetString()}");
        AssertJournalSides(journal, "1104", "4001", 1_000_000m);

        Assert.Equal(new[] { "ReceivableCreated", "ReceivablePosted" },
            await AuditActionsAsync("Receivable", id));
        // JournalCreated & JournalPosted masuk SATU SaveChanges (CreatedAt sama) — urutan
        // di antara baris bertimestamp identik tidak dijamin, keduanya wajib tercatat.
        var journalActions = await AuditActionsAsync("JournalEntry",
            Guid.Parse(posted.GetProperty("journalId").GetString()!));
        Assert.Equal(2, journalActions.Count);
        Assert.Contains("JournalCreated", journalActions);
        Assert.Contains("JournalPosted", journalActions);

        // Double-post ditolak dan tidak menggandakan jurnal.
        var conflict = await ExpectMessageAsync($"/api/v1/receivables/{id}/post", null, HttpStatusCode.Conflict);
        Assert.Equal("Hanya receivable Draft yang dapat diposting.", conflict);
    }

    [Fact]
    public async Task Receivable_Post_MenolakPeriodeTertutup()
    {
        var customerId = await CreateCustomerAsync("CUS-C01", "PT Tertutup", PiutangCoa);
        var created = await CreateReceivableAsync(customerId, 500_000m, new DateOnly(2025, 10, 15));
        var blocked = await ExpectMessageAsync($"/api/v1/receivables/{IdOf(created)}/post", null,
            HttpStatusCode.BadRequest);
        Assert.Contains("Open", blocked);
    }

    [Fact]
    public async Task Receivable_Reverse_MenukarSisiJurnalDanMencatatAudit()
    {
        var customerId = await CreateCustomerAsync("CUS-R01", "PT Reverse", PiutangCoa);
        var posted = await PostNewReceivableAsync(customerId, 750_000m, new DateOnly(2026, 1, 15));
        var id = IdOf(posted);
        var originalJournalId = Guid.Parse(posted.GetProperty("journalId").GetString()!);

        var reversed = await PostAndGetDataAsync($"/api/v1/receivables/{id}/reverse",
            new { reversalDate = (DateOnly?)null });
        Assert.Equal("Reversed", reversed.GetProperty("status").GetString());
        Assert.Equal(0m, DecimalOf(reversed, "outstandingAmount"));
        Assert.NotNull(reversed.GetProperty("reversedAt").GetString());

        var reversalJournalId = Guid.Parse(reversed.GetProperty("reversalJournalId").GetString()!);
        Assert.NotEqual(originalJournalId, reversalJournalId);
        var reversalJournal = await GetAsync($"/api/v1/journals/{reversalJournalId}");
        AssertJournalSides(reversalJournal, "4001", "1104", 750_000m);

        Assert.Equal(new[] { "ReceivableCreated", "ReceivablePosted", "ReceivableReversed" },
            await AuditActionsAsync("Receivable", id));
        Assert.Equal(new[] { "JournalReversed" },
            (await AuditActionsAsync("JournalEntry", originalJournalId)).Where(a => a == "JournalReversed").ToArray());
        Assert.Equal(new[] { "JournalCreated" },
            (await AuditActionsAsync("JournalEntry", reversalJournalId)).ToArray());

        var again = await ExpectMessageAsync($"/api/v1/receivables/{id}/reverse",
            new { reversalDate = (DateOnly?)null }, HttpStatusCode.Conflict);
        Assert.Equal("Receivable sudah pernah di-reverse.", again);
    }

    [Fact]
    public async Task Receivable_Reverse_MenolakDraft()
    {
        var customerId = await CreateCustomerAsync("CUS-R02", "PT Draft Reverse", PiutangCoa);
        var created = await CreateReceivableAsync(customerId, 100_000m, new DateOnly(2026, 1, 15));
        var blocked = await ExpectMessageAsync($"/api/v1/receivables/{IdOf(created)}/reverse",
            new { reversalDate = (DateOnly?)null }, HttpStatusCode.Conflict);
        Assert.Contains("Posted", blocked);
    }

    [Fact]
    public async Task Receivable_List_FilterStatusOverdueDanPagination()
    {
        var customerId = await CreateCustomerAsync("CUS-L01", "PT List", PiutangCoa);
        await PostNewReceivableAsync(customerId, 1_000_000m, new DateOnly(2026, 1, 15));
        await CreateReceivableAsync(customerId, 2_000_000m, new DateOnly(2026, 1, 20));

        var open = await GetAsync($"/api/v1/receivables?customerId={customerId}&status=Open");
        Assert.Single(ItemsOf(open));
        var draft = await GetAsync($"/api/v1/receivables?customerId={customerId}&status=Draft");
        Assert.Single(ItemsOf(draft));

        // Jatuh tempo 14 Feb 2026 sudah lewat hari ini → Overdue turunan, bukan status tersimpan.
        var overdue = await GetAsync($"/api/v1/receivables?customerId={customerId}&overdue=true");
        var overdueItem = ItemsOf(overdue).Single();
        Assert.True(overdueItem.GetProperty("isOverdue").GetBoolean());
        Assert.Equal("Open", overdueItem.GetProperty("status").GetString());

        var all = await GetAsync($"/api/v1/receivables?customerId={customerId}");
        Assert.Equal(2, all.GetProperty("total").GetInt32());
        var page = await GetAsync($"/api/v1/receivables?customerId={customerId}&page=1&pageSize=1");
        Assert.Equal(2, page.GetProperty("total").GetInt32());
        Assert.Single(ItemsOf(page));

        var byNumber = await GetAsync($"/api/v1/receivables?search=PT List");
        Assert.Equal(2, byNumber.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Receivable_Detail_MenampilkanRiwayatPembayaranKosongDanPembuat()
    {
        var customerId = await CreateCustomerAsync("CUS-D02", "PT Detail", PiutangCoa);
        var posted = await PostNewReceivableAsync(customerId, 900_000m, new DateOnly(2026, 1, 15));
        var id = IdOf(posted);

        var detail = await GetAsync($"/api/v1/receivables/{id}");
        var payments = detail.GetProperty("payments").EnumerateArray().ToList();
        Assert.Empty(payments);
        Assert.Equal("Phase7 admin", detail.GetProperty("createdByName").GetString());
        Assert.NotNull(detail.GetProperty("postedByName").GetString());

        using var missing = await SendWithCsrfAsync($"/api/v1/receivables/{Guid.NewGuid()}", null, HttpMethod.Get);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
