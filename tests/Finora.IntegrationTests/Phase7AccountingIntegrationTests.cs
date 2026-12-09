using System.Text.Json;

namespace Finora.IntegrationTests;

/// <summary>
/// Phase 7 §15.6 — Integrasi akuntansi: posting receivable/payable masuk General Ledger,
/// Trial Balance, dan Laporan Posisi Keuangan; pembayaran + alokasi menjaga subledger dan
/// GL tetap setara (selisih nol); reversal mengembalikan pengaruh ke nol. Seluruh asersi
/// memakai nilai relatif terhadap kondisi sebelumnya agar tidak bergantung pada urutan tes.
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase7AccountingIntegrationTests : Phase7TestBase
{
    private const string TbRange = "/api/v1/trial-balance?startDate=2025-01-01&endDate=2026-12-31";
    private const string Position = "/api/v1/financial-statements/financial-position?asOfDate=2026-03-31";

    private static JsonElement RowOf(JsonElement data, string accountCode) =>
        data.GetProperty("items").EnumerateArray()
            .Single(x => x.GetProperty("accountCode").GetString() == accountCode);

    /// <summary>Saldo signed akun dari TB — 0 bila akun belum punya aktivitas (baris tidak dikeluarkan).</summary>
    private static decimal SignedOf(JsonElement tb, string accountCode)
    {
        var row = tb.GetProperty("items").EnumerateArray()
            .FirstOrDefault(x => x.GetProperty("accountCode").GetString() == accountCode);
        return row.ValueKind == JsonValueKind.Undefined ? 0m : DecimalOf(row, "signedBalance");
    }

    /// <summary>Nilai baris pada Laporan Posisi — 0 bila akun belum muncul.</summary>
    private static decimal AmountOf(JsonElement position, string accountCode)
    {
        var line = position.GetProperty("sections").EnumerateArray()
            .SelectMany(section => section.GetProperty("groups").EnumerateArray())
            .SelectMany(group => group.GetProperty("lines").EnumerateArray())
            .FirstOrDefault(l => l.GetProperty("accountCode").GetString() == accountCode);
        return line.ValueKind == JsonValueKind.Undefined ? 0m : DecimalOf(line, "amount");
    }

    private static JsonElement LineOf(JsonElement position, string accountCode) =>
        position.GetProperty("sections").EnumerateArray()
            .SelectMany(section => section.GetProperty("groups").EnumerateArray())
            .SelectMany(group => group.GetProperty("lines").EnumerateArray())
            .Single(line => line.GetProperty("accountCode").GetString() == accountCode);

    private static decimal DifferenceOf(JsonElement reconciliation) =>
        DecimalOf(reconciliation.GetProperty("totals"), "totalDifference");

    [Fact]
    public async Task ReceivablePosting_MasukJurnalTrialBalanceDanLaporanKeuangan()
    {
        var tbBefore = await GetAsync(TbRange);
        var positionBefore = await GetAsync(Position);

        var customerId = await CreateCustomerAsync("INT-001", "PT Integrasi", PiutangCoa);
        await PostNewReceivableAsync(customerId, 10_000_000m, new DateOnly(2026, 1, 15));

        // Trial Balance: akun piutang bertambah 10 juta debit (saldo normal-signed).
        var tbAfter = await GetAsync(TbRange);
        Assert.Equal(10_000_000m, SignedOf(tbAfter, "1104") - SignedOf(tbBefore, "1104"));
        var after = RowOf(tbAfter, "1104");
        Assert.Equal(DecimalOf(after, "signedBalance"),
            DecimalOf(after, "debitBalance") - DecimalOf(after, "creditBalance"));

        // Laporan Posisi Keuangan: baris Piutang Usaha masuk aset.
        var position = await GetAsync(Position);
        Assert.Equal(10_000_000m, AmountOf(position, "1104") - AmountOf(positionBefore, "1104"));
        Assert.True(DecimalOf(position, "totalAsset") > DecimalOf(positionBefore, "totalAsset"),
            "Total aset harus naik setelah piutang diposting.");

        // Rekonsiliasi: subledger = GL → selisih nol.
        var reconciliation = await GetAsync("/api/v1/reports/ar-reconciliation");
        Assert.Equal(0m, DifferenceOf(reconciliation));
    }

    [Fact]
    public async Task PembayaranDanAlokasi_MenjagaSubledgerDanGLSetara()
    {
        var customerId = await CreateCustomerAsync("INT-002", "PT Setara", PiutangCoa);
        await PostNewReceivableAsync(customerId, 10_000_000m, new DateOnly(2026, 1, 15));

        // Penerimaan kas 4 juta dituturkan ke piutang — GL turun, subledger belum.
        var receiptId = await PostNewCashReceiptAsync(4_000_000m, new DateOnly(2026, 1, 20));
        var tbAfterPayment = await GetAsync(TbRange);
        var reconciliation = await GetAsync("/api/v1/reports/ar-reconciliation");
        var glAfterPayment = DecimalOf(RowOf(tbAfterPayment, "1104"), "signedBalance");
        Assert.True(DifferenceOf(reconciliation) == 4_000_000m,
            "Selisih = pembayaran yang belum dialokasikan.");

        // Alokasi menurunkan subledger tanpa menyentuh GL → keduanya kembali setara.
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
            amount = 4_000_000m
        }, System.Net.HttpStatusCode.Created);

        var tbAfterAllocation = await GetAsync(TbRange);
        var resolved = await GetAsync("/api/v1/reports/ar-reconciliation");
        Assert.Equal(0m, DifferenceOf(resolved));
        Assert.True(DecimalOf(RowOf(tbAfterAllocation, "1104"), "signedBalance") == glAfterPayment,
            "Alokasi tidak mengubah GL (§8.5).");

        // Kedua sisi kini sama-sama 6 juta.
        var subledgerRow = resolved.GetProperty("accounts").EnumerateArray().ToList()
            .Single(x => x.GetProperty("accountCode").GetString() == "1104");
        Assert.Equal(6_000_000m, DecimalOf(subledgerRow, "subledgerOutstanding"));
        Assert.Equal(6_000_000m, DecimalOf(subledgerRow, "glBalance"));
    }

    [Fact]
    public async Task Reversal_MengembalikanPengaruhKeNol()
    {
        var tbBefore = await GetAsync(TbRange);
        var positionBefore = await GetAsync(Position);
        var customerId = await CreateCustomerAsync("INT-003", "PT Balik", PiutangCoa);
        var receivable = await PostNewReceivableAsync(customerId, 7_500_000m, new DateOnly(2026, 1, 15));

        var tbPosted = await GetAsync(TbRange);
        Assert.Equal(7_500_000m, SignedOf(tbPosted, "1104") - SignedOf(tbBefore, "1104"));

        // Jurnal asli + jurnal pembalik sama-sama non-Draft → efek bersih nol tanpa
        // logika saldo tambahan (Phase 4 §4 / Phase 7 §7.5).
        await PostAndGetDataAsync($"/api/v1/receivables/{IdOf(receivable)}/reverse",
            new { reversalDate = (DateOnly?)null });
        var tbReversed = await GetAsync(TbRange);
        Assert.True(SignedOf(tbBefore, "1104") == SignedOf(tbReversed, "1104"),
            "Jurnal asli + pembalik menghasilkan efek bersih nol.");

        var reconciliation = await GetAsync("/api/v1/reports/ar-reconciliation");
        Assert.Equal(0m, DifferenceOf(reconciliation));
        var subledgerRow = reconciliation.GetProperty("accounts").EnumerateArray().ToList()
            .Single(x => x.GetProperty("accountCode").GetString() == "1104");
        Assert.Equal(DecimalOf(subledgerRow, "subledgerOutstanding"),
            DecimalOf(subledgerRow, "glBalance"));
    }

    [Fact]
    public async Task PayablePosting_MasukSisiUtangDanLaporanKeuangan()
    {
        var tbBefore = await GetAsync(TbRange);
        var positionBefore = await GetAsync(Position);

        var supplierId = await CreateSupplierAsync("INT-S01", "PT Utang Integrasi", UtangCoa);
        await PostNewPayableAsync(supplierId, 5_000_000m, new DateOnly(2026, 1, 15));

        var tbAfter = await GetAsync(TbRange);
        Assert.True(SignedOf(tbAfter, "2101") - SignedOf(tbBefore, "2101") == 5_000_000m,
            "Liabilitas signed = credit − debit.");
        var after = RowOf(tbAfter, "2101");
        Assert.Equal(DecimalOf(after, "signedBalance"),
            DecimalOf(after, "creditBalance") - DecimalOf(after, "debitBalance"));

        var position = await GetAsync(Position);
        Assert.Equal(5_000_000m, AmountOf(position, "2101") - AmountOf(positionBefore, "2101"));
        Assert.True(DecimalOf(position, "totalLiability") > DecimalOf(positionBefore, "totalLiability"));

        var reconciliation = await GetAsync("/api/v1/reports/ap-reconciliation");
        Assert.Equal(0m, DifferenceOf(reconciliation));
    }

    [Fact]
    public async Task TrialBalance_TetapSeimbangSetelahSeluruhSiklus()
    {
        var customerId = await CreateCustomerAsync("INT-004", "PT Seimbang", PiutangCoa);
        await PostNewReceivableAsync(customerId, 2_000_000m, new DateOnly(2026, 1, 15));
        var supplierId = await CreateSupplierAsync("INT-S02", "PT Seimbang Utang", UtangCoa);
        await PostNewPayableAsync(supplierId, 1_500_000m, new DateOnly(2026, 1, 16));

        var tb = await GetAsync(TbRange);
        Assert.True(tb.GetProperty("isBalanced").GetBoolean(),
            "TB wajib seimbang setelah posting subledger.");
        Assert.Equal(0m, DecimalOf(tb, "difference"));
        Assert.Equal(DecimalOf(tb, "totalDebit"), DecimalOf(tb, "totalCredit"));

        var position = await GetAsync(Position);
        Assert.True(position.GetProperty("isBalanced").GetBoolean());
        Assert.Equal(0m, DecimalOf(position, "difference"));
    }
}
