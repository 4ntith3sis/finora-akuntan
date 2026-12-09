using System.Net;
using System.Text.Json;
using Finora.Domain;
using Finora.Domain.Entities;

namespace Finora.IntegrationTests;

/// <summary>
/// Phase 8 §15.8 — Ringkasan penjualan &amp; pembelian: hanya faktur Posted yang dihitung,
/// agregat mengikuti seluruh filter, daftar pihak dipaginasi, periode diurutkan, dan
/// status pembayaran/outstanding konsisten dengan subledger.
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase8InvoiceSummaryTests : Phase7TestBase
{
    private static object SalesLine(string description, decimal quantity, decimal unitPrice,
        Guid accountId) => new
    {
        description,
        quantity,
        unit = (string?)null,
        unitPrice,
        discountAmount = 0m,
        revenueAccountId = accountId
    };

    private static object PurchaseLine(string description, decimal quantity, decimal unitPrice,
        Guid accountId) => new
    {
        description,
        quantity,
        unit = (string?)null,
        unitPrice,
        discountAmount = 0m,
        accountId
    };

    private static Guid Id(JsonElement data) => Guid.Parse(data.GetProperty("id").GetString()!);

    [Fact]
    public async Task SalesSummary_HanyaPosted_FilterAgregatDanPaginasi()
    {
        var customerA = await CreateCustomerAsync("CUS-SUM01", "PT Ringkasan A", PiutangCoa);
        var customerB = await CreateCustomerAsync("CUS-SUM02", "PT Ringkasan B", PiutangCoa);

        var paid = await PostSalesInvoiceAsync(Id(await CreateSalesInvoiceAsync(customerA,
            new DateOnly(2026, 1, 10), [SalesLine("Jasa A1", 1m, 100m, PendapatanCoa)])));
        await PostSalesInvoiceAsync(Id(await CreateSalesInvoiceAsync(customerA,
            new DateOnly(2026, 2, 10), [SalesLine("Jasa A2", 1m, 200m, PendapatanCoa)])));
        var reversed = await PostSalesInvoiceAsync(Id(await CreateSalesInvoiceAsync(customerB,
            new DateOnly(2026, 1, 20), [SalesLine("Jasa B", 1m, 300m, PendapatanCoa)])));
        await PostAndGetDataAsync($"/api/v1/sales/invoices/{Id(reversed)}/reverse",
            new { reversalDate = (DateOnly?)null });
        await CreateSalesInvoiceAsync(customerB, new DateOnly(2026, 1, 25),
            [SalesLine("Draft B", 1m, 400m, PendapatanCoa)]);

        var paidReceivableId = Guid.Parse(paid.GetProperty("receivableId").GetString()!);
        var customerId = Guid.Parse(paid.GetProperty("customerId").GetString()!);
        var cashId = await PostNewCashReceiptAsync(100m, new DateOnly(2026, 1, 11));
        await AllocateAsync(PaymentKind.Cash, cashId, paidReceivableId, customerId, 100m);

        var summary = await GetAsync("/api/v1/reports/sales-summary");
        Assert.Equal("Sales", summary.GetProperty("kind").GetString());
        var totals = summary.GetProperty("totals");
        Assert.Equal(2, totals.GetProperty("invoiceCount").GetInt32());
        Assert.Equal(300m, DecimalOf(totals, "totalSales"));
        Assert.Equal(1, totals.GetProperty("paidCount").GetInt32());
        Assert.Equal(100m, DecimalOf(totals, "paidAmount"));
        Assert.Equal(0, totals.GetProperty("partiallyPaidCount").GetInt32());
        Assert.Equal(1, totals.GetProperty("unpaidCount").GetInt32());
        Assert.Equal(200m, DecimalOf(totals, "unpaidAmount"));
        Assert.Equal(200m, DecimalOf(totals, "outstandingAmount"));

        Assert.Equal(1, summary.GetProperty("totalCustomers").GetInt32());
        var byCustomer = summary.GetProperty("byCustomer").EnumerateArray().ToList();
        Assert.Single(byCustomer);
        Assert.Equal(customerA, Guid.Parse(byCustomer[0].GetProperty("customerId").GetString()!));
        Assert.Equal(2, byCustomer[0].GetProperty("invoiceCount").GetInt32());
        Assert.Equal(300m, DecimalOf(byCustomer[0], "totalSales"));
        Assert.Equal(100m, DecimalOf(byCustomer[0], "paidAmount"));
        Assert.Equal(200m, DecimalOf(byCustomer[0], "unpaidAmount"));
        Assert.Equal(200m, DecimalOf(byCustomer[0], "outstandingAmount"));

        var byPeriod = summary.GetProperty("byPeriod").EnumerateArray().ToList();
        Assert.Equal(new[] { "2026-01", "2026-02" },
            byPeriod.Select(x => x.GetProperty("period").GetString()).ToArray());
        Assert.Equal(100m, DecimalOf(byPeriod[0], "totalSales"));
        Assert.Equal(200m, DecimalOf(byPeriod[1], "totalSales"));

        var filtered = await GetAsync($"/api/v1/reports/sales-summary?startDate=2026-02-01&customerId={customerA}");
        Assert.Equal(1, filtered.GetProperty("totals").GetProperty("invoiceCount").GetInt32());
        Assert.Equal(200m, DecimalOf(filtered.GetProperty("totals"), "totalSales"));
        Assert.Single(filtered.GetProperty("byPeriod").EnumerateArray());

        var otherCustomer = await GetAsync($"/api/v1/reports/sales-summary?customerId={customerB}");
        Assert.Equal(0, otherCustomer.GetProperty("totals").GetProperty("invoiceCount").GetInt32());
        Assert.Equal(0m, DecimalOf(otherCustomer.GetProperty("totals"), "totalSales"));
        Assert.Empty(otherCustomer.GetProperty("byCustomer").EnumerateArray());

        var paged = await GetAsync("/api/v1/reports/sales-summary?page=1&pageSize=1");
        Assert.Single(paged.GetProperty("byCustomer").EnumerateArray());
        Assert.Equal(1, paged.GetProperty("totalCustomers").GetInt32());
    }

    [Fact]
    public async Task SalesSummary_Anonim401DanViewerBolehBaca()
    {
        using var anon = await SendAnonAsync("/api/v1/reports/sales-summary", method: HttpMethod.Get);
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
        await LoginAsAsync(ViewerEmail);
        using var viewer = await SendWithCsrfAsync("/api/v1/reports/sales-summary", method: HttpMethod.Get);
        Assert.Equal(HttpStatusCode.OK, viewer.StatusCode);
        await LoginAsAsync(AdminEmail);
    }

    [Fact]
    public async Task PurchaseSummary_HanyaPosted_StatusPembayaranDanFilter()
    {
        var supplierA = await CreateSupplierAsync("SUP-SUM01", "PT Ringkasan Beli A", UtangCoa);
        var supplierB = await CreateSupplierAsync("SUP-SUM02", "PT Ringkasan Beli B", UtangCoa);

        var partial = await PostPurchaseInvoiceAsync(Id(await CreatePurchaseInvoiceAsync(supplierA,
            new DateOnly(2026, 1, 10), [PurchaseLine("Beban A1", 1m, 150m, BebanCoa)])));
        await PostPurchaseInvoiceAsync(Id(await CreatePurchaseInvoiceAsync(supplierA,
            new DateOnly(2026, 2, 10), [PurchaseLine("Beban A2", 1m, 250m, BebanCoa)])));
        var reversed = await PostPurchaseInvoiceAsync(Id(await CreatePurchaseInvoiceAsync(supplierB,
            new DateOnly(2026, 1, 20), [PurchaseLine("Beban B", 1m, 100m, BebanCoa)])));
        await PostAndGetDataAsync($"/api/v1/purchases/invoices/{Id(reversed)}/reverse",
            new { reversalDate = (DateOnly?)null });
        await CreatePurchaseInvoiceAsync(supplierB, new DateOnly(2026, 1, 25),
            [PurchaseLine("Draft B", 1m, 500m, BebanCoa)]);

        var payableId = Guid.Parse(partial.GetProperty("payableId").GetString()!);
        var supplierId = Guid.Parse(partial.GetProperty("supplierId").GetString()!);
        var payment = await CreateCashPaymentAsync(50m, new DateOnly(2026, 1, 11), UtangCoa);
        var cashId = IdOf(await PostCashAsync(IdOf(payment)));
        await AllocateAsync(PaymentKind.Cash, cashId, payableId, supplierId, 50m, isReceivable: false);

        var summary = await GetAsync("/api/v1/reports/purchase-summary");
        Assert.Equal("Purchase", summary.GetProperty("kind").GetString());
        var totals = summary.GetProperty("totals");
        Assert.Equal(2, totals.GetProperty("invoiceCount").GetInt32());
        Assert.Equal(400m, DecimalOf(totals, "totalPurchases"));
        Assert.Equal(1, totals.GetProperty("partiallyPaidCount").GetInt32());
        Assert.Equal(150m, DecimalOf(totals, "partiallyPaidAmount"));
        Assert.Equal(1, totals.GetProperty("unpaidCount").GetInt32());
        Assert.Equal(250m, DecimalOf(totals, "unpaidAmount"));
        Assert.Equal(350m, DecimalOf(totals, "outstandingAmount"));
        Assert.Equal(1, summary.GetProperty("totalSuppliers").GetInt32());

        var bySupplier = summary.GetProperty("bySupplier").EnumerateArray().ToList();
        Assert.Single(bySupplier);
        Assert.Equal(supplierA, Guid.Parse(bySupplier[0].GetProperty("supplierId").GetString()!));
        Assert.Equal(400m, DecimalOf(bySupplier[0], "totalPurchases"));
        Assert.Equal(150m, DecimalOf(bySupplier[0], "partiallyPaidAmount"));
        Assert.Equal(250m, DecimalOf(bySupplier[0], "unpaidAmount"));
        Assert.Equal(350m, DecimalOf(bySupplier[0], "outstandingAmount"));

        var filtered = await GetAsync(
            $"/api/v1/reports/purchase-summary?startDate=2026-02-01&supplierId={supplierA}");
        Assert.Equal(1, filtered.GetProperty("totals").GetProperty("invoiceCount").GetInt32());
        Assert.Equal(250m, DecimalOf(filtered.GetProperty("totals"), "totalPurchases"));
        Assert.Equal(250m, DecimalOf(filtered.GetProperty("totals"), "outstandingAmount"));

        var other = await GetAsync($"/api/v1/reports/purchase-summary?supplierId={supplierB}");
        Assert.Equal(0, other.GetProperty("totals").GetProperty("invoiceCount").GetInt32());
        Assert.Empty(other.GetProperty("bySupplier").EnumerateArray());

        var badRange = await ExpectMessageAsync(
            "/api/v1/reports/purchase-summary?startDate=2026-03-01&endDate=2026-02-01", null,
            HttpStatusCode.BadRequest, HttpMethod.Get);
        Assert.Contains("Tanggal akhir", badRange);
    }
}
