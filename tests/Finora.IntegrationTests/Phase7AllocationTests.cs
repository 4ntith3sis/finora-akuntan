using System.Net;
using Finora.Domain.Entities;

namespace Finora.IntegrationTests;

/// <summary>
/// Phase 7 §15.5 — Payment Allocation: penurunan outstanding atomik TANPA jurnal baru,
/// transisi status, seluruh penolakan (duplik, pihak salah, arah salah, counterpart tidak
/// sama, pembayaran Draft, subjek Draft/lunas/reverse), penghapusan alokasi yang memulihkan
/// outstanding, pemblokiran reversal selama alokasi masih ada (amendmen keputusan §3),
/// alokasi bank &amp; utang, serta balapan permintaan bersamaan yang tidak boleh melebihi
/// nominal pembayaran.
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase7AllocationTests : Phase7TestBase
{
    private static object AllocationPayload(Guid paymentId, Guid subjectId, Guid partyId,
        decimal amount, bool isReceivable, PaymentKind kind = PaymentKind.Cash) => new
    {
        paymentKind = kind.ToString(),
        paymentId,
        receivableId = isReceivable ? subjectId : (Guid?)null,
        payableId = isReceivable ? (Guid?)null : subjectId,
        customerId = isReceivable ? partyId : (Guid?)null,
        supplierId = isReceivable ? (Guid?)null : partyId,
        amount
    };

    /// <summary>Piutang Posted + penerimaan kas Posted (counterpart = akun piutang).</summary>
    private async Task<(Guid ReceivableId, Guid CustomerId, Guid PaymentId)> ArFlowAsync(
        decimal subjectAmount = 10_000_000m, decimal paymentAmount = 10_000_000m)
    {
        var customerId = await CreateCustomerAsync($"ALLOC-{Guid.NewGuid():N}"[..14], "PT Alokasi", PiutangCoa);
        var receivable = await PostNewReceivableAsync(customerId, subjectAmount, new DateOnly(2026, 1, 15));
        var paymentId = await PostNewCashReceiptAsync(paymentAmount, new DateOnly(2026, 1, 20));
        return (IdOf(receivable), customerId, paymentId);
    }

    [Fact]
    public async Task AlokasiParsial_MenurunkanOutstanding_TanpaJurnalBaru()
    {
        var (receivableId, customerId, paymentId) = await ArFlowAsync();
        var journalsBefore = await JournalCountAsync();

        var data = await PostAndGetDataAsync("/api/v1/payment-allocations",
            AllocationPayload(paymentId, receivableId, customerId, 4_000_000m, true), HttpStatusCode.Created);
        Assert.Equal(6_000_000m, data.GetProperty("outstanding").GetDecimal());
        Assert.Equal("PartiallyPaid", data.GetProperty("status").GetString());
        Assert.Equal("Cash", data.GetProperty("allocation").GetProperty("paymentKind").GetString());

        var detail = await GetAsync($"/api/v1/receivables/{receivableId}");
        Assert.Equal("PartiallyPaid", detail.GetProperty("status").GetString());
        Assert.Equal(6_000_000m, DecimalOf(detail, "outstandingAmount"));
        var payments = detail.GetProperty("payments").EnumerateArray().ToList();
        Assert.Single(payments);
        Assert.Equal(4_000_000m, DecimalOf(payments.Single(), "amount"));

        // §8.5 — alokasi tidak pernah membuat jurnal baru.
        Assert.Equal(journalsBefore, await JournalCountAsync());
        Assert.Equal(new[] { "PaymentAllocated" },
            await AuditActionsAsync("PaymentAllocation", IdOf(data.GetProperty("allocation"))));
    }

    [Fact]
    public async Task AlokasiPenuh_MenjadiPaid()
    {
        var (receivableId, customerId, paymentId) = await ArFlowAsync();
        var data = await PostAndGetDataAsync("/api/v1/payment-allocations",
            AllocationPayload(paymentId, receivableId, customerId, 10_000_000m, true), HttpStatusCode.Created);
        Assert.Equal(0m, data.GetProperty("outstanding").GetDecimal());
        Assert.Equal("Paid", data.GetProperty("status").GetString());

        var detail = await GetAsync($"/api/v1/receivables/{receivableId}");
        Assert.Equal("Paid", detail.GetProperty("status").GetString());
        Assert.Equal(0m, DecimalOf(detail, "outstandingAmount"));
    }

    [Fact]
    public async Task Alokasi_MenolakMelebihiOutstanding()
    {
        var customerId = await CreateCustomerAsync("ALLOC-OUT1", "PT Outstanding", PiutangCoa);
        var receivable = await PostNewReceivableAsync(customerId, 5_000_000m, new DateOnly(2026, 1, 15));
        var receivableId = IdOf(receivable);
        var paymentId = await PostNewCashReceiptAsync(10_000_000m, new DateOnly(2026, 1, 20));

        var message = await ExpectMessageAsync("/api/v1/payment-allocations",
            AllocationPayload(paymentId, receivableId, customerId, 6_000_000m, true),
            HttpStatusCode.BadRequest);
        Assert.Equal("Alokasi melebihi sisa outstanding transaksi.", message);
    }

    [Fact]
    public async Task Alokasi_MenolakMelebihiNominalPembayaran()
    {
        var (receivableId, customerId, _) = await ArFlowAsync(subjectAmount: 10_000_000m, paymentAmount: 4_000_000m);
        var message = await ExpectMessageAsync("/api/v1/payment-allocations",
            AllocationPayload(await PostNewCashReceiptAsync(4_000_000m, new DateOnly(2026, 1, 21)),
                receivableId, customerId, 5_000_000m, true),
            HttpStatusCode.BadRequest);
        Assert.Equal("Alokasi melebihi nominal pembayaran yang tersedia.", message);
    }

    [Fact]
    public async Task Alokasi_DuplikDitolak()
    {
        var (receivableId, customerId, paymentId) = await ArFlowAsync();
        await PostAndGetDataAsync("/api/v1/payment-allocations",
            AllocationPayload(paymentId, receivableId, customerId, 3_000_000m, true), HttpStatusCode.Created);
        var message = await ExpectMessageAsync("/api/v1/payment-allocations",
            AllocationPayload(paymentId, receivableId, customerId, 3_000_000m, true),
            HttpStatusCode.Conflict);
        Assert.Contains("sudah dialokasikan", message);
    }

    [Fact]
    public async Task Alokasi_PihakTidakSesuai_Ditolak()
    {
        var (receivableId, _, paymentId) = await ArFlowAsync();
        var otherCustomer = await CreateCustomerAsync("ALLOC-OTH2", "PT Pihak Lain", PiutangCoa);
        var message = await ExpectMessageAsync("/api/v1/payment-allocations",
            AllocationPayload(paymentId, receivableId, otherCustomer, 1_000_000m, true),
            HttpStatusCode.BadRequest);
        Assert.Contains("sesuai", message);
    }

    [Fact]
    public async Task Alokasi_ArahTidakSesuai_Ditolak()
    {
        var (receivableId, customerId, _) = await ArFlowAsync();
        // Pengeluaran kas (bukan penerimaan) mencoba menutup piutang.
        var wrongKind = await CreateCashPaymentAsync(2_000_000m, new DateOnly(2026, 1, 22), BebanCoa);
        var paymentId = IdOf(await PostCashAsync(IdOf(wrongKind)));
        var message = await ExpectMessageAsync("/api/v1/payment-allocations",
            AllocationPayload(paymentId, receivableId, customerId, 1_000_000m, true),
            HttpStatusCode.BadRequest);
        Assert.Contains("Receipt", message);
    }

    [Fact]
    public async Task Alokasi_CounterpartTidakSesuai_Ditolak()
    {
        var customerId = await CreateCustomerAsync("ALLOC-CTR1", "PT Counterpart", PiutangCoa);
        var receivable = await PostNewReceivableAsync(customerId, 5_000_000m, new DateOnly(2026, 1, 15));
        var receivableId = IdOf(receivable);
        // Penerimaan ke rekening lain (Kas Kecil) — bukan ke akun piutang receivable.
        var receipt = await CreateCashReceiptAsync(5_000_000m, new DateOnly(2026, 1, 20), KasKecilCoa);
        var paymentId = IdOf(await PostCashAsync(IdOf(receipt)));

        var message = await ExpectMessageAsync("/api/v1/payment-allocations",
            AllocationPayload(paymentId, receivableId, customerId, 1_000_000m, true),
            HttpStatusCode.BadRequest);
        Assert.Contains("akun piutang", message);
    }

    [Fact]
    public async Task Alokasi_PembayaranDraft_Ditolak()
    {
        var (receivableId, customerId, _) = await ArFlowAsync();
        var draft = await CreateCashReceiptAsync(3_000_000m, new DateOnly(2026, 1, 23), PiutangCoa);
        var message = await ExpectMessageAsync("/api/v1/payment-allocations",
            AllocationPayload(IdOf(draft), receivableId, customerId, 1_000_000m, true),
            HttpStatusCode.Conflict);
        Assert.Equal("Pembayaran harus berstatus Posted untuk dialokasikan.", message);
    }

    [Fact]
    public async Task Alokasi_SubjekDraftDitolak()
    {
        var customerId = await CreateCustomerAsync("ALLOC-DRF1", "PT Subjek Draft", PiutangCoa);
        var draftReceivable = await CreateReceivableAsync(customerId, 5_000_000m, new DateOnly(2026, 1, 15));
        var paymentId = await PostNewCashReceiptAsync(5_000_000m, new DateOnly(2026, 1, 20));

        var message = await ExpectMessageAsync("/api/v1/payment-allocations",
            AllocationPayload(paymentId, IdOf(draftReceivable), customerId, 1_000_000m, true),
            HttpStatusCode.Conflict);
        Assert.Contains("Draft", message);
    }

    [Fact]
    public async Task Alokasi_SubjekLunasAtauReverse_Ditolak()
    {
        var (receivableId, customerId, paymentId) = await ArFlowAsync(subjectAmount: 2_000_000m);
        await PostAndGetDataAsync("/api/v1/payment-allocations",
            AllocationPayload(paymentId, receivableId, customerId, 2_000_000m, true), HttpStatusCode.Created);

        var secondPayment = await PostNewCashReceiptAsync(1_000_000m, new DateOnly(2026, 1, 24));
        var paidMessage = await ExpectMessageAsync("/api/v1/payment-allocations",
            AllocationPayload(secondPayment, receivableId, customerId, 500_000m, true),
            HttpStatusCode.Conflict);
        Assert.Contains("lunas", paidMessage);

        var reversed = await PostNewReceivableAsync(customerId, 3_000_000m, new DateOnly(2026, 1, 16));
        var reversedId = IdOf(reversed);
        await PostAndGetDataAsync($"/api/v1/receivables/{reversedId}/reverse",
            new { reversalDate = (DateOnly?)null });
        var reversedMessage = await ExpectMessageAsync("/api/v1/payment-allocations",
            AllocationPayload(secondPayment, reversedId, customerId, 500_000m, true),
            HttpStatusCode.Conflict);
        Assert.Contains("di-reverse", reversedMessage);
    }

    [Fact]
    public async Task Receivable_DenganAlokasi_TidakBisaDireverse()
    {
        // Amendmen keputusan §3: alokasi aktif memblokir reversal agar subledger ≠ GL.
        var (receivableId, customerId, paymentId) = await ArFlowAsync(subjectAmount: 4_000_000m);
        await PostAndGetDataAsync("/api/v1/payment-allocations",
            AllocationPayload(paymentId, receivableId, customerId, 2_000_000m, true), HttpStatusCode.Created);

        var message = await ExpectMessageAsync($"/api/v1/receivables/{receivableId}/reverse",
            new { reversalDate = (DateOnly?)null }, HttpStatusCode.Conflict);
        Assert.Contains("memiliki alokasi pembayaran", message);

        // Setelah seluruh alokasi dilepas — reversal kembali diperbolehkan.
        var list = await GetAsync($"/api/v1/payment-allocations?receivableId={receivableId}");
        var allocationId = IdOf(ItemsOf(list).Single());
        await SendWithCsrfAsync($"/api/v1/payment-allocations/{allocationId}", null, HttpMethod.Delete);
        var reversed = await PostAndGetDataAsync($"/api/v1/receivables/{receivableId}/reverse",
            new { reversalDate = (DateOnly?)null });
        Assert.Equal("Reversed", reversed.GetProperty("status").GetString());
    }

    [Fact]
    public async Task HapusAlokasi_MemulihkanOutstandingDanStatus()
    {
        var (receivableId, customerId, paymentId) = await ArFlowAsync();
        var created = await PostAndGetDataAsync("/api/v1/payment-allocations",
            AllocationPayload(paymentId, receivableId, customerId, 4_000_000m, true), HttpStatusCode.Created);
        var allocationId = IdOf(created.GetProperty("allocation"));
        Assert.Equal(new[] { "PaymentAllocated" }, await AuditActionsAsync("PaymentAllocation", allocationId));

        using var deleted = await SendWithCsrfAsync($"/api/v1/payment-allocations/{allocationId}",
            null, HttpMethod.Delete);
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);

        var detail = await GetAsync($"/api/v1/receivables/{receivableId}");
        Assert.Equal("Open", detail.GetProperty("status").GetString());
        Assert.Equal(10_000_000m, DecimalOf(detail, "outstandingAmount"));
        Assert.Equal(new[] { "PaymentAllocated", "PaymentUnallocated" },
            await AuditActionsAsync("PaymentAllocation", allocationId));

        using var again = await SendWithCsrfAsync($"/api/v1/payment-allocations/{allocationId}",
            null, HttpMethod.Delete);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task AlokasiParalel_TidakMelebihiNominalPembayaran()
    {
        // Satu penerimaan Rp10 juta diadu 6 permintaan paralel (masing-masing Rp2 juta ke
        // piutang berbeda). Advisory lock memaksa antrean → tepat 5 sukses, 1 ditolak karena
        // nominal pembayaran habis; total dialokasikan tidak pernah melebihi Rp10 juta.
        var customerId = await CreateCustomerAsync("ALLOC-PAR1", "PT Paralel", PiutangCoa);
        var receivableIds = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            var receivable = await PostNewReceivableAsync(customerId, 4_000_000m, new DateOnly(2026, 1, 15));
            receivableIds.Add(IdOf(receivable));
        }
        var paymentId = await PostNewCashReceiptAsync(10_000_000m, new DateOnly(2026, 1, 20));

        var responses = await Task.WhenAll(receivableIds.Select(id =>
            SendWithCsrfAsync("/api/v1/payment-allocations",
                AllocationPayload(paymentId, id, customerId, 2_000_000m, true))));

        var ok = responses.Count(r => r.StatusCode == HttpStatusCode.Created);
        var failures = new List<string>();
        foreach (var r in responses.Where(r => r.StatusCode != HttpStatusCode.Created))
            failures.Add($"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        foreach (var response in responses) response.Dispose();
        Assert.True(ok == 5,
            $"Expected 5 Created, got {ok}. Failures: {(failures.Count == 0 ? "-" : string.Join(" | ", failures))}");
        var rejected = responses.Count(r => r.StatusCode == HttpStatusCode.BadRequest);
        Assert.Equal(1, rejected);

        decimal allocated = 0m;
        foreach (var id in receivableIds) allocated += await AllocatedTotalAsync(id);
        Assert.Equal(10_000_000m, allocated);

        // 5 piutang menerima Rp2 juta → masing-masing sisa Rp2 juta (PartiallyPaid);
        // 1 piutang tanpa alokasi tetap Open Rp4 juta. Tidak ada yang melewati nol.
        var partiallyPaid = 0;
        var untouched = 0;
        foreach (var id in receivableIds)
        {
            var detail = await GetAsync($"/api/v1/receivables/{id}");
            var status = detail.GetProperty("status").GetString();
            var outstanding = DecimalOf(detail, "outstandingAmount");
            Assert.True(outstanding >= 0m);
            if (status == "PartiallyPaid")
            {
                Assert.Equal(2_000_000m, outstanding);
                partiallyPaid++;
            }
            else
            {
                Assert.Equal("Open", status);
                Assert.Equal(4_000_000m, outstanding);
                untouched++;
            }
        }
        Assert.Equal(5, partiallyPaid);
        Assert.Equal(1, untouched);
    }

    [Fact]
    public async Task AlokasiBank_PenerimaanBankDiterima()
    {
        var customerId = await CreateCustomerAsync("ALLOC-BNK1", "PT Bank", PiutangCoa);
        var receivable = await PostNewReceivableAsync(customerId, 6_000_000m, new DateOnly(2026, 1, 15));
        var receivableId = IdOf(receivable);
        var receipt = await CreateBankReceiptAsync(6_000_000m, new DateOnly(2026, 1, 20), PiutangCoa);
        var bankPaymentId = IdOf(await PostBankAsync(IdOf(receipt)));

        var data = await PostAndGetDataAsync("/api/v1/payment-allocations",
            AllocationPayload(bankPaymentId, receivableId, customerId, 6_000_000m, true, PaymentKind.Bank),
            HttpStatusCode.Created);
        Assert.Equal("Bank", data.GetProperty("allocation").GetProperty("paymentKind").GetString());
        Assert.Equal("Paid", data.GetProperty("status").GetString());

        var list = await GetAsync($"/api/v1/payment-allocations?paymentKind=Bank");
        Assert.Single(ItemsOf(list));
    }

    [Fact]
    public async Task AlokasiPayable_MenurunkanOutstandingUtang()
    {
        var supplierId = await CreateSupplierAsync("ALLOC-SUP1", "PT Pemasok Bayar", UtangCoa);
        var payable = await CreatePayableAsync(supplierId, 8_000_000m, new DateOnly(2026, 1, 15));
        var payableId = IdOf(payable);
        await PostPayableAsync(payableId);

        var cashPayment = await CreateCashPaymentAsync(8_000_000m, new DateOnly(2026, 1, 20), UtangCoa);
        var paymentId = IdOf(await PostCashAsync(IdOf(cashPayment)));

        var data = await PostAndGetDataAsync("/api/v1/payment-allocations",
            AllocationPayload(paymentId, payableId, supplierId, 3_000_000m, false),
            HttpStatusCode.Created);
        Assert.Equal(5_000_000m, data.GetProperty("outstanding").GetDecimal());
        Assert.Equal("PartiallyPaid", data.GetProperty("status").GetString());

        // Alokasi kedua dari pembayaran BERBEDA — satu pasangan (pembayaran, subjek) hanya
        // boleh satu baris alokasi (unique index §8.4); menambah harus lewat pembayaran baru.
        var secondPaymentId = IdOf(await PostCashAsync(IdOf(await CreateCashPaymentAsync(
            5_000_000m, new DateOnly(2026, 1, 22), UtangCoa))));
        await PostAndGetDataAsync("/api/v1/payment-allocations",
            AllocationPayload(secondPaymentId, payableId, supplierId, 5_000_000m, false), HttpStatusCode.Created);
        var detail = await GetAsync($"/api/v1/payables/{payableId}");
        Assert.Equal("Paid", detail.GetProperty("status").GetString());
        Assert.Equal(0m, DecimalOf(detail, "outstandingAmount"));

        // Arah terbalik: penerimaan kas tidak boleh menutup utang.
        var receipt = await CreateCashReceiptAsync(1_000_000m, new DateOnly(2026, 1, 21), UtangCoa);
        var wrongDirection = await ExpectMessageAsync("/api/v1/payment-allocations",
            AllocationPayload(IdOf(await PostCashAsync(IdOf(receipt))), payableId, supplierId, 500_000m, false),
            HttpStatusCode.BadRequest);
        Assert.Contains("pengeluaran", wrongDirection);
    }

    [Fact]
    public async Task TransaksiKas_DenganAlokasi_TidakBisaDireverse()
    {
        // Amendmen keputusan §3 (sisi pembayaran): alokasi aktif memblokir reversal kas agar
        // subledger tidak menunjuk pembayaran yang jurnalnya sudah dibalik.
        var (receivableId, customerId, paymentId) = await ArFlowAsync(subjectAmount: 4_000_000m);
        var created = await PostAndGetDataAsync("/api/v1/payment-allocations",
            AllocationPayload(paymentId, receivableId, customerId, 2_000_000m, true), HttpStatusCode.Created);
        var allocationId = IdOf(created.GetProperty("allocation"));

        var message = await ExpectMessageAsync($"/api/v1/cash/transactions/{paymentId}/reverse",
            new { reversalDate = (DateOnly?)null }, HttpStatusCode.Conflict);
        Assert.Contains("alokasi", message);

        // Setelah seluruh alokasi dilepas — reversal kembali diperbolehkan.
        using var deleted = await SendWithCsrfAsync($"/api/v1/payment-allocations/{allocationId}",
            null, HttpMethod.Delete);
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        var reversed = await PostAndGetDataAsync($"/api/v1/cash/transactions/{paymentId}/reverse",
            new { reversalDate = (DateOnly?)null });
        Assert.Equal("Reversed", reversed.GetProperty("status").GetString());
    }

    [Fact]
    public async Task TransaksiBank_DenganAlokasi_TidakBisaDireverse()
    {
        var customerId = await CreateCustomerAsync("ALLOC-BRV1", "PT Bank Reverse", PiutangCoa);
        var receivable = await PostNewReceivableAsync(customerId, 5_000_000m, new DateOnly(2026, 1, 15));
        var receivableId = IdOf(receivable);
        var receipt = await CreateBankReceiptAsync(5_000_000m, new DateOnly(2026, 1, 20), PiutangCoa);
        var paymentId = IdOf(await PostBankAsync(IdOf(receipt)));

        var created = await PostAndGetDataAsync("/api/v1/payment-allocations",
            AllocationPayload(paymentId, receivableId, customerId, 1_000_000m, true, PaymentKind.Bank),
            HttpStatusCode.Created);
        var allocationId = IdOf(created.GetProperty("allocation"));

        var message = await ExpectMessageAsync($"/api/v1/bank/transactions/{paymentId}/reverse",
            new { reversalDate = (DateOnly?)null }, HttpStatusCode.Conflict);
        Assert.Contains("alokasi", message);

        using var deleted = await SendWithCsrfAsync($"/api/v1/payment-allocations/{allocationId}",
            null, HttpMethod.Delete);
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        var reversed = await PostAndGetDataAsync($"/api/v1/bank/transactions/{paymentId}/reverse",
            new { reversalDate = (DateOnly?)null });
        Assert.Equal("Reversed", reversed.GetProperty("status").GetString());
    }
}
