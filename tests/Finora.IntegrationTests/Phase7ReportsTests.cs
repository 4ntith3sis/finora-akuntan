using System.Net;

namespace Finora.IntegrationTests;

/// <summary>
/// Phase 7 §15.7 — Laporan: aging AR/AP dengan ReportDate eksplisit (lima kategori batas
/// -30/-60/-90 hari, total dihitung atas seluruh filter bukan halaman), dan rekonsiliasi
/// subledger ↔ GL yang menampilkan selisih apa adanya lalu terurai setelah alokasi,
/// beserta audit AR/APReconciliationReviewed pada setiap peninjauan.
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase7ReportsTests : Phase7TestBase
{
    private static readonly DateOnly ReportDate = new(2026, 3, 31);

    // ---------- Aging AR ----------

    [Fact]
    public async Task ArAging_KategoriLimaBatasDanTotal()
    {
        var customerId = await CreateCustomerAsync("AGE-001", "PT Aging", PiutangCoa);
        // 7 piutang: jatuh tempo tepat pada, 16/30, 31, 59, 90, dan 101 hari sebelum ReportDate.
        await PostNewReceivableAsync(customerId, 1_000_000m, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 31));
        await PostNewReceivableAsync(customerId, 2_000_000m, new DateOnly(2026, 2, 15), new DateOnly(2026, 3, 15));
        await PostNewReceivableAsync(customerId, 3_000_000m, new DateOnly(2026, 2, 1), new DateOnly(2026, 3, 1));
        await PostNewReceivableAsync(customerId, 4_000_000m, new DateOnly(2026, 2, 1), new DateOnly(2026, 2, 28));
        await PostNewReceivableAsync(customerId, 5_000_000m, new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 31));
        await PostNewReceivableAsync(customerId, 6_000_000m, new DateOnly(2025, 12, 31), new DateOnly(2025, 12, 31));
        await PostNewReceivableAsync(customerId, 7_000_000m, new DateOnly(2025, 12, 10), new DateOnly(2025, 12, 20));

        var data = await GetAsync($"/api/v1/reports/ar-aging?reportDate=2026-03-31&customerId={customerId}");
        Assert.Equal("AR", data.GetProperty("kind").GetString());
        Assert.Equal("2026-03-31", data.GetProperty("reportDate").GetString());

        var row = ItemsOf(data).Single();
        Assert.Equal("AGE-001", row.GetProperty("partyCode").GetString());
        Assert.Equal(7, row.GetProperty("itemCount").GetInt32());
        Assert.Equal(1_000_000m, DecimalOf(row, "notDue"));
        Assert.Equal(5_000_000m, DecimalOf(row, "days1To30"));
        Assert.Equal(9_000_000m, DecimalOf(row, "days31To60"));
        Assert.Equal(6_000_000m, DecimalOf(row, "days61To90"));
        Assert.Equal(7_000_000m, DecimalOf(row, "over90"));
        Assert.Equal(28_000_000m, DecimalOf(row, "total"));
        Assert.Equal(27_000_000m, DecimalOf(row, "overdueTotal"));

        var totals = data.GetProperty("totals");
        Assert.Equal(7, totals.GetProperty("itemCount").GetInt32());
        Assert.Equal(28_000_000m, DecimalOf(totals, "total"));
        Assert.Equal(27_000_000m, DecimalOf(totals, "overdueTotal"));
        Assert.Equal(1_000_000m, DecimalOf(totals, "notDue"));
    }

    [Fact]
    public async Task ArAging_TotalPenuhMeskiHalamanKecil()
    {
        var customerId = await CreateCustomerAsync("AGE-002", "PT Paginasi", PiutangCoa);
        await PostNewReceivableAsync(customerId, 1_500_000m, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 20));
        await PostNewReceivableAsync(customerId, 2_500_000m, new DateOnly(2026, 3, 2), new DateOnly(2026, 4, 2));

        var page = await GetAsync($"/api/v1/reports/ar-aging?reportDate=2026-03-31&customerId={customerId}&page=1&pageSize=1");
        Assert.Single(ItemsOf(page));
        // Total dihitung atas seluruh baris pelanggan, bukan halaman yang tampil.
        Assert.Equal(4_000_000m, DecimalOf(page.GetProperty("totals"), "total"));
        Assert.Equal(2, page.GetProperty("totals").GetProperty("itemCount").GetInt32());
    }

    [Fact]
    public async Task ApAging_KategoriDanTotal()
    {
        var supplierId = await CreateSupplierAsync("AGE-S01", "PT Pemasok Aging", UtangCoa);
        await PostNewPayableAsync(supplierId, 3_000_000m, new DateOnly(2026, 3, 20), new DateOnly(2026, 4, 15));
        await PostNewPayableAsync(supplierId, 7_000_000m, new DateOnly(2026, 2, 10), new DateOnly(2026, 2, 28));

        var data = await GetAsync($"/api/v1/reports/ap-aging?reportDate=2026-03-31&supplierId={supplierId}");
        Assert.Equal("AP", data.GetProperty("kind").GetString());
        var row = ItemsOf(data).Single();
        Assert.Equal(3_000_000m, DecimalOf(row, "notDue"));
        Assert.Equal(0m, DecimalOf(row, "days1To30"));
        Assert.Equal(7_000_000m, DecimalOf(row, "days31To60"));
        Assert.Equal(10_000_000m, DecimalOf(row, "total"));
        Assert.Equal(7_000_000m, DecimalOf(row, "overdueTotal"));
        var totals = data.GetProperty("totals");
        Assert.Equal(10_000_000m, DecimalOf(totals, "total"));
        Assert.Equal(2, totals.GetProperty("itemCount").GetInt32());
    }

    // ---------- Rekonsiliasi AR ----------

    [Fact]
    public async Task ArReconciliation_SelisihDitampilkanLaluTerselesaikan()
    {
        var auditsBefore = await AuditCountAsync("ARReconciliationReviewed");

        // Kondisi awal konsisten: piutang Posted tanpa pembayaran → selisih nol.
        var baseline = await GetAsync("/api/v1/reports/ar-reconciliation");
        Assert.Equal(0m, DecimalOf(baseline.GetProperty("totals"), "totalDifference"));

        var customerId = await CreateCustomerAsync("REC-001", "PT Rekonsiliasi", PiutangCoa);
        await PostNewReceivableAsync(customerId, 10_000_000m, new DateOnly(2026, 1, 15));
        var afterPost = await GetAsync("/api/v1/reports/ar-reconciliation");
        Assert.Equal(0m, DecimalOf(afterPost.GetProperty("totals"), "totalDifference"));

        // Penerimaan kas dituturkan ke akun piutang tetapi BELUM dialokasikan:
        // GL sudah turun, subledger belum → selisih 10 juta tampil apa adanya.
        var receiptId = await PostNewCashReceiptAsync(10_000_000m, new DateOnly(2026, 1, 20));
        var afterPayment = await GetAsync("/api/v1/reports/ar-reconciliation");
        Assert.Equal(10_000_000m, DecimalOf(afterPayment.GetProperty("totals"), "totalDifference"));
        var row = afterPayment.GetProperty("accounts").EnumerateArray().ToList()
            .Single(x => x.GetProperty("accountCode").GetString() == "1104");
        Assert.Equal(10_000_000m, DecimalOf(row, "difference"));

        // Setelah alokasi: keduanya turun bersama → selisih nol (resolved).
        var receivable = ItemsOf(await GetAsync($"/api/v1/receivables?customerId={customerId}&status=Open"))
            .Single();
        await PostAndGetDataAsync("/api/v1/payment-allocations", new
        {
            paymentKind = "Cash",
            paymentId = receiptId,
            receivableId = IdOf(receivable),
            payableId = (Guid?)null,
            customerId,
            supplierId = (Guid?)null,
            amount = 10_000_000m
        }, HttpStatusCode.Created);
        var resolved = await GetAsync("/api/v1/reports/ar-reconciliation");
        Assert.Equal(0m, DecimalOf(resolved.GetProperty("totals"), "totalDifference"));

        // Setiap peninjauan tercatat (§14 ARReconciliationReviewed) — 4 GET → 4 audit.
        Assert.Equal(auditsBefore + 4, await AuditCountAsync("ARReconciliationReviewed"));
    }

    [Fact]
    public async Task ApReconciliation_SelisihDitampilkanLaluTerselesaikan()
    {
        var auditsBefore = await AuditCountAsync("APReconciliationReviewed");
        var baseline = await GetAsync("/api/v1/reports/ap-reconciliation");
        Assert.Equal(0m, DecimalOf(baseline.GetProperty("totals"), "totalDifference"));

        var supplierId = await CreateSupplierAsync("REC-S01", "PT Rekonsiliasi Utang", UtangCoa);
        var payable = await CreatePayableAsync(supplierId, 5_000_000m, new DateOnly(2026, 1, 15));
        await PostPayableAsync(IdOf(payable));
        var afterPost = await GetAsync("/api/v1/reports/ap-reconciliation");
        Assert.Equal(0m, DecimalOf(afterPost.GetProperty("totals"), "totalDifference"));

        // Pengeluaran kas ke akun utang belum dialokasikan → selisih 2 juta.
        var cashPayment = await CreateCashPaymentAsync(2_000_000m, new DateOnly(2026, 1, 20), UtangCoa);
        var paymentId = IdOf(await PostCashAsync(IdOf(cashPayment)));
        var afterPayment = await GetAsync("/api/v1/reports/ap-reconciliation");
        Assert.Equal(2_000_000m, DecimalOf(afterPayment.GetProperty("totals"), "totalDifference"));

        await PostAndGetDataAsync("/api/v1/payment-allocations", new
        {
            paymentKind = "Cash",
            paymentId,
            receivableId = (Guid?)null,
            payableId = IdOf(payable),
            customerId = (Guid?)null,
            supplierId,
            amount = 2_000_000m
        }, HttpStatusCode.Created);
        var resolved = await GetAsync("/api/v1/reports/ap-reconciliation");
        Assert.Equal(0m, DecimalOf(resolved.GetProperty("totals"), "totalDifference"));

        Assert.Equal(auditsBefore + 4, await AuditCountAsync("APReconciliationReviewed"));
    }

    [Fact]
    public async Task Reconciliation_AkunTanpaAktivitasMunculDenganBarisNol()
    {
        // Pelanggan dengan pemetaan akun kas kecil tanpa transaksi → baris 0/0/0.
        await CreateCustomerAsync("REC-002", "PT Pemetaan Saja", KasKecilCoa);
        var data = await GetAsync("/api/v1/reports/ar-reconciliation");
        var row = data.GetProperty("accounts").EnumerateArray().ToList()
            .Single(x => x.GetProperty("accountCode").GetString() == "1105");
        Assert.Equal(0m, DecimalOf(row, "subledgerOutstanding"));
        Assert.Equal(0m, DecimalOf(row, "glBalance"));
        Assert.Equal(0m, DecimalOf(row, "difference"));
        Assert.Equal(0, row.GetProperty("itemCount").GetInt32());
    }
}

/// <summary>
/// Keadaan kosong rekonsiliasi diisolasi dalam kelas sendiri agar benar-benar tanpa
/// data subledger (setiap kelas uji memulai dari TRUNCATE).
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase7ReconciliationEmptyTests : Phase7TestBase
{
    [Fact]
    public async Task Reconciliation_KetikaBelumAdaData_KosongDanNol()
    {
        var ar = await GetAsync("/api/v1/reports/ar-reconciliation");
        Assert.Equal("AR", ar.GetProperty("kind").GetString());
        Assert.Empty(ar.GetProperty("accounts").EnumerateArray().ToList());
        Assert.Equal(0, ar.GetProperty("totals").GetProperty("accountCount").GetInt32());
        Assert.Equal(0m, DecimalOf(ar.GetProperty("totals"), "totalDifference"));

        var ap = await GetAsync("/api/v1/reports/ap-reconciliation");
        Assert.Empty(ap.GetProperty("accounts").EnumerateArray().ToList());
        Assert.Equal(0m, DecimalOf(ap.GetProperty("totals"), "totalOutstanding"));
    }

    [Fact]
    public async Task Aging_KetikaBelumAdaData_KosongDanNol()
    {
        var ar = await GetAsync("/api/v1/reports/ar-aging?reportDate=2026-03-31");
        Assert.Empty(ar.GetProperty("items").EnumerateArray().ToList());
        Assert.Equal(0m, DecimalOf(ar.GetProperty("totals"), "total"));
        Assert.Equal("2026-03-31", ar.GetProperty("reportDate").GetString());
    }
}
