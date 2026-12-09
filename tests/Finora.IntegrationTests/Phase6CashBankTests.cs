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
/// Phase 6 — Cash &amp; Bank (§14.2–14.4): registry rekening kas/bank (pemetaan COA unik,
/// masking nomor, otorisasi Administrator), transaksi kas/bank Draft→Posted atomik dengan
/// jurnal 2 baris seimbang, penolakan periode fiskal tertutup saat posting/reversal,
/// reversal, transfer tiga arah dengan sisi berbeda, riwayat kas, serta pembatasan Viewer.
/// Setiap test memakai fixture terisolasi seperti fase lain.
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase6CashBankTests : IAsyncLifetime
{
    private const string Password = "Strong-pass-123!";
    private static readonly string CashNumberPattern = @"^CR-2026-\d{6}$";
    private static readonly string CashPaymentPattern = @"^CP-2026-\d{6}$";
    private static readonly string BankReceiptPattern = @"^BR-2026-\d{6}$";
    private static readonly string BankPaymentPattern = @"^BP-2026-\d{6}$";
    private static readonly string TransferPattern = @"^TR-2026-\d{6}$";
    private static readonly string JournalPattern = @"^JV-2026-\d{6}$";

    private readonly string? _connection = Environment.GetEnvironmentVariable("FINORA_TEST_CONNECTION");
    private WebApplicationFactory<Program>? _factory;
    private HttpClient? _client;
    private HttpClient? _anon;
    private string _csrf = "";
    private string _adminEmail = "";
    private string _accountantEmail = "";
    private string _viewerEmail = "";

    // COA uji.
    private Guid _kasCoa;
    private Guid _bcaCoa;
    private Guid _mandiriCoa;
    private Guid _piutangCoa;
    private Guid _kasKecilCoa;
    private Guid _cimbCoa;
    private Guid _danamonCoa;
    private Guid _pendapatanCoa;
    private Guid _bebanCoa;

    // Registry (dibuat lewat API pada fixture).
    private Guid _cashAccountId;
    private Guid _bcaAccountId;
    private Guid _mandiriAccountId;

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

        // Reset terisolasi: seluruh tabel Phase 6 ikut di-truncate agar fase lain bebas
        // kontaminasi balik (FK mereferensikan Accounts & JournalEntries).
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

        _adminEmail = await CreateUserWithRoleAsync(db, "Administrator", "admin");
        _accountantEmail = await CreateUserWithRoleAsync(db, "Accountant", "accountant");
        _viewerEmail = await CreateUserWithRoleAsync(db, "Viewer", "viewer");
        await FetchCsrfAsync();
        await LoginAsAsync(_adminEmail);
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

        _kasCoa = AddAccount("1101", "Kas", AccountType.Asset, headerLancar, false);
        _bcaCoa = AddAccount("1102", "Bank BCA", AccountType.Asset, headerLancar, false);
        _mandiriCoa = AddAccount("1103", "Bank Mandiri", AccountType.Asset, headerLancar, false);
        _piutangCoa = AddAccount("1104", "Piutang Usaha", AccountType.Asset, headerLancar, false);
        _kasKecilCoa = AddAccount("1105", "Kas Kecil", AccountType.Asset, headerLancar, false);
        _cimbCoa = AddAccount("1106", "Bank CIMB", AccountType.Asset, headerLancar, false);
        _danamonCoa = AddAccount("1107", "Bank Danamon", AccountType.Asset, headerLancar, false);
        AddAccount("2101", "Utang Usaha", AccountType.Liability, headerLiability, false);
        AddAccount("3001", "Modal Pemilik", AccountType.Equity, headerEquity, false);
        _pendapatanCoa = AddAccount("4001", "Pendapatan Usaha", AccountType.Revenue, headerRevenue, false);
        _bebanCoa = AddAccount("5001", "Beban Gaji", AccountType.Expense, headerExpense, false);

        var annual = new FiscalPeriod
        {
            Id = Guid.NewGuid(), Name = "Tahunan 2026",
            StartDate = new DateOnly(2026, 1, 1), EndDate = new DateOnly(2026, 12, 31),
            PeriodType = FiscalPeriodType.Annual
        };
        var january = new FiscalPeriod
        {
            Id = Guid.NewGuid(), Name = "Januari 2026",
            StartDate = new DateOnly(2026, 1, 1), EndDate = new DateOnly(2026, 1, 31),
            PeriodType = FiscalPeriodType.Monthly, ParentPeriodId = annual.Id, Status = FiscalPeriodStatus.Open
        };
        var february = new FiscalPeriod
        {
            Id = Guid.NewGuid(), Name = "Februari 2026",
            StartDate = new DateOnly(2026, 2, 1), EndDate = new DateOnly(2026, 2, 28),
            PeriodType = FiscalPeriodType.Monthly, ParentPeriodId = annual.Id, Status = FiscalPeriodStatus.Open
        };
        db.AddRange(annual, january, february);

        db.Companies.Add(new Company
        {
            Id = AccountingRules.SingletonCompanyId,
            CompanyName = "PT Uji Cash Bank",
            BusinessType = "Jasa",
            Country = "Indonesia",
            CurrencyCode = "IDR",
            TimeZone = "Asia/Jakarta",
            FiscalYearStartMonth = 1
        });
        await db.SaveChangesAsync();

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

    /// <summary>Registry kas + dua rekening bank dibuat lewat API (menguji endpoint sekaligus fixture).</summary>
    private async Task SeedRegistryAsync()
    {
        var cash = await SendWithCsrfAsync("/api/v1/cash/accounts",
            new { accountId = _kasCoa, description = "Kas operasional utama" });
        Assert.Equal(HttpStatusCode.Created, cash.StatusCode);
        _cashAccountId = IdOf(await ReadDataAsync(cash));

        var bca = await SendWithCsrfAsync("/api/v1/bank/accounts", new
        {
            bankName = "BCA", accountName = "Rekening Operasional", accountNumber = "1234567890",
            accountId = _bcaCoa, branchName = "Jakarta"
        });
        Assert.Equal(HttpStatusCode.Created, bca.StatusCode);
        _bcaAccountId = IdOf(await ReadDataAsync(bca));

        var mandiri = await SendWithCsrfAsync("/api/v1/bank/accounts", new
        {
            bankName = "Mandiri", accountName = "Rekening Gaji", accountNumber = "9876543210",
            accountId = _mandiriCoa
        });
        Assert.Equal(HttpStatusCode.Created, mandiri.StatusCode);
        _mandiriAccountId = IdOf(await ReadDataAsync(mandiri));
    }

    // ---------- helpers ----------

    private static async Task<string> CreateUserWithRoleAsync(FinoraDbContext db, string roleName, string prefix)
    {
        var email = $"phase6-{prefix}-{Guid.NewGuid():N}@example.test";
        var id = Guid.NewGuid();
        var role = await db.Roles.SingleAsync(item => item.Name == roleName);
        var user = new AppUser
        {
            Id = id, UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email,
            NormalizedEmail = email.ToUpperInvariant(), EmailConfirmed = true, IsActive = true,
            FullName = $"Phase6 {prefix}", SecurityStamp = Guid.NewGuid().ToString()
        };
        user.PasswordHash = new Microsoft.AspNetCore.Identity.PasswordHasher<AppUser>().HashPassword(user, Password);
        db.Users.Add(user);
        db.UserRoles.Add(new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { UserId = id, RoleId = role.Id });
        await db.SaveChangesAsync();
        return email;
    }

    private async Task LoginAsAsync(string email)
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

    private async Task<HttpResponseMessage> SendWithCsrfAsync(string path, object? payload = null, HttpMethod? method = null)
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

    private static async Task<JsonElement> ReadDataAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(json).RootElement.GetProperty("data");
    }

    private async Task<JsonElement> GetAsync(string path) => await ReadDataAsync(await _client!.GetAsync(path));

    private async Task<JsonElement> PostAndGetDataAsync(string path, object? payload = null,
        HttpStatusCode expected = HttpStatusCode.OK, HttpMethod? method = null)
    {
        using var response = await SendWithCsrfAsync(path, payload, method);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode,
            $"Expected {expected} but got {response.StatusCode} for {method ?? HttpMethod.Post} {path}.\n{body}");
        return JsonDocument.Parse(body).RootElement.GetProperty("data");
    }

    /// <summary>Kirim request ber-CSRF dan kembalikan pesan respons (untuk asersi error 4xx ber-body).</summary>
    private async Task<string> ExpectMessageAsync(string path, object? payload, HttpStatusCode expected,
        HttpMethod? method = null)
    {
        using var response = await SendWithCsrfAsync(path, payload, method);
        Assert.Equal(expected, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("message").GetString()!;
    }

    /// <summary>401/403 datang dari event cookie tanpa body — cukup asersi statusnya.</summary>
    private async Task ExpectStatusAsync(string path, object? payload, HttpStatusCode expected,
        HttpMethod? method = null)
    {
        using var response = await SendWithCsrfAsync(path, payload, method);
        Assert.Equal(expected, response.StatusCode);
    }

    private static Guid IdOf(JsonElement data) => Guid.Parse(data.GetProperty("id").GetString()!);
    private static string StatusOf(JsonElement data) => data.GetProperty("status").GetString()!;
    private static decimal DecimalOf(JsonElement item, string property) => item.GetProperty(property).GetDecimal();
    private static List<JsonElement> ItemsOf(JsonElement data) =>
        data.GetProperty("items").EnumerateArray().ToList();

    private async Task<List<string>> AuditActionsAsync(string entityName, Guid entityId)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        return await db.AuditLogs.AsNoTracking()
            .Where(x => x.EntityName == entityName && x.EntityId == entityId.ToString())
            .Select(x => x.Action).ToListAsync();
    }

    private async Task<Guid> HeaderAccountIdAsync()
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        return await db.Accounts.AsNoTracking().Where(x => x.IsHeader).OrderBy(x => x.AccountCode)
            .Select(x => x.Id).FirstAsync();
    }

    /// <summary>Verifikasi jurnal 2 baris: debit pada kode X, credit pada kode Y, total seimbang.</summary>
    private static void AssertJournalSides(JsonElement journal, string debitCode, string creditCode, decimal amount)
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

    // ---------- 14.2 registry ----------

    [Fact]
    [Trait("Phase", "6")]
    public async Task Cash_account_registry_crud_uses_coa_join_and_gl_balance()
    {
        if (_client is null) return;

        // Daftar: kode/nama di-join dari COA, saldo dari jurnal, rentang default FYTD.
        var list = await GetAsync("/api/v1/cash/accounts");
        var kas = ItemsOf(list).Single(x => x.GetProperty("accountCode").GetString() == "1101");
        Assert.Equal("Kas", kas.GetProperty("accountName").GetString());
        Assert.Equal("2026-01-01", list.GetProperty("startDate").GetString());
        Assert.Equal(0m, DecimalOf(kas.GetProperty("balance"), "closingBalance"));

        // Buat rekening kas baru pada COA bebas.
        var created = await PostAndGetDataAsync("/api/v1/cash/accounts",
            new { accountId = _kasKecilCoa, description = "Kas kecil gudang" }, HttpStatusCode.Created);
        var createdId = IdOf(created);
        Assert.Equal("1105", created.GetProperty("accountCode").GetString());
        Assert.True(created.GetProperty("isActive").GetBoolean());

        // Detail membawa saldo + rentang.
        var detail = await GetAsync($"/api/v1/cash/accounts/{createdId}");
        Assert.Equal(createdId, IdOf(detail.GetProperty("account")));
        Assert.Equal("2026-01-01", detail.GetProperty("startDate").GetString());

        // Ubah deskripsi tanpa mengubah pemetaan.
        var updated = await PostAndGetDataAsync($"/api/v1/cash/accounts/{createdId}",
            new { accountId = _kasKecilCoa, description = "Kas kecil direvisi", isActive = true },
            HttpStatusCode.OK, HttpMethod.Put);
        Assert.Equal("Kas kecil direvisi", updated.GetProperty("description").GetString());
        Assert.Equal("1105", updated.GetProperty("accountCode").GetString());

        // Alihkan pemetaan COA (belum ada transaksi → diizinkan).
        var remapped = await PostAndGetDataAsync($"/api/v1/cash/accounts/{createdId}",
            new { accountId = _piutangCoa, description = "Kas kecil direvisi", isActive = true },
            HttpStatusCode.OK, HttpMethod.Put);
        Assert.Equal("1104", remapped.GetProperty("accountCode").GetString());

        // Nonaktifkan (deactivate, bukan hapus).
        var status = await PostAndGetDataAsync($"/api/v1/cash/accounts/{createdId}/status",
            new { isActive = false }, HttpStatusCode.OK, HttpMethod.Patch);
        Assert.False(status.GetProperty("isActive").GetBoolean());

        // Pemetaan COA wajib unik antar registry.
        var duplicate = await ExpectMessageAsync("/api/v1/cash/accounts",
            new { accountId = _kasCoa }, HttpStatusCode.Conflict);
        Assert.Equal("Akun COA sudah menjadi rekening kas lain.", duplicate);
    }

    [Fact]
    [Trait("Phase", "6")]
    public async Task Bank_account_registry_masks_numbers_in_api_and_audit()
    {
        if (_client is null) return;

        // Buat rekening bank baru — nomor penuh tidak pernah ikut respons.
        using var createdResponse = await SendWithCsrfAsync("/api/v1/bank/accounts", new
        {
            bankName = "CIMB Niaga", accountName = "Rekening Cadangan", accountNumber = "5555666677",
            accountId = _cimbCoa, branchName = "Surabaya"
        });
        Assert.Equal(HttpStatusCode.Created, createdResponse.StatusCode);
        var createdBody = await createdResponse.Content.ReadAsStringAsync();
        var created = JsonDocument.Parse(createdBody).RootElement.GetProperty("data");
        Assert.Equal("****6677", created.GetProperty("accountNumberMasked").GetString());
        Assert.DoesNotContain("5555666677", createdBody);

        // Daftar: seluruh nomor masked, tanpa satu pun nomor penuh.
        using var listResponse = await _client.GetAsync("/api/v1/bank/accounts");
        var listBody = await listResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("5555666677", listBody);
        Assert.DoesNotContain("1234567890", listBody);
        Assert.DoesNotContain("9876543210", listBody);
        var bca = ItemsOf(JsonDocument.Parse(listBody).RootElement.GetProperty("data"))
            .Single(x => x.GetProperty("bankName").GetString() == "BCA");
        Assert.Equal("****7890", bca.GetProperty("accountNumberMasked").GetString());
        Assert.Equal("1102", bca.GetProperty("accountCode").GetString());
        Assert.Equal("Bank BCA", bca.GetProperty("coaAccountName").GetString());

        // Audit juga tidak pernah memuat nomor penuh.
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        Assert.False(await db.AuditLogs.AsNoTracking().AnyAsync(x => x.Description.Contains("5555666677")));
        Assert.False(await db.AuditLogs.AsNoTracking().AnyAsync(x => x.Description.Contains("1234567890")));
        var createdAudits = await db.AuditLogs.AsNoTracking()
            .Where(x => x.Action == "BankAccountCreated").Select(x => x.Description).ToListAsync();
        Assert.Contains(createdAudits, x => x.Contains("CIMB Niaga") && x.Contains("****6677"));

        // Duplikat (nama bank + nomor) lewat COA bebas → 409.
        var duplicate = await ExpectMessageAsync("/api/v1/bank/accounts", new
        {
            bankName = "CIMB Niaga", accountName = "Lain", accountNumber = "5555666677", accountId = _danamonCoa
        }, HttpStatusCode.Conflict);
        Assert.Contains("sudah terdaftar", duplicate);

        // Registry kas ↔ bank saling menolak pemetaan COA yang sama.
        var cashConflict = await ExpectMessageAsync("/api/v1/cash/accounts",
            new { accountId = _cimbCoa }, HttpStatusCode.Conflict);
        Assert.Equal("Akun COA sudah menjadi rekening bank.", cashConflict);
        var bankConflict = await ExpectMessageAsync("/api/v1/bank/accounts", new
        {
            bankName = "Lain", accountName = "Lain", accountNumber = "1111222233", accountId = _kasCoa
        }, HttpStatusCode.Conflict);
        Assert.Equal("Akun COA sudah menjadi rekening kas.", bankConflict);
    }

    [Fact]
    [Trait("Phase", "6")]
    public async Task Registry_rejects_invalid_account_numbers_and_unusable_coa()
    {
        if (_client is null) return;

        var tooShort = await ExpectMessageAsync("/api/v1/bank/accounts", new
        {
            bankName = "Uji", accountName = "Uji", accountNumber = "123", accountId = _danamonCoa
        }, HttpStatusCode.BadRequest);
        Assert.Equal("Nomor rekening harus terdiri dari 8 sampai 34 digit.", tooShort);

        var notDigits = await ExpectMessageAsync("/api/v1/bank/accounts", new
        {
            bankName = "Uji", accountName = "Uji", accountNumber = "abcdefgh", accountId = _danamonCoa
        }, HttpStatusCode.BadRequest);
        Assert.Equal("Nomor rekening hanya boleh berisi angka.", notDigits);

        var missing = await ExpectMessageAsync("/api/v1/bank/accounts", new
        {
            bankName = "Uji", accountName = "Uji", accountNumber = (string?)null, accountId = _danamonCoa
        }, HttpStatusCode.BadRequest);
        Assert.Equal("Nomor rekening wajib diisi.", missing);

        var unknownCoa = await ExpectMessageAsync("/api/v1/bank/accounts", new
        {
            bankName = "Uji", accountName = "Uji", accountNumber = "12345678", accountId = Guid.NewGuid()
        }, HttpStatusCode.BadRequest);
        Assert.Equal("Akun COA tidak ditemukan.", unknownCoa);

        // Header COA tidak boleh dipakai.
        var headerCoa = await HeaderAccountIdAsync();
        var headerIssue = await ExpectMessageAsync("/api/v1/cash/accounts",
            new { accountId = headerCoa }, HttpStatusCode.BadRequest);
        Assert.Contains("akun header", headerIssue);

        var emptyBankName = await ExpectMessageAsync("/api/v1/bank/accounts", new
        {
            bankName = "", accountName = "Uji", accountNumber = "12345678", accountId = _danamonCoa
        }, HttpStatusCode.BadRequest);
        Assert.Contains("Nama bank wajib diisi", emptyBankName);
    }

    [Fact]
    [Trait("Phase", "6")]
    public async Task Registry_mutations_require_admin_and_authentication()
    {
        if (_client is null || _anon is null) return;

        // Anonim: 401 pada baca maupun tulis (event cookie tanpa body → asersi status).
        Assert.Equal(HttpStatusCode.Unauthorized, (await _anon.GetAsync("/api/v1/cash/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _anon.GetAsync("/api/v1/bank/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _anon.PostAsJsonAsync("/api/v1/cash/accounts", new { accountId = _kasCoa })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _anon.PostAsJsonAsync("/api/v1/cash/receipts", new { })).StatusCode);

        // Accountant boleh membaca & membuat transaksi (AccountingWriter), tetapi registry = Administrator.
        await LoginAsAsync(_accountantEmail);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/cash/accounts")).StatusCode);
        await ExpectStatusAsync("/api/v1/cash/accounts", new { accountId = _kasKecilCoa },
            HttpStatusCode.Forbidden);
        await ExpectStatusAsync("/api/v1/bank/accounts", new
        {
            bankName = "Uji", accountName = "Uji", accountNumber = "12345678", accountId = _danamonCoa
        }, HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"/api/v1/cash/accounts/{_cashAccountId}/status",
            new { isActive = false }, HttpStatusCode.Forbidden, HttpMethod.Patch);

        var receipt = await PostAndGetDataAsync("/api/v1/cash/receipts", new
        {
            transactionDate = new DateOnly(2026, 1, 10), cashAccountId = _cashAccountId,
            counterpartAccountId = _pendapatanCoa, description = "Penerimaan accountant",
            amount = 100000m
        }, HttpStatusCode.Created);
        Assert.Equal("Draft", StatusOf(receipt));

        // Viewer: baca boleh, tulis tidak.
        await LoginAsAsync(_viewerEmail);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/cash/accounts")).StatusCode);
        await ExpectStatusAsync("/api/v1/cash/accounts", new { accountId = _kasKecilCoa },
            HttpStatusCode.Forbidden);
        await ExpectStatusAsync("/api/v1/cash/receipts", new
        {
            transactionDate = new DateOnly(2026, 1, 10), cashAccountId = _cashAccountId,
            counterpartAccountId = _pendapatanCoa, description = "Viewer tidak boleh", amount = 1000m
        }, HttpStatusCode.Forbidden);
        await ExpectStatusAsync("/api/v1/bank/transfers", new
        {
            transferType = "CashToBank", sourceCashAccountId = _cashAccountId,
            destinationBankAccountId = _bcaAccountId, transactionDate = new DateOnly(2026, 1, 11),
            description = "Viewer tidak boleh", amount = 1000m
        }, HttpStatusCode.Forbidden);
    }

    // ---------- 14.3 transaksi kas ----------

    [Fact]
    [Trait("Phase", "6")]
    public async Task Cash_receipt_and_payment_post_with_balanced_journals()
    {
        if (_client is null) return;

        // Penerimaan kas → Draft dengan nomor backend, tanpa jurnal.
        var receipt = await PostAndGetDataAsync("/api/v1/cash/receipts", new
        {
            transactionDate = new DateOnly(2026, 1, 10), cashAccountId = _cashAccountId,
            counterpartAccountId = _pendapatanCoa, description = "Penerimaan jasa",
            referenceNumber = "REF-CR-1", amount = 5000000m
        }, HttpStatusCode.Created);
        Assert.Equal("Draft", StatusOf(receipt));
        Assert.Matches(CashNumberPattern, receipt.GetProperty("transactionNumber").GetString());
        Assert.Equal(JsonValueKind.Null, receipt.GetProperty("journalId").ValueKind);

        // Posting atomik → transaksi Posted + jurnal JV Posted.
        var posted = await PostAndGetDataAsync($"/api/v1/cash/transactions/{IdOf(receipt)}/post");
        Assert.Equal("Posted", StatusOf(posted));
        Assert.Matches(JournalPattern, posted.GetProperty("journalNumber").GetString());
        var journal = await GetAsync($"/api/v1/journals/{posted.GetProperty("journalId").GetString()}");
        Assert.Equal("Posted", StatusOf(journal));
        AssertJournalSides(journal, "1101", "4001", 5000000m);
        Assert.Equal("Phase6 admin", posted.GetProperty("postedByName").GetString());

        // Posting ulang ditolak (idempoten).
        var repost = await ExpectMessageAsync($"/api/v1/cash/transactions/{IdOf(receipt)}/post", null,
            HttpStatusCode.Conflict);
        Assert.Equal("Hanya transaksi Draft yang dapat diposting.", repost);

        // Pengeluaran kas → sisi jurnal terbalik (debit beban, credit kas).
        var payment = await PostAndGetDataAsync("/api/v1/cash/payments", new
        {
            transactionDate = new DateOnly(2026, 1, 12), cashAccountId = _cashAccountId,
            counterpartAccountId = _bebanCoa, description = "Bayar gaji", amount = 2000000m
        }, HttpStatusCode.Created);
        Assert.Matches(CashPaymentPattern, payment.GetProperty("transactionNumber").GetString());
        var postedPayment = await PostAndGetDataAsync($"/api/v1/cash/transactions/{IdOf(payment)}/post");
        var paymentJournal = await GetAsync(
            $"/api/v1/journals/{postedPayment.GetProperty("journalId").GetString()}");
        AssertJournalSides(paymentJournal, "5001", "1101", 2000000m);

        // Saldo kas berbasis GL: 5jt − 2jt.
        var account = (await GetAsync($"/api/v1/cash/accounts/{_cashAccountId}")).GetProperty("account");
        Assert.Equal(3000000m, DecimalOf(account.GetProperty("balance"), "closingBalance"));

        // Audit posting lengkap (transaksi + jurnal).
        var actions = await AuditActionsAsync("CashTransaction", IdOf(receipt));
        Assert.Contains("CashTransactionCreated", actions);
        Assert.Contains("CashTransactionPosted", actions);
        var journalActions = await AuditActionsAsync("JournalEntry",
            Guid.Parse(posted.GetProperty("journalId").GetString()!));
        Assert.Contains("JournalCreated", journalActions);
        Assert.Contains("JournalPosted", journalActions);
    }

    [Fact]
    [Trait("Phase", "6")]
    public async Task Cash_draft_lifecycle_update_delete_and_immutability()
    {
        if (_client is null) return;

        // Draft dapat diubah dan dihapus.
        var draft = await PostAndGetDataAsync("/api/v1/cash/receipts", new
        {
            transactionDate = new DateOnly(2026, 1, 15), cashAccountId = _cashAccountId,
            counterpartAccountId = _pendapatanCoa, description = "Draft awal", amount = 500000m
        }, HttpStatusCode.Created);
        var draftId = IdOf(draft);
        var originalNumber = draft.GetProperty("transactionNumber").GetString();

        var updated = await PostAndGetDataAsync($"/api/v1/cash/transactions/{draftId}", new
        {
            transactionDate = new DateOnly(2026, 1, 15), cashAccountId = _cashAccountId,
            counterpartAccountId = _pendapatanCoa, description = "Draft direvisi", amount = 750000m
        }, HttpStatusCode.OK, HttpMethod.Put);
        Assert.Equal(750000m, DecimalOf(updated, "amount"));
        Assert.Equal(originalNumber, updated.GetProperty("transactionNumber").GetString());
        Assert.Equal("Draft", StatusOf(updated));

        var deleted = await PostAndGetDataAsync($"/api/v1/cash/transactions/{draftId}", null,
            HttpStatusCode.OK, HttpMethod.Delete);
        Assert.Equal(draftId, IdOf(deleted));
        Assert.Equal(HttpStatusCode.NotFound,
            (await _client.GetAsync($"/api/v1/cash/transactions/{draftId}")).StatusCode);

        // Posted tidak dapat diubah/dihapus — hanya reversal.
        var second = await PostAndGetDataAsync("/api/v1/cash/receipts", new
        {
            transactionDate = new DateOnly(2026, 1, 16), cashAccountId = _cashAccountId,
            counterpartAccountId = _pendapatanCoa, description = "Akan diposting", amount = 1000000m
        }, HttpStatusCode.Created);
        var secondId = IdOf(second);
        _ = await PostAndGetDataAsync($"/api/v1/cash/transactions/{secondId}/post");

        var updatePosted = await ExpectMessageAsync($"/api/v1/cash/transactions/{secondId}", new
        {
            transactionDate = new DateOnly(2026, 1, 16), cashAccountId = _cashAccountId,
            counterpartAccountId = _pendapatanCoa, description = "Ditolak", amount = 1m
        }, HttpStatusCode.Conflict, HttpMethod.Put);
        Assert.Equal("Transaksi berstatus Posted tidak dapat diubah. Gunakan reversal untuk koreksi.",
            updatePosted);

        var deletePosted = await ExpectMessageAsync($"/api/v1/cash/transactions/{secondId}", null,
            HttpStatusCode.Conflict, HttpMethod.Delete);
        Assert.Equal("Transaksi berstatus Posted tidak dapat dihapus. Gunakan reversal untuk koreksi.",
            deletePosted);

        // Reversal menciptakan jurnal JV baru dengan sisi terbalik.
        var reversed = await PostAndGetDataAsync($"/api/v1/cash/transactions/{secondId}/reverse", new { });
        Assert.Equal("Reversed", StatusOf(reversed));
        Assert.Matches(JournalPattern, reversed.GetProperty("reversalJournalNumber").GetString());
        var originalJournal = await GetAsync(
            $"/api/v1/journals/{reversed.GetProperty("journalId").GetString()}");
        Assert.Equal("Reversed", StatusOf(originalJournal));
        var reversalJournal = await GetAsync(
            $"/api/v1/journals/{reversed.GetProperty("reversalJournalId").GetString()}");
        Assert.Equal("Posted", StatusOf(reversalJournal));
        AssertJournalSides(reversalJournal, "4001", "1101", 1000000m);

        // Reversed tidak dapat diubah/dihapus/di-reverse ulang.
        var updateReversed = await ExpectMessageAsync($"/api/v1/cash/transactions/{secondId}", new
        {
            transactionDate = new DateOnly(2026, 1, 16), cashAccountId = _cashAccountId,
            counterpartAccountId = _pendapatanCoa, description = "Ditolak", amount = 1m
        }, HttpStatusCode.Conflict, HttpMethod.Put);
        Assert.Equal("Transaksi berstatus Reversed tidak dapat diubah.", updateReversed);
        await ExpectMessageAsync($"/api/v1/cash/transactions/{secondId}", null, HttpStatusCode.Conflict,
            HttpMethod.Delete);
        var doubleReverse = await ExpectMessageAsync(
            $"/api/v1/cash/transactions/{secondId}/reverse", new { }, HttpStatusCode.Conflict);
        Assert.Equal("Transaksi sudah pernah di-reverse.", doubleReverse);

        // Audit reversal lengkap.
        var actions = await AuditActionsAsync("CashTransaction", secondId);
        Assert.Contains("CashTransactionReversed", actions);
        var journalActions = await AuditActionsAsync("JournalEntry",
            Guid.Parse(reversalJournal.GetProperty("id").GetString()!));
        Assert.Contains("JournalCreated", journalActions);
    }

    [Fact]
    [Trait("Phase", "6")]
    public async Task Cash_transaction_validation_rejects_invalid_input()
    {
        if (_client is null) return;

        object ValidPayload(decimal amount = 100000m, DateOnly? date = null, Guid? counterpart = null,
            string description = "Transaksi uji", Guid? cashAccountId = null) => new
        {
            transactionDate = date ?? new DateOnly(2026, 1, 10),
            cashAccountId = cashAccountId ?? _cashAccountId,
            counterpartAccountId = counterpart ?? _pendapatanCoa,
            description,
            amount
        };

        Assert.Equal("Nominal harus lebih besar dari nol.",
            await ExpectMessageAsync("/api/v1/cash/receipts", ValidPayload(amount: 0m),
                HttpStatusCode.BadRequest));
        Assert.Equal("Nominal uang maksimal dua desimal.",
            await ExpectMessageAsync("/api/v1/cash/receipts", ValidPayload(amount: 1.005m),
                HttpStatusCode.BadRequest));
        Assert.Equal("Tidak ada periode fiskal untuk tanggal transaksi.",
            await ExpectMessageAsync("/api/v1/cash/receipts",
                ValidPayload(date: new DateOnly(2025, 6, 1)), HttpStatusCode.BadRequest));
        Assert.Equal("Deskripsi transaksi wajib diisi.",
            await ExpectMessageAsync("/api/v1/cash/receipts", ValidPayload(description: "  "),
                HttpStatusCode.BadRequest));
        Assert.Equal("Rekening kas tidak ditemukan.",
            await ExpectMessageAsync("/api/v1/cash/receipts",
                ValidPayload(cashAccountId: Guid.NewGuid()), HttpStatusCode.BadRequest));

        // Kas sendiri tidak boleh jadi akun lawan, dan perpindahan antar registry wajib transfer.
        Assert.Equal("Akun lawan harus berbeda dari rekening kas.",
            await ExpectMessageAsync("/api/v1/cash/receipts", ValidPayload(counterpart: _kasCoa),
                HttpStatusCode.BadRequest));
        Assert.Equal("Gunakan transfer untuk perpindahan antar rekening kas atau bank.",
            await ExpectMessageAsync("/api/v1/cash/receipts", ValidPayload(counterpart: _bcaCoa),
                HttpStatusCode.BadRequest));

        // Akun lawan tidak valid: tak ditemukan / header.
        Assert.Equal("Akun COA tidak ditemukan.",
            await ExpectMessageAsync("/api/v1/cash/receipts", ValidPayload(counterpart: Guid.NewGuid()),
                HttpStatusCode.BadRequest));
        var headerIssue = await ExpectMessageAsync("/api/v1/cash/receipts",
            ValidPayload(counterpart: await HeaderAccountIdAsync()), HttpStatusCode.BadRequest);
        Assert.Contains("akun header", headerIssue);

        // Rekening kas nonaktif tidak dapat dipakai.
        _ = await PostAndGetDataAsync($"/api/v1/cash/accounts/{_cashAccountId}/status",
            new { isActive = false }, HttpStatusCode.OK, HttpMethod.Patch);
        Assert.Equal("Rekening kas tidak aktif.",
            await ExpectMessageAsync("/api/v1/cash/receipts", ValidPayload(), HttpStatusCode.BadRequest));
        _ = await PostAndGetDataAsync($"/api/v1/cash/accounts/{_cashAccountId}/status",
            new { isActive = true }, HttpStatusCode.OK, HttpMethod.Patch);
    }

    // ---------- 14.4 bank & transfer ----------

    [Fact]
    [Trait("Phase", "6")]
    public async Task Bank_receipt_and_payment_post_with_journals()
    {
        if (_client is null) return;

        var receipt = await PostAndGetDataAsync("/api/v1/bank/receipts", new
        {
            transactionDate = new DateOnly(2026, 1, 10), bankAccountId = _bcaAccountId,
            counterpartAccountId = _piutangCoa, description = "Terima piutang", amount = 3000000m
        }, HttpStatusCode.Created);
        Assert.Equal("Draft", StatusOf(receipt));
        Assert.Matches(BankReceiptPattern, receipt.GetProperty("transactionNumber").GetString());
        Assert.Equal("BCA", receipt.GetProperty("bankName").GetString());
        Assert.Equal("****7890", receipt.GetProperty("accountNumberMasked").GetString());

        var posted = await PostAndGetDataAsync($"/api/v1/bank/transactions/{IdOf(receipt)}/post");
        Assert.Equal("Posted", StatusOf(posted));
        var journal = await GetAsync($"/api/v1/journals/{posted.GetProperty("journalId").GetString()}");
        AssertJournalSides(journal, "1102", "1104", 3000000m);

        var payment = await PostAndGetDataAsync("/api/v1/bank/payments", new
        {
            transactionDate = new DateOnly(2026, 1, 12), bankAccountId = _bcaAccountId,
            counterpartAccountId = _bebanCoa, description = "Bayar beban dari bank", amount = 1000000m
        }, HttpStatusCode.Created);
        Assert.Matches(BankPaymentPattern, payment.GetProperty("transactionNumber").GetString());
        var postedPayment = await PostAndGetDataAsync($"/api/v1/bank/transactions/{IdOf(payment)}/post");
        var paymentJournal = await GetAsync(
            $"/api/v1/journals/{postedPayment.GetProperty("journalId").GetString()}");
        AssertJournalSides(paymentJournal, "5001", "1102", 1000000m);

        // Saldo bank berbasis GL: 3jt − 1jt.
        var account = (await GetAsync($"/api/v1/bank/accounts/{_bcaAccountId}")).GetProperty("account");
        Assert.Equal(2000000m, DecimalOf(account.GetProperty("balance"), "closingBalance"));

        // Nomor penuh tidak pernah muncul pada daftar transaksi.
        using var listResponse = await _client.GetAsync("/api/v1/bank/transactions");
        var listBody = await listResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("1234567890", listBody);
        var actions = await AuditActionsAsync("BankTransaction", IdOf(receipt));
        Assert.Contains("BankTransactionPosted", actions);

        // Posting ulang ditolak.
        var repost = await ExpectMessageAsync($"/api/v1/bank/transactions/{IdOf(receipt)}/post", null,
            HttpStatusCode.Conflict);
        Assert.Equal("Hanya transaksi Draft yang dapat diposting.", repost);
    }

    [Fact]
    [Trait("Phase", "6")]
    public async Task Posting_and_reversal_reject_closed_fiscal_period()
    {
        if (_client is null) return;

        // Periode khusus uji (fixture me-reset FiscalPeriods pada setiap test):
        // Juni 2025 sudah tertutup untuk menolak posting; Juli 2025 Open agar
        // reversal dapat diuji setelah periodenya ditutup. Monthly wajib bernaung
        // di bawah Annual (CK_FiscalPeriods_AnnualParent).
        await using (var scope = _factory!.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            var annual2025 = Guid.NewGuid();
            db.FiscalPeriods.AddRange(
                new FiscalPeriod
                {
                    Id = annual2025, Name = "Tahunan 2025",
                    StartDate = new DateOnly(2025, 1, 1), EndDate = new DateOnly(2025, 12, 31),
                    PeriodType = FiscalPeriodType.Annual
                },
                new FiscalPeriod
                {
                    Id = Guid.NewGuid(), Name = "Juni 2025 (Tertutup)",
                    StartDate = new DateOnly(2025, 6, 1), EndDate = new DateOnly(2025, 6, 30),
                    PeriodType = FiscalPeriodType.Monthly, ParentPeriodId = annual2025,
                    Status = FiscalPeriodStatus.Closed
                },
                new FiscalPeriod
                {
                    Id = Guid.NewGuid(), Name = "Juli 2025",
                    StartDate = new DateOnly(2025, 7, 1), EndDate = new DateOnly(2025, 7, 31),
                    PeriodType = FiscalPeriodType.Monthly, ParentPeriodId = annual2025,
                    Status = FiscalPeriodStatus.Open
                });
            await db.SaveChangesAsync();
        }

        // Kas: Draft boleh dibuat pada periode tertutup, tetapi posting ditolak 400.
        var cashDraft = await PostAndGetDataAsync("/api/v1/cash/receipts", new
        {
            transactionDate = new DateOnly(2025, 6, 15), cashAccountId = _cashAccountId,
            counterpartAccountId = _pendapatanCoa, description = "Periode tertutup",
            amount = 100000m
        }, HttpStatusCode.Created);
        var cashMessage = await ExpectMessageAsync(
            $"/api/v1/cash/transactions/{IdOf(cashDraft)}/post", null, HttpStatusCode.BadRequest);
        Assert.Equal("Periode fiskal tanggal transaksi harus berstatus Open untuk posting.", cashMessage);
        Assert.Equal("Draft", StatusOf(await GetAsync($"/api/v1/cash/transactions/{IdOf(cashDraft)}")));
        Assert.DoesNotContain("CashTransactionPosted",
            await AuditActionsAsync("CashTransaction", IdOf(cashDraft)));

        // Bank: penolakan yang sama pada posting.
        var bankDraft = await PostAndGetDataAsync("/api/v1/bank/receipts", new
        {
            transactionDate = new DateOnly(2025, 6, 15), bankAccountId = _bcaAccountId,
            counterpartAccountId = _piutangCoa, description = "Periode tertutup",
            amount = 250000m
        }, HttpStatusCode.Created);
        var bankMessage = await ExpectMessageAsync(
            $"/api/v1/bank/transactions/{IdOf(bankDraft)}/post", null, HttpStatusCode.BadRequest);
        Assert.Equal("Periode fiskal tanggal transaksi harus berstatus Open untuk posting.", bankMessage);
        Assert.Equal("Draft", StatusOf(await GetAsync($"/api/v1/bank/transactions/{IdOf(bankDraft)}")));
        Assert.DoesNotContain("BankTransactionPosted",
            await AuditActionsAsync("BankTransaction", IdOf(bankDraft)));

        // Reversal: Posted pada periode Open, lalu periode ditutup → reversal ditolak 400.
        var receipt = await PostAndGetDataAsync("/api/v1/cash/receipts", new
        {
            transactionDate = new DateOnly(2025, 7, 10), cashAccountId = _cashAccountId,
            counterpartAccountId = _pendapatanCoa, description = "Sebelum periode ditutup",
            amount = 50000m
        }, HttpStatusCode.Created);
        _ = await PostAndGetDataAsync($"/api/v1/cash/transactions/{IdOf(receipt)}/post");
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            await db.FiscalPeriods
                .Where(x => x.StartDate == new DateOnly(2025, 7, 1) && x.EndDate == new DateOnly(2025, 7, 31))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, FiscalPeriodStatus.Closed));
        }
        var reverseMessage = await ExpectMessageAsync(
            $"/api/v1/cash/transactions/{IdOf(receipt)}/reverse", new { }, HttpStatusCode.BadRequest);
        Assert.Equal("Periode fiskal tanggal reversal harus berstatus Open.", reverseMessage);
        Assert.Equal("Posted", StatusOf(await GetAsync($"/api/v1/cash/transactions/{IdOf(receipt)}")));
        Assert.DoesNotContain("CashTransactionReversed",
            await AuditActionsAsync("CashTransaction", IdOf(receipt)));
    }

    [Fact]
    [Trait("Phase", "6")]
    public async Task Transfers_three_kinds_create_and_post_with_distinct_sides()
    {
        if (_client is null) return;

        // Modal kas dulu agar saldo kas positif.
        var seed = await PostAndGetDataAsync("/api/v1/cash/receipts", new
        {
            transactionDate = new DateOnly(2026, 1, 5), cashAccountId = _cashAccountId,
            counterpartAccountId = _pendapatanCoa, description = "Modal kerja", amount = 5000000m
        }, HttpStatusCode.Created);
        _ = await PostAndGetDataAsync($"/api/v1/cash/transactions/{IdOf(seed)}/post");

        // 1) Kas → Bank.
        var toBank = await PostAndGetDataAsync("/api/v1/bank/transfers", new
        {
            transferType = "CashToBank", sourceCashAccountId = _cashAccountId,
            destinationBankAccountId = _bcaAccountId, transactionDate = new DateOnly(2026, 1, 14),
            description = "Setor ke BCA", amount = 1500000m
        }, HttpStatusCode.Created);
        Assert.Equal("Draft", StatusOf(toBank));
        Assert.Equal("CashToBank", toBank.GetProperty("transferType").GetString());
        Assert.Matches(TransferPattern, toBank.GetProperty("transactionNumber").GetString());
        Assert.Equal(_bcaAccountId, Guid.Parse(toBank.GetProperty("bankAccountId").GetString()!));
        Assert.Equal("1101", toBank.GetProperty("transferSourceCode").GetString());
        Assert.Equal("1102", toBank.GetProperty("transferDestinationCode").GetString());
        var postedToBank = await PostAndGetDataAsync($"/api/v1/bank/transactions/{IdOf(toBank)}/post");
        Assert.Equal("Posted", StatusOf(postedToBank));
        var toBankJournal = await GetAsync(
            $"/api/v1/journals/{postedToBank.GetProperty("journalId").GetString()}");
        AssertJournalSides(toBankJournal, "1102", "1101", 1500000m);

        // Transfer memakai audit BankTransferPosted (bukan BankTransactionPosted).
        var toBankActions = await AuditActionsAsync("BankTransaction", IdOf(toBank));
        Assert.Contains("BankTransferPosted", toBankActions);
        Assert.DoesNotContain("BankTransactionPosted", toBankActions);

        // 2) Bank → Kas (sisi berlawanan).
        var toCash = await PostAndGetDataAsync("/api/v1/bank/transfers", new
        {
            transferType = "BankToCash", sourceBankAccountId = _mandiriAccountId,
            destinationCashAccountId = _cashAccountId, transactionDate = new DateOnly(2026, 1, 15),
            description = "Tarik dari Mandiri", amount = 250000m
        }, HttpStatusCode.Created);
        Assert.Equal("BankToCash", toCash.GetProperty("transferType").GetString());
        Assert.Equal("1103", toCash.GetProperty("transferSourceCode").GetString());
        Assert.Equal("1101", toCash.GetProperty("transferDestinationCode").GetString());
        var postedToCash = await PostAndGetDataAsync($"/api/v1/bank/transactions/{IdOf(toCash)}/post");
        var toCashJournal = await GetAsync(
            $"/api/v1/journals/{postedToCash.GetProperty("journalId").GetString()}");
        AssertJournalSides(toCashJournal, "1101", "1103", 250000m);

        // 3) Bank → Bank (dua sisi registry bank, bankAccountId = sumber).
        var bankToBank = await PostAndGetDataAsync("/api/v1/bank/transfers", new
        {
            transferType = "BankToBank", sourceBankAccountId = _bcaAccountId,
            destinationBankAccountId = _mandiriAccountId, transactionDate = new DateOnly(2026, 1, 16),
            description = "Antar bank", amount = 500000m
        }, HttpStatusCode.Created);
        Assert.Equal(_bcaAccountId, Guid.Parse(bankToBank.GetProperty("bankAccountId").GetString()!));
        Assert.Equal("1102", bankToBank.GetProperty("transferSourceCode").GetString());
        Assert.Equal("1103", bankToBank.GetProperty("transferDestinationCode").GetString());
        var postedBankToBank = await PostAndGetDataAsync(
            $"/api/v1/bank/transactions/{IdOf(bankToBank)}/post");
        var bankToBankJournal = await GetAsync(
            $"/api/v1/journals/{postedBankToBank.GetProperty("journalId").GetString()}");
        AssertJournalSides(bankToBankJournal, "1103", "1102", 500000m);

        // Saldo ketiga rekening = hasil tanpa penghitungan ganda.
        var kas = (await GetAsync($"/api/v1/cash/accounts/{_cashAccountId}")).GetProperty("account");
        var bca = (await GetAsync($"/api/v1/bank/accounts/{_bcaAccountId}")).GetProperty("account");
        var mandiri = (await GetAsync($"/api/v1/bank/accounts/{_mandiriAccountId}")).GetProperty("account");
        Assert.Equal(5000000m - 1500000m + 250000m,
            DecimalOf(kas.GetProperty("balance"), "closingBalance"));
        Assert.Equal(1500000m - 500000m,
            DecimalOf(bca.GetProperty("balance"), "closingBalance"));
        Assert.Equal(-250000m + 500000m,
            DecimalOf(mandiri.GetProperty("balance"), "closingBalance"));

        // Detail transfer menampilkan kedua sisi COA.
        var detail = await GetAsync($"/api/v1/bank/transactions/{IdOf(bankToBank)}");
        Assert.Equal("1102", detail.GetProperty("transferSourceCode").GetString());
        Assert.Equal("1103", detail.GetProperty("transferDestinationCode").GetString());
        Assert.Equal("Bank BCA", detail.GetProperty("transferSourceName").GetString());
        Assert.Equal("Bank Mandiri", detail.GetProperty("transferDestinationName").GetString());
    }

    [Fact]
    [Trait("Phase", "6")]
    public async Task Transfer_rejects_invalid_sides_and_inactive_accounts()
    {
        if (_client is null) return;

        // Sumber = tujuan (transfer ke diri sendiri).
        var sameSide = await ExpectMessageAsync("/api/v1/bank/transfers", new
        {
            transferType = "BankToBank", sourceBankAccountId = _bcaAccountId,
            destinationBankAccountId = _bcaAccountId, transactionDate = new DateOnly(2026, 1, 14),
            description = "Diri sendiri", amount = 1000m
        }, HttpStatusCode.BadRequest);
        Assert.Equal("Akun sumber dan tujuan harus berbeda.", sameSide);

        // Sisi wajib sesuai jenis transfer.
        var missingSide = await ExpectMessageAsync("/api/v1/bank/transfers", new
        {
            transferType = "CashToBank", sourceCashAccountId = _cashAccountId,
            transactionDate = new DateOnly(2026, 1, 14), description = "Tanpa tujuan", amount = 1000m
        }, HttpStatusCode.BadRequest);
        Assert.Equal("Transfer kas ke bank memerlukan rekening kas sumber dan rekening bank tujuan.",
            missingSide);

        // Registry tidak ditemukan / id bukan registry yang dimaksud.
        var unknownSource = await ExpectMessageAsync("/api/v1/bank/transfers", new
        {
            transferType = "CashToBank", sourceCashAccountId = Guid.NewGuid(),
            destinationBankAccountId = _bcaAccountId, transactionDate = new DateOnly(2026, 1, 14),
            description = "Sumber hilang", amount = 1000m
        }, HttpStatusCode.BadRequest);
        Assert.Equal("Rekening sumber tidak ditemukan.", unknownSource);

        var wrongRegistry = await ExpectMessageAsync("/api/v1/bank/transfers", new
        {
            transferType = "CashToBank", sourceCashAccountId = _cashAccountId,
            destinationBankAccountId = _cashAccountId, transactionDate = new DateOnly(2026, 1, 14),
            description = "Id kas di posisi bank", amount = 1000m
        }, HttpStatusCode.BadRequest);
        Assert.Equal("Rekening tujuan tidak ditemukan.", wrongRegistry);

        // Nominal nol dan rekening bank nonaktif.
        Assert.Equal("Nominal harus lebih besar dari nol.",
            await ExpectMessageAsync("/api/v1/bank/transfers", new
            {
                transferType = "CashToBank", sourceCashAccountId = _cashAccountId,
                destinationBankAccountId = _bcaAccountId, transactionDate = new DateOnly(2026, 1, 14),
                description = "Nol", amount = 0m
            }, HttpStatusCode.BadRequest));

        _ = await PostAndGetDataAsync($"/api/v1/bank/accounts/{_bcaAccountId}/status",
            new { isActive = false }, HttpStatusCode.OK, HttpMethod.Patch);
        var inactive = await ExpectMessageAsync("/api/v1/bank/transfers", new
        {
            transferType = "CashToBank", sourceCashAccountId = _cashAccountId,
            destinationBankAccountId = _bcaAccountId, transactionDate = new DateOnly(2026, 1, 14),
            description = "Bank nonaktif", amount = 1000m
        }, HttpStatusCode.BadRequest);
        Assert.Equal("Rekening tujuan tidak aktif.", inactive);

        // Penerimaan bank dengan akun lawan registry juga wajib lewat transfer.
        var counterpart = await ExpectMessageAsync("/api/v1/bank/receipts", new
        {
            transactionDate = new DateOnly(2026, 1, 14), bankAccountId = _mandiriAccountId,
            counterpartAccountId = _kasCoa, description = "Salah jalur", amount = 1000m
        }, HttpStatusCode.BadRequest);
        Assert.Equal("Gunakan transfer untuk perpindahan antar rekening kas atau bank.", counterpart);
    }

    // ---------- riwayat kas ----------

    [Fact]
    [Trait("Phase", "6")]
    public async Task Cash_history_filters_kinds_and_reflects_gl_balance()
    {
        if (_client is null) return;

        // Seed: penerimaan 5jt, pengeluaran 2jt, kas→bank 1jt, bank→kas 500rb (semua Posted).
        var receipt = await PostAndGetDataAsync("/api/v1/cash/receipts", new
        {
            transactionDate = new DateOnly(2026, 1, 10), cashAccountId = _cashAccountId,
            counterpartAccountId = _pendapatanCoa, description = "Penerimaan", amount = 5000000m
        }, HttpStatusCode.Created);
        _ = await PostAndGetDataAsync($"/api/v1/cash/transactions/{IdOf(receipt)}/post");
        var payment = await PostAndGetDataAsync("/api/v1/cash/payments", new
        {
            transactionDate = new DateOnly(2026, 1, 12), cashAccountId = _cashAccountId,
            counterpartAccountId = _bebanCoa, description = "Pengeluaran", amount = 2000000m
        }, HttpStatusCode.Created);
        _ = await PostAndGetDataAsync($"/api/v1/cash/transactions/{IdOf(payment)}/post");
        var toBank = await PostAndGetDataAsync("/api/v1/bank/transfers", new
        {
            transferType = "CashToBank", sourceCashAccountId = _cashAccountId,
            destinationBankAccountId = _bcaAccountId, transactionDate = new DateOnly(2026, 1, 14),
            description = "Setor", amount = 1000000m
        }, HttpStatusCode.Created);
        _ = await PostAndGetDataAsync($"/api/v1/bank/transactions/{IdOf(toBank)}/post");
        var toCash = await PostAndGetDataAsync("/api/v1/bank/transfers", new
        {
            transferType = "BankToCash", sourceBankAccountId = _mandiriAccountId,
            destinationCashAccountId = _cashAccountId, transactionDate = new DateOnly(2026, 1, 16),
            description = "Tarik", amount = 500000m
        }, HttpStatusCode.Created);
        _ = await PostAndGetDataAsync($"/api/v1/bank/transactions/{IdOf(toCash)}/post");

        // Seluruh riwayat kas: 2 transaksi + 2 transfer.
        var all = await GetAsync("/api/v1/cash/transactions");
        Assert.Equal(4, all.GetProperty("total").GetInt32());
        var items = ItemsOf(all);
        Assert.Contains(items, x => x.GetProperty("kind").GetString() == "Receipt");
        Assert.Contains(items, x => x.GetProperty("kind").GetString() == "Payment");
        Assert.Contains(items, x => x.GetProperty("kind").GetString() == "TransferOut");
        Assert.Contains(items, x => x.GetProperty("kind").GetString() == "TransferIn");

        // Filter per jenis: kas→bank = keluar (TransferOut), bank→kas = masuk (TransferIn).
        var receipts = ItemsOf(await GetAsync("/api/v1/cash/transactions?kind=Receipt"));
        Assert.Single(receipts);
        Assert.Equal("Receipt", receipts[0].GetProperty("kind").GetString());
        var payments = ItemsOf(await GetAsync("/api/v1/cash/transactions?kind=Payment"));
        Assert.Single(payments);
        Assert.Equal("Payment", payments[0].GetProperty("kind").GetString());
        var transferOut = ItemsOf(await GetAsync("/api/v1/cash/transactions?kind=TransferOut"));
        Assert.Single(transferOut);
        Assert.Matches(TransferPattern, transferOut[0].GetProperty("transactionNumber").GetString());
        var transferIn = ItemsOf(await GetAsync("/api/v1/cash/transactions?kind=TransferIn"));
        Assert.Single(transferIn);
        Assert.Matches(TransferPattern, transferIn[0].GetProperty("transactionNumber").GetString());

        // Drill-down jurnal dari riwayat kas.
        Assert.Matches(JournalPattern, transferOut[0].GetProperty("journalNumber").GetString());
        var transferOutJournal = await GetAsync(
            $"/api/v1/journals/{transferOut[0].GetProperty("journalId").GetString()}");
        AssertJournalSides(transferOutJournal, "1102", "1101", 1000000m);

        // Label transfer memakai nomor bank yang di-mask.
        Assert.Contains("****", transferIn[0].GetProperty("counterpartLabel").GetString());

        // Saldo kas berbasis GL: 5jt − 2jt − 1jt + 500rb.
        var account = (await GetAsync($"/api/v1/cash/accounts/{_cashAccountId}")).GetProperty("account");
        Assert.Equal(2500000m, DecimalOf(account.GetProperty("balance"), "closingBalance"));

        // Filter status & rentang tanggal.
        var drafts = await GetAsync("/api/v1/cash/transactions?status=Draft");
        Assert.Equal(0, drafts.GetProperty("total").GetInt32());
        var ranged = await GetAsync("/api/v1/cash/transactions?startDate=2026-01-15&endDate=2026-01-31");
        Assert.Equal(1, ranged.GetProperty("total").GetInt32());
    }

    [Fact]
    [Trait("Phase", "6")]
    public async Task Viewer_can_read_but_never_mutate_cash_and_bank()
    {
        if (_client is null) return;
        await LoginAsAsync(_viewerEmail);

        // Baca selalu boleh.
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/cash/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/cash/transactions")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/bank/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/bank/transactions")).StatusCode);

        object ReceiptPayload() => new
        {
            transactionDate = new DateOnly(2026, 1, 10), cashAccountId = _cashAccountId,
            counterpartAccountId = _pendapatanCoa, description = "Ditolak untuk viewer", amount = 1000m
        };

        // Semua mutasi ditolak 403.
        await ExpectStatusAsync("/api/v1/cash/receipts", ReceiptPayload(), HttpStatusCode.Forbidden);
        await ExpectStatusAsync("/api/v1/cash/payments", ReceiptPayload(), HttpStatusCode.Forbidden);
        await ExpectStatusAsync("/api/v1/bank/receipts", new
        {
            transactionDate = new DateOnly(2026, 1, 10), bankAccountId = _bcaAccountId,
            counterpartAccountId = _piutangCoa, description = "Ditolak", amount = 1000m
        }, HttpStatusCode.Forbidden);
        await ExpectStatusAsync("/api/v1/bank/transfers", new
        {
            transferType = "CashToBank", sourceCashAccountId = _cashAccountId,
            destinationBankAccountId = _bcaAccountId, transactionDate = new DateOnly(2026, 1, 11),
            description = "Ditolak", amount = 1000m
        }, HttpStatusCode.Forbidden);
        await ExpectStatusAsync("/api/v1/cash/accounts", new { accountId = _kasKecilCoa },
            HttpStatusCode.Forbidden);
        await ExpectStatusAsync("/api/v1/bank/accounts", new
        {
            bankName = "Ditolak", accountName = "Ditolak", accountNumber = "12345678",
            accountId = _danamonCoa
        }, HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"/api/v1/cash/accounts/{_cashAccountId}/status",
            new { isActive = false }, HttpStatusCode.Forbidden, HttpMethod.Patch);
    }
}
