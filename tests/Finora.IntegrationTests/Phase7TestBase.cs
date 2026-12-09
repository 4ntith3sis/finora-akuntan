using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Finora.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Finora.IntegrationTests;

/// <summary>
/// Fixture bersama seluruh kelas uji Phase 7 — meniru pola fixture per-fase (reset
/// terisolasi per kelas, seed COA/periode/perusahaan/user, login Administrator, CSRF,
/// registry kas + bank lewat API). TRUNCATE mencakup tabel Phase 3/6/7 karena subledger
/// saling ber-FK dengan jurnal, transaksi kas/bank, dan antar sesama.
/// Kelas turunan menambahkan skenario §15.1–§15.7 sendiri di atas fixture ini.
/// </summary>
public abstract class Phase7TestBase : IAsyncLifetime
{
    protected const string Password = "Strong-pass-123!";
    protected static readonly string ArNumberPattern = @"^AR-2026-\d{6}$";
    protected static readonly string ApNumberPattern = @"^AP-2026-\d{6}$";
    protected static readonly string JournalPattern = @"^JV-2026-\d{6}$";

    private readonly string? _connection = Environment.GetEnvironmentVariable("FINORA_TEST_CONNECTION");
    private WebApplicationFactory<Program>? _factory;
    private HttpClient? _client;
    private HttpClient? _anon;
    private string _csrf = "";
    protected string AdminEmail = "";
    protected string AccountantEmail = "";
    protected string ViewerEmail = "";

    // COA uji.
    protected Guid KasCoa;
    protected Guid BankCoa;
    protected Guid PiutangCoa;
    protected Guid UtangCoa;
    protected Guid PendapatanCoa;
    protected Guid BebanCoa;
    protected Guid KasKecilCoa;
    protected Guid PendapatanJasaCoa;
    protected Guid PendapatanBarangCoa;
    protected Guid BebanListrikCoa;
    protected Guid PeralatanCoa;

    // Registry pembayaran (dibuat lewat API).
    protected Guid CashAccountId;
    protected Guid BankAccountId;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_connection))
            throw new InvalidOperationException("Set FINORA_TEST_CONNECTION to a dedicated isolated PostgreSQL test database.");
        if (_connection.Contains("finora_dev", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("FINORA_TEST_CONNECTION must not target finora_dev.");
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Development");
            web.ConfigureTestServices(services =>
            {
                services.AddDbContext<FinoraDbContext>(options => options.UseNpgsql(_connection));
            });
        });
        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true, AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        _anon = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        await db.Database.MigrateAsync();

        // Reset terisolasi: seluruh tabel yang di-FK-able ikut di-truncate agar fase lain
        // bebas kontaminasi balik (Receipt jurnal, transaksi kas/bank, dan subledger Phase 7).
        await db.Database.ExecuteSqlRawAsync("""TRUNCATE TABLE "PeriodEndChecklistResults", "PeriodEndAdjustments", "PeriodEndClosings", "PeriodEndValidations", "PeriodEndWorkflows", "YearEndClosingSettings", "JournalEntries", "JournalLines", "CashTransactions", "BankTransactions", "StatementLines", "CashAccounts", "BankAccounts", "BankReconciliations", "TransactionSequences", "PaymentAllocations", "SalesInvoiceLines", "PurchaseInvoiceLines", "SalesInvoices", "PurchaseInvoices", "Receivables", "Payables", "Customers", "Suppliers", "FixedAssetDisposals", "DepreciationSchedules", "FixedAssets", "FixedAssetCategories" """);
        await db.Database.ExecuteSqlRawAsync("DELETE FROM \"JournalSequences\"");
        await db.AuditLogs.ExecuteDeleteAsync();
        await db.FinancialNotes.ExecuteDeleteAsync();
        await db.FiscalPeriods.ExecuteDeleteAsync();
        await db.Accounts.ExecuteUpdateAsync(s => s.SetProperty(x => x.ParentAccountId, x => (Guid?)null));
        await db.Accounts.ExecuteDeleteAsync();
        await db.Companies.ExecuteDeleteAsync();

        foreach (var roleName in new[] { "Administrator", "Accountant", "Viewer" })
        {
            if (!await db.Roles.AnyAsync(role => role.Name == roleName))
                db.Roles.Add(new AppRole { Id = Guid.NewGuid(), Name = roleName, NormalizedName = roleName.ToUpperInvariant() });
        }
        await db.SaveChangesAsync();

        await SeedFixtureAsync(db);

        AdminEmail = await CreateUserWithRoleAsync(db, "Administrator", "admin");
        AccountantEmail = await CreateUserWithRoleAsync(db, "Accountant", "accountant");
        ViewerEmail = await CreateUserWithRoleAsync(db, "Viewer", "viewer");
        await FetchCsrfAsync();
        await LoginAsAsync(AdminEmail);
        await SeedRegistryAsync();
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        _anon?.Dispose();
        if (_factory is not null) await _factory.DisposeAsync();
    }

    // ---------- fixture ----------

    private async Task SeedFixtureAsync(FinoraDbContext db)
    {
        var headerAsset = AddAccount("1000", "ASET", AccountType.Asset, null, true);
        var headerLancar = AddAccount("1100", "ASET LANCAR", AccountType.Asset, headerAsset, true);
        var headerLiability = AddAccount("2000", "LIABILITAS", AccountType.Liability, null, true);
        var headerEquity = AddAccount("3000", "EKUITAS", AccountType.Equity, null, true);
        var headerRevenue = AddAccount("4000", "PENDAPATAN", AccountType.Revenue, null, true);
        var headerExpense = AddAccount("5000", "BEBAN", AccountType.Expense, null, true);

        KasCoa = AddAccount("1101", "Kas", AccountType.Asset, headerLancar, false);
        BankCoa = AddAccount("1102", "Bank BCA", AccountType.Asset, headerLancar, false);
        PiutangCoa = AddAccount("1104", "Piutang Usaha", AccountType.Asset, headerLancar, false);
        KasKecilCoa = AddAccount("1105", "Kas Kecil", AccountType.Asset, headerLancar, false);
        UtangCoa = AddAccount("2101", "Utang Usaha", AccountType.Liability, headerLiability, false);
        AddAccount("3001", "Modal Pemilik", AccountType.Equity, headerEquity, false);
        PendapatanCoa = AddAccount("4001", "Pendapatan Usaha", AccountType.Revenue, headerRevenue, false);
        PendapatanJasaCoa = AddAccount("4002", "Pendapatan Jasa", AccountType.Revenue, headerRevenue, false);
        PendapatanBarangCoa = AddAccount("4003", "Pendapatan Barang", AccountType.Revenue, headerRevenue, false);
        BebanCoa = AddAccount("5001", "Beban Gaji", AccountType.Expense, headerExpense, false);
        BebanListrikCoa = AddAccount("5002", "Beban Listrik", AccountType.Expense, headerExpense, false);
        PeralatanCoa = AddAccount("1201", "Peralatan Kantor", AccountType.Asset, headerLancar, false);

        // Periode fiskal: Nov 2025 – Mar 2026 Open (default), Oktober 2025 Closed khusus
        // uji penolakan posting, dua tahunan sebagai wadah induk (CK_FiscalPeriods_AnnualParent:
        // monthly wajib menunjuk induk annual).
        var annual2025 = new FiscalPeriod
        {
            Id = Guid.NewGuid(), Name = "Tahunan 2025",
            StartDate = new DateOnly(2025, 1, 1), EndDate = new DateOnly(2025, 12, 31),
            PeriodType = FiscalPeriodType.Annual
        };
        var annual2026 = new FiscalPeriod
        {
            Id = Guid.NewGuid(), Name = "Tahunan 2026",
            StartDate = new DateOnly(2026, 1, 1), EndDate = new DateOnly(2026, 12, 31),
            PeriodType = FiscalPeriodType.Annual
        };
        db.AddRange(
            annual2025,
            annual2026,
            new FiscalPeriod
            {
                Id = Guid.NewGuid(), Name = "Oktober 2025",
                StartDate = new DateOnly(2025, 10, 1), EndDate = new DateOnly(2025, 10, 31),
                PeriodType = FiscalPeriodType.Monthly, ParentPeriodId = annual2025.Id,
                Status = FiscalPeriodStatus.Closed
            },
            Monthly("November 2025", 2025, 11, annual2025.Id),
            Monthly("Desember 2025", 2025, 12, annual2025.Id),
            Monthly("Januari 2026", 2026, 1, annual2026.Id),
            Monthly("Februari 2026", 2026, 2, annual2026.Id),
            Monthly("Maret 2026", 2026, 3, annual2026.Id));

        db.Companies.Add(new Company
        {
            Id = AccountingRules.SingletonCompanyId,
            CompanyName = "PT Uji Phase 7",
            BusinessType = "Jasa",
            Country = "Indonesia",
            CurrencyCode = "IDR",
            TimeZone = "Asia/Jakarta",
            FiscalYearStartMonth = 1
        });
        await db.SaveChangesAsync();

        static FiscalPeriod Monthly(string name, int year, int month, Guid parentId) => new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            StartDate = new DateOnly(year, month, 1),
            EndDate = new DateOnly(year, month, DateTime.DaysInMonth(year, month)),
            PeriodType = FiscalPeriodType.Monthly,
            ParentPeriodId = parentId,
            Status = FiscalPeriodStatus.Open
        };

        Guid AddAccount(string code, string name, AccountType type, Guid? parent, bool isHeader)
        {
            var id = Guid.NewGuid();
            db.Accounts.Add(new Account
            {
                Id = id, AccountCode = code, AccountName = name, AccountType = type,
                NormalBalance = AccountingRules.ExpectedNormalBalance(type), ParentAccountId = parent,
                IsHeader = isHeader, IsActive = true, DisplayOrder = 0
            });
            return id;
        }
    }

    /// <summary>Registry kas + rekening bank dibuat lewat API (menguji endpoint sekaligus fixture).</summary>
    private async Task SeedRegistryAsync()
    {
        var cash = await SendWithCsrfAsync("/api/v1/cash/accounts",
            new { accountId = KasCoa, description = "Kas operasional utama" });
        Assert.Equal(HttpStatusCode.Created, cash.StatusCode);
        CashAccountId = IdOf(await ReadDataAsync(cash));

        var bank = await SendWithCsrfAsync("/api/v1/bank/accounts", new
        {
            bankName = "BCA", accountName = "Rekening Operasional", accountNumber = "1234567890",
            accountId = BankCoa, branchName = "Jakarta"
        });
        Assert.Equal(HttpStatusCode.Created, bank.StatusCode);
        BankAccountId = IdOf(await ReadDataAsync(bank));
    }

    // ---------- helpers ----------

    protected async Task<T> WithDbAsync<T>(Func<FinoraDbContext, Task<T>> action)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        return await action(db);
    }

    protected async Task WithDbAsync(Func<FinoraDbContext, Task> action)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        await action(db);
    }

    protected static async Task<string> CreateUserWithRoleAsync(FinoraDbContext db, string roleName, string prefix)
    {
        var email = $"phase7-{prefix}-{Guid.NewGuid():N}@example.test";
        var id = Guid.NewGuid();
        var role = await db.Roles.SingleAsync(item => item.Name == roleName);
        var user = new AppUser
        {
            Id = id, UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email,
            NormalizedEmail = email.ToUpperInvariant(), EmailConfirmed = true, IsActive = true,
            FullName = $"Phase7 {prefix}", SecurityStamp = Guid.NewGuid().ToString()
        };
        user.PasswordHash = new Microsoft.AspNetCore.Identity.PasswordHasher<AppUser>().HashPassword(user, Password);
        db.Users.Add(user);
        db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = id, RoleId = role.Id });
        await db.SaveChangesAsync();
        return email;
    }

    protected async Task LoginAsAsync(string email)
    {
        await FetchCsrfAsync();
        var response = await SendWithCsrfAsync("/api/v1/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await FetchCsrfAsync();
    }

    private async Task FetchCsrfAsync()
    {
        using var response = await _client!.GetAsync("/api/v1/auth/csrf");
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        _csrf = json.RootElement.GetProperty("data").GetProperty("token").GetString()!;
    }

    protected async Task<HttpResponseMessage> SendWithCsrfAsync(string path, object? payload = null, HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, path);
        if (payload is not null) request.Content = JsonContent.Create(payload);
        request.Headers.Add("X-CSRF-TOKEN", _csrf);
        var response = await _client!.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var json = JsonDocument.Parse(body);
                if (json.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("token", out var token))
                    _csrf = token.GetString()!;
            }
            catch (JsonException)
            {
                // Non-JSON error bodies are fine for status assertions.
            }
        }
        return response;
    }

    protected async Task<HttpResponseMessage> SendAnonAsync(string path, object? payload = null, HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, path);
        if (payload is not null) request.Content = JsonContent.Create(payload);
        return await _anon!.SendAsync(request);
    }

    /// <summary>Request authenticated tanpa header CSRF — untuk membuktikan filter mutasi.</summary>
    protected async Task<HttpResponseMessage> SendWithoutCsrfAsync(string path, object? payload = null,
        HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, path);
        if (payload is not null) request.Content = JsonContent.Create(payload);
        return await _client!.SendAsync(request);
    }

    protected static async Task<JsonElement> ReadDataAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(json).RootElement.GetProperty("data");
    }

    protected async Task<JsonElement> GetAsync(string path) =>
        await ReadDataAsync(await _client!.GetAsync(path));

    protected async Task<JsonElement> PostAndGetDataAsync(string path, object? payload = null,
        HttpStatusCode expected = HttpStatusCode.OK, HttpMethod? method = null)
    {
        using var response = await SendWithCsrfAsync(path, payload, method);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode,
            $"Expected {expected} but got {response.StatusCode} for {method ?? HttpMethod.Post} {path}.\n{body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("data");
    }

    /// <summary>Kirim request ber-CSRF dan kembalikan pesan respons (untuk asersi error 4xx ber-body).</summary>
    protected async Task<string> ExpectMessageAsync(string path, object? payload, HttpStatusCode expected,
        HttpMethod? method = null)
    {
        using var response = await SendWithCsrfAsync(path, payload, method);
        Assert.Equal(expected, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("message").GetString()!;
    }

    /// <summary>401/403 datang dari event cookie tanpa body — cukup asersi statusnya.</summary>
    protected async Task ExpectStatusAsync(string path, object? payload, HttpStatusCode expected,
        HttpMethod? method = null)
    {
        using var response = await SendWithCsrfAsync(path, payload, method);
        Assert.Equal(expected, response.StatusCode);
    }

    protected static Guid IdOf(JsonElement data) => Guid.Parse(data.GetProperty("id").GetString()!);
    protected static string StatusOf(JsonElement data) => data.GetProperty("status").GetString()!;
    protected static decimal DecimalOf(JsonElement item, string property) => item.GetProperty(property).GetDecimal();
    protected static List<JsonElement> ItemsOf(JsonElement data) =>
        data.GetProperty("items").EnumerateArray().ToList();

    protected async Task<List<string>> AuditActionsAsync(string entityName, Guid entityId)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        return await db.AuditLogs.AsNoTracking()
            .Where(x => x.EntityName == entityName && x.EntityId == entityId.ToString())
            // Urut kronologis — CreatedAt per SaveChanges; Id Guid tidak berurutan.
            .OrderBy(x => x.CreatedAt)
            .Select(x => x.Action)
            .ToListAsync();
    }

    /// <summary>Salah satu akun header COA — untuk uji penolakan akun header.</summary>
    protected async Task<Guid> HeaderAccountIdAsync()
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        return await db.Accounts.AsNoTracking().Where(x => x.IsHeader)
            .OrderBy(x => x.AccountCode).Select(x => x.Id).FirstAsync();
    }

    /// <summary>Jumlah baris JournalEntries — untuk membuktikan alokasi tidak membuat jurnal.</summary>
    protected async Task<int> JournalCountAsync()
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        return await db.JournalEntries.AsNoTracking().CountAsync();
    }

    /// <summary>Σ alokasi tersimpan untuk subjek — dipakai uji batas nominal secara langsung.</summary>
    protected async Task<decimal> AllocatedTotalAsync(Guid receivableId)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        return await db.PaymentAllocations.AsNoTracking()
            .Where(x => x.ReceivableId == receivableId)
            .SumAsync(x => (decimal?)x.Amount) ?? 0m;
    }

    /// <summary>Jumlah audit per aksi (entityId null — dipakai laporan rekonsiliasi yang tidak punya entitas tunggal).</summary>
    protected async Task<int> AuditCountAsync(string action)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        return await db.AuditLogs.AsNoTracking().CountAsync(x => x.Action == action);
    }

    /// <summary>Verifikasi jurnal 2 baris: debit pada kode X, credit pada kode Y, total seimbang.</summary>
    protected static void AssertJournalSides(JsonElement journal, string debitCode, string creditCode, decimal amount)
    {
        Assert.Equal(amount, DecimalOf(journal, "totalDebit"));
        Assert.Equal(amount, DecimalOf(journal, "totalCredit"));
        var lines = journal.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(2, lines.Count);
        var debitLine = lines.Single(line => DecimalOf(line, "debit") > 0m);
        var creditLine = lines.Single(line => DecimalOf(line, "credit") > 0m);
        Assert.Equal(debitCode, debitLine.GetProperty("accountCode").GetString());
        Assert.Equal(creditCode, creditLine.GetProperty("accountCode").GetString());
        Assert.Equal(amount, DecimalOf(debitLine, "debit"));
        Assert.Equal(amount, DecimalOf(creditLine, "credit"));
    }

    // ---------- alur tingkat tinggi (dipakai banyak kelas uji) ----------

    protected async Task<Guid> CreateCustomerAsync(string code, string name, Guid? accountId = null,
        int paymentTermsDays = 0, string path = "/api/v1/customers")
    {
        var data = await PostAndGetDataAsync(path, new
        {
            customerCode = code,
            name,
            contactPerson = (string?)null,
            email = (string?)null,
            phone = (string?)null,
            address = (string?)null,
            taxIdentificationNumber = (string?)null,
            receivableAccountId = accountId,
            paymentTermsDays
        }, HttpStatusCode.Created);
        return IdOf(data);
    }

    protected async Task<Guid> CreateSupplierAsync(string code, string name, Guid? accountId = null,
        int paymentTermsDays = 0)
    {
        var data = await PostAndGetDataAsync("/api/v1/suppliers", new
        {
            supplierCode = code,
            name,
            contactPerson = (string?)null,
            email = (string?)null,
            phone = (string?)null,
            address = (string?)null,
            taxIdentificationNumber = (string?)null,
            payableAccountId = accountId,
            paymentTermsDays
        }, HttpStatusCode.Created);
        return IdOf(data);
    }

    protected async Task<JsonElement> CreateReceivableAsync(Guid customerId, decimal amount, DateOnly date,
        DateOnly? dueDate = null, Guid? receivableAccountId = null, Guid? counterpartAccountId = null,
        string description = "Penjualan jasa")
    {
        return await PostAndGetDataAsync("/api/v1/receivables", new
        {
            customerId,
            transactionDate = date,
            dueDate,
            description,
            referenceNumber = (string?)null,
            amount,
            receivableAccountId,
            counterpartAccountId = counterpartAccountId ?? PendapatanCoa
        }, HttpStatusCode.Created);
    }

    protected async Task<JsonElement> PostReceivableAsync(Guid id) =>
        await PostAndGetDataAsync($"/api/v1/receivables/{id}/post");

    protected async Task<JsonElement> CreatePayableAsync(Guid supplierId, decimal amount, DateOnly date,
        DateOnly? dueDate = null, Guid? payableAccountId = null, Guid? counterpartAccountId = null,
        string description = "Pembelian jasa")
    {
        return await PostAndGetDataAsync("/api/v1/payables", new
        {
            supplierId,
            transactionDate = date,
            dueDate,
            description,
            referenceNumber = (string?)null,
            amount,
            payableAccountId,
            counterpartAccountId = counterpartAccountId ?? BebanCoa
        }, HttpStatusCode.Created);
    }

    protected async Task<JsonElement> PostPayableAsync(Guid id) =>
        await PostAndGetDataAsync($"/api/v1/payables/{id}/post");

    protected async Task<JsonElement> CreateCashReceiptAsync(decimal amount, DateOnly date, Guid counterpartAccountId,
        Guid? cashAccountId = null)
    {
        return await PostAndGetDataAsync("/api/v1/cash/receipts", new
        {
            transactionDate = date,
            cashAccountId = cashAccountId ?? CashAccountId,
            counterpartAccountId,
            description = "Penerimaan pelanggan",
            referenceNumber = (string?)null,
            amount
        }, HttpStatusCode.Created);
    }

    protected async Task<JsonElement> CreateCashPaymentAsync(decimal amount, DateOnly date, Guid counterpartAccountId)
    {
        return await PostAndGetDataAsync("/api/v1/cash/payments", new
        {
            transactionDate = date,
            cashAccountId = CashAccountId,
            counterpartAccountId,
            description = "Pengeluaran kas",
            referenceNumber = (string?)null,
            amount
        }, HttpStatusCode.Created);
    }

    protected async Task<JsonElement> PostCashAsync(Guid id) =>
        await PostAndGetDataAsync($"/api/v1/cash/transactions/{id}/post");

    protected async Task<JsonElement> CreateBankReceiptAsync(decimal amount, DateOnly date, Guid counterpartAccountId)
    {
        return await PostAndGetDataAsync("/api/v1/bank/receipts", new
        {
            transactionDate = date,
            bankAccountId = BankAccountId,
            counterpartAccountId,
            description = "Penerimaan pelanggan via bank",
            referenceNumber = (string?)null,
            amount
        }, HttpStatusCode.Created);
    }

    protected async Task<JsonElement> PostBankAsync(Guid id) =>
        await PostAndGetDataAsync($"/api/v1/bank/transactions/{id}/post");

    protected async Task<JsonElement> AllocateAsync(PaymentKind kind, Guid paymentId, Guid subjectId,
        Guid partyId, decimal amount, bool isReceivable = true)
    {
        return await PostAndGetDataAsync("/api/v1/payment-allocations", new
        {
            paymentKind = kind.ToString(),
            paymentId,
            receivableId = isReceivable ? subjectId : (Guid?)null,
            payableId = isReceivable ? (Guid?)null : subjectId,
            customerId = isReceivable ? partyId : (Guid?)null,
            supplierId = isReceivable ? (Guid?)null : partyId,
            amount
        }, HttpStatusCode.Created);
    }

    /// <summary>Alur lengkap: piutang Draft → Posted lewat API.</summary>
    protected async Task<JsonElement> PostNewReceivableAsync(Guid customerId, decimal amount, DateOnly date,
        DateOnly? dueDate = null)
    {
        var created = await CreateReceivableAsync(customerId, amount, date, dueDate);
        return await PostReceivableAsync(IdOf(created));
    }

    /// <summary>Alur lengkap: utang Draft → Posted lewat API.</summary>
    protected async Task<JsonElement> PostNewPayableAsync(Guid supplierId, decimal amount, DateOnly date,
        DateOnly? dueDate = null)
    {
        var created = await CreatePayableAsync(supplierId, amount, date, dueDate);
        return await PostPayableAsync(IdOf(created));
    }

    /// <summary>Faktur penjualan Draft dengan baris bebas (akun pendapatan per baris).</summary>
    protected async Task<JsonElement> CreateSalesInvoiceAsync(Guid customerId, DateOnly invoiceDate,
        object[] lines, decimal discountAmount = 0m, DateOnly? dueDate = null,
        Guid? receivableAccountId = null, string description = "Faktur penjualan",
        string? referenceNumber = null)
    {
        return await PostAndGetDataAsync("/api/v1/sales/invoices", new
        {
            customerId,
            invoiceDate,
            dueDate,
            description,
            referenceNumber,
            discountAmount,
            receivableAccountId,
            lines
        }, HttpStatusCode.Created);
    }

    protected async Task<JsonElement> PostSalesInvoiceAsync(Guid id) =>
        await PostAndGetDataAsync($"/api/v1/sales/invoices/{id}/post");

    /// <summary>Faktur pembelian Draft dengan baris bebas (akun beban/aset per baris).</summary>
    protected async Task<JsonElement> CreatePurchaseInvoiceAsync(Guid supplierId, DateOnly invoiceDate,
        object[] lines, decimal discountAmount = 0m, DateOnly? dueDate = null,
        Guid? payableAccountId = null, string description = "Faktur pembelian",
        string? referenceNumber = null, string? supplierInvoiceReference = null)
    {
        return await PostAndGetDataAsync("/api/v1/purchases/invoices", new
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
        }, HttpStatusCode.Created);
    }

    protected async Task<JsonElement> PostPurchaseInvoiceAsync(Guid id) =>
        await PostAndGetDataAsync($"/api/v1/purchases/invoices/{id}/post");

    /// <summary>Alur lengkap: penerimaan kas Posted (counterpart = akun piutang) untuk alokasi.</summary>
    protected async Task<Guid> PostNewCashReceiptAsync(decimal amount, DateOnly date, Guid? counterpartAccountId = null)
    {
        var receipt = await CreateCashReceiptAsync(amount, date, counterpartAccountId ?? PiutangCoa);
        return IdOf(await PostCashAsync(IdOf(receipt)));
    }
}
