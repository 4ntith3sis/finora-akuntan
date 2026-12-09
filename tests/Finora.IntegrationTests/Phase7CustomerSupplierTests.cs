using System.Net;

namespace Finora.IntegrationTests;

/// <summary>
/// Phase 7 §15.1–§15.2 — Customer &amp; Supplier: otorisasi (anon 401, Viewer baca-saja,
/// mutasi Administrator + CSRF), validasi kode/nama/akun pemetaan/syarat bayar, kode unik,
/// update tanpa perubahan, aktif/nonaktif beserta audit (CustomerDeactivated vs
/// CustomerUpdated saat aktivasi), penolakan hapus fisik, pencarian + pagination, serta
/// cermin pemasok.
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase7CustomerSupplierTests : Phase7TestBase
{
    private static object CustomerPayload(string code = "CUST-001", string name = "PT Maju Jaya",
        Guid? accountId = null, int terms = 30, string? email = null) => new
    {
        customerCode = code,
        name,
        contactPerson = (string?)null,
        email,
        phone = (string?)null,
        address = (string?)null,
        taxIdentificationNumber = (string?)null,
        receivableAccountId = accountId,
        paymentTermsDays = terms
    };

    // ---------- 15.1 customer ----------

    [Fact]
    public async Task Customer_Anonim_Ditolak401()
    {
        using var list = await SendAnonAsync("/api/v1/customers", method: HttpMethod.Get);
        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        using var create = await SendAnonAsync("/api/v1/customers", CustomerPayload());
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);
    }

    [Fact]
    public async Task Customer_Viewer_HanyaBaca()
    {
        await LoginAsAsync(ViewerEmail);
        using var list = await SendWithCsrfAsync("/api/v1/customers", method: HttpMethod.Get);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        await ExpectStatusAsync("/api/v1/customers", CustomerPayload("VIEW-001", "PT View"), HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"/api/v1/customers/{Guid.NewGuid()}", CustomerPayload(), HttpStatusCode.Forbidden, HttpMethod.Put);
        await ExpectStatusAsync($"/api/v1/customers/{Guid.NewGuid()}/status", new { isActive = false },
            HttpStatusCode.Forbidden, new HttpMethod("PATCH"));
        await LoginAsAsync(AdminEmail);
    }

    [Fact]
    public async Task Customer_Akuntan_TidakBolehMutasi()
    {
        await LoginAsAsync(AccountantEmail);
        await ExpectStatusAsync("/api/v1/customers", CustomerPayload("ACC-001", "PT Akuntan"),
            HttpStatusCode.Forbidden);
        await LoginAsAsync(AdminEmail);
    }

    [Fact]
    public async Task Customer_Create_Valid_MembuatDataDanAudit()
    {
        var data = await PostAndGetDataAsync("/api/v1/customers", CustomerPayload(accountId: PiutangCoa),
            HttpStatusCode.Created);
        var id = IdOf(data);
        Assert.Equal("CUST-001", data.GetProperty("customerCode").GetString());
        Assert.Equal("1104", data.GetProperty("receivableAccountCode").GetString());
        Assert.Equal(30, data.GetProperty("paymentTermsDays").GetInt32());
        Assert.True(data.GetProperty("isActive").GetBoolean());
        Assert.Equal(new[] { "CustomerCreated" }, await AuditActionsAsync("Customer", id));

        var detail = await GetAsync($"/api/v1/customers/{id}");
        Assert.Equal("PT Maju Jaya", detail.GetProperty("name").GetString());

        var list = await GetAsync("/api/v1/customers?page=1&pageSize=50");
        Assert.Contains(ItemsOf(list), item => IdOf(item) == id);
    }

    [Fact]
    public async Task Customer_Create_MenolakInputTidakValid()
    {
        await ExpectMessageAsync("/api/v1/customers", CustomerPayload(name: "  "), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/customers", CustomerPayload(code: "bad code!"), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/customers", CustomerPayload(email: "bukan-email"), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/customers", CustomerPayload(terms: -1), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/customers", CustomerPayload(accountId: UtangCoa), HttpStatusCode.BadRequest);
        await ExpectMessageAsync("/api/v1/customers", CustomerPayload(accountId: Guid.NewGuid()), HttpStatusCode.BadRequest);

        var headerId = await HeaderAccountIdAsync();
        var headerMessage = await ExpectMessageAsync("/api/v1/customers", CustomerPayload(accountId: headerId),
            HttpStatusCode.BadRequest);
        Assert.Contains("header", headerMessage);

        await CreateCustomerAsync("DUP-001", "PT Duplikat");
        var duplicate = await ExpectMessageAsync("/api/v1/customers", CustomerPayload(code: "DUP-001"),
            HttpStatusCode.Conflict);
        Assert.Equal("Kode pelanggan sudah digunakan.", duplicate);
    }

    [Fact]
    public async Task Customer_Update_MemperbaruiDanMencatatAudit()
    {
        var id = await CreateCustomerAsync("UPD-001", "PT Lama");
        var payload = new
        {
            customerCode = "UPD-001",
            name = "PT Baru",
            contactPerson = (string?)null,
            email = (string?)null,
            phone = (string?)null,
            address = (string?)null,
            taxIdentificationNumber = (string?)null,
            receivableAccountId = (Guid?)null,
            paymentTermsDays = 45
        };
        var updated = await PostAndGetDataAsync($"/api/v1/customers/{id}", payload, HttpStatusCode.OK, HttpMethod.Put);
        Assert.Equal("PT Baru", updated.GetProperty("name").GetString());
        Assert.Equal(45, updated.GetProperty("paymentTermsDays").GetInt32());
        Assert.Equal(new[] { "CustomerCreated", "CustomerUpdated" },
            await AuditActionsAsync("Customer", id));

        // Tanpa perubahan → tidak ada audit baru.
        var unchangedMessage = await ExpectMessageAsync($"/api/v1/customers/{id}", payload,
            HttpStatusCode.OK, HttpMethod.Put);
        Assert.Equal("Tidak ada perubahan pada pelanggan.", unchangedMessage);
        Assert.Equal(new[] { "CustomerCreated", "CustomerUpdated" },
            await AuditActionsAsync("Customer", id));

        await CreateCustomerAsync("UPD-002", "PT Kedua");
        var conflict = await ExpectMessageAsync($"/api/v1/customers/{id}", new
        {
            customerCode = "UPD-002",
            name = "PT Baru",
            contactPerson = (string?)null,
            email = (string?)null,
            phone = (string?)null,
            address = (string?)null,
            taxIdentificationNumber = (string?)null,
            receivableAccountId = (Guid?)null,
            paymentTermsDays = 45
        }, HttpStatusCode.Conflict, HttpMethod.Put);
        Assert.Equal("Kode pelanggan sudah digunakan.", conflict);

        using var missing = await SendWithCsrfAsync($"/api/v1/customers/{Guid.NewGuid()}", payload, HttpMethod.Put);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Customer_Status_MencatatDeaktivasiDanAktivasi()
    {
        var id = await CreateCustomerAsync("STA-001", "PT Status");
        var deactivated = await PostAndGetDataAsync($"/api/v1/customers/{id}/status",
            new { isActive = false }, HttpStatusCode.OK, new HttpMethod("PATCH"));
        Assert.False(deactivated.GetProperty("isActive").GetBoolean());
        Assert.Equal(new[] { "CustomerCreated", "CustomerDeactivated" },
            await AuditActionsAsync("Customer", id));

        var reactivated = await PostAndGetDataAsync($"/api/v1/customers/{id}/status",
            new { isActive = true }, HttpStatusCode.OK, new HttpMethod("PATCH"));
        Assert.True(reactivated.GetProperty("isActive").GetBoolean());
        // Whitelist §14 tanpa CustomerActivated — aktivasi tercatat sebagai CustomerUpdated.
        Assert.Equal(new[] { "CustomerCreated", "CustomerDeactivated", "CustomerUpdated" },
            await AuditActionsAsync("Customer", id));

        var unchangedMessage = await ExpectMessageAsync($"/api/v1/customers/{id}/status",
            new { isActive = true }, HttpStatusCode.OK, new HttpMethod("PATCH"));
        Assert.Equal("Status pelanggan tidak berubah.", unchangedMessage);
    }

    [Fact]
    public async Task Customer_TidakMemilikiEndpointHapus()
    {
        var id = await CreateCustomerAsync("DEL-001", "PT Dihapus");
        using var response = await SendWithCsrfAsync($"/api/v1/customers/{id}", null, HttpMethod.Delete);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        // Data tetap ada (tidak ada hapus fisik) dan masih terbaca.
        var detail = await GetAsync($"/api/v1/customers/{id}");
        Assert.Equal("DEL-001", detail.GetProperty("customerCode").GetString());
    }

    [Fact]
    public async Task Customer_DenganTransaksi_TetapDapatDinonaktifkan()
    {
        var id = await CreateCustomerAsync("TRA-001", "PT Bertransaksi", PiutangCoa);
        await PostNewReceivableAsync(id, 100_000m, new DateOnly(2026, 1, 10));

        var deactivated = await PostAndGetDataAsync($"/api/v1/customers/{id}/status",
            new { isActive = false }, HttpStatusCode.OK, new HttpMethod("PATCH"));
        Assert.False(deactivated.GetProperty("isActive").GetBoolean());

        // Transaksi lama tetap terbaca; hanya pembuatan baru yang ditolak.
        var list = await GetAsync($"/api/v1/receivables?customerId={id}");
        Assert.Single(ItemsOf(list));
        var blocked = await ExpectMessageAsync("/api/v1/receivables", new
        {
            customerId = id,
            transactionDate = new DateOnly(2026, 1, 20),
            dueDate = (DateOnly?)null,
            description = "Larangan pelanggan nonaktif",
            referenceNumber = (string?)null,
            amount = 50_000m,
            receivableAccountId = (Guid?)null,
            counterpartAccountId = PendapatanCoa
        }, HttpStatusCode.BadRequest);
        Assert.Contains("nonaktif", blocked);
    }

    [Fact]
    public async Task Customer_List_MencariDanMemfilter()
    {
        await CreateCustomerAsync("SEE-001", "PT Alpha Nusantara");
        await CreateCustomerAsync("SEE-002", "PT Beta Mandiri");
        await CreateCustomerAsync("SEE-003", "PT Gamma Sejahtera");

        var page = await GetAsync("/api/v1/customers?search=SEE-&page=1&pageSize=2");
        Assert.Equal(3, page.GetProperty("total").GetInt32());
        Assert.Equal(2, ItemsOf(page).Count);

        var byName = await GetAsync("/api/v1/customers?search=Beta");
        var single = ItemsOf(byName).Single();
        Assert.Equal("SEE-002", single.GetProperty("customerCode").GetString());

        var inactive = await PostAndGetDataAsync($"/api/v1/customers/{IdOf(single)}/status",
            new { isActive = false }, HttpStatusCode.OK, new HttpMethod("PATCH"));
        Assert.False(inactive.GetProperty("isActive").GetBoolean());
        var filtered = await GetAsync("/api/v1/customers?active=false");
        Assert.Contains(ItemsOf(filtered), item => IdOf(item) == IdOf(single));
    }

    // ---------- 15.2 pemasok ----------

    private static object SupplierPayload(string code = "SUPP-001", string name = "PT Supplier Utama",
        Guid? accountId = null, int terms = 0) => new
    {
        supplierCode = code,
        name,
        contactPerson = (string?)null,
        email = (string?)null,
        phone = (string?)null,
        address = (string?)null,
        taxIdentificationNumber = (string?)null,
        payableAccountId = accountId,
        paymentTermsDays = terms
    };

    [Fact]
    public async Task Supplier_Create_ValidasiDanSukses()
    {
        var nameIssue = await ExpectMessageAsync("/api/v1/suppliers", SupplierPayload(name: ""),
            HttpStatusCode.BadRequest);
        Assert.Equal("Nama pemasok wajib diisi.", nameIssue);

        var typeIssue = await ExpectMessageAsync("/api/v1/suppliers", SupplierPayload(accountId: PiutangCoa),
            HttpStatusCode.BadRequest);
        Assert.Contains("Liabilitas", typeIssue);

        await CreateSupplierAsync("DUP-S01", "PT Duplikat");
        var duplicate = await ExpectMessageAsync("/api/v1/suppliers", SupplierPayload(code: "DUP-S01"),
            HttpStatusCode.Conflict);
        Assert.Equal("Kode pemasok sudah digunakan.", duplicate);

        var data = await PostAndGetDataAsync("/api/v1/suppliers",
            SupplierPayload(accountId: UtangCoa, terms: 14), HttpStatusCode.Created);
        var id = IdOf(data);
        Assert.Equal("2101", data.GetProperty("payableAccountCode").GetString());
        Assert.Equal(14, data.GetProperty("paymentTermsDays").GetInt32());
        Assert.Equal(new[] { "SupplierCreated" }, await AuditActionsAsync("Supplier", id));
    }

    [Fact]
    public async Task Supplier_Status_DanOtorisasi()
    {
        var id = await CreateSupplierAsync("SUPP-A01", "PT Status Pemasok");
        var deactivated = await PostAndGetDataAsync($"/api/v1/suppliers/{id}/status",
            new { isActive = false }, HttpStatusCode.OK, new HttpMethod("PATCH"));
        Assert.False(deactivated.GetProperty("isActive").GetBoolean());
        Assert.Equal(new[] { "SupplierCreated", "SupplierDeactivated" },
            await AuditActionsAsync("Supplier", id));

        await LoginAsAsync(ViewerEmail);
        await ExpectStatusAsync("/api/v1/suppliers", SupplierPayload("V-001", "PT Viewer"),
            HttpStatusCode.Forbidden);
        await LoginAsAsync(AdminEmail);

        using var anon = await SendAnonAsync("/api/v1/suppliers", method: HttpMethod.Get);
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
    }

    [Fact]
    public async Task Supplier_TidakMemilikiEndpointHapus()
    {
        var id = await CreateSupplierAsync("DEL-S01", "PT Dihapus");
        using var response = await SendWithCsrfAsync($"/api/v1/suppliers/{id}", null, HttpMethod.Delete);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        var detail = await GetAsync($"/api/v1/suppliers/{id}");
        Assert.Equal("DEL-S01", detail.GetProperty("supplierCode").GetString());
    }
}
