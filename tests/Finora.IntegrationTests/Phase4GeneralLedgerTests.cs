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
/// Phase 4 — General Ledger &amp; Trial Balance: saldo berjalan, filter tanggal/periode,
/// reversal, integrasi GL↔TB, otorisasi, dan read-only (matriks §12).
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase4GeneralLedgerTests : IAsyncLifetime
{
    private const string Password = "Strong-pass-123!";
    private readonly string? _connection = Environment.GetEnvironmentVariable("FINORA_TEST_CONNECTION");
    private WebApplicationFactory<Program>? _factory;
    private HttpClient? _client;
    private string _csrf = "";
    private string _adminEmail = "";
    private string _accountantEmail = "";
    private string _viewerEmail = "";
    private Guid _kasId;
    private Guid _modalId;
    private Guid _pendapatanId;
    private Guid _bankId;
    private Guid _headerId;
    private Guid _openPeriodId;
    private Guid _closedPeriodId;
    private static readonly DateOnly DefaultDate = new(2026, 1, 15);
    private static readonly DateOnly EarlyDate = new(2026, 1, 10);
    private static readonly DateOnly LateDate = new(2026, 1, 25);
    private static readonly DateOnly ReversalDate = new(2026, 1, 20);

    private static readonly string[] ReportPaths =
    [
        "/api/v1/general-ledger/accounts",
        "/api/v1/general-ledger/accounts/{0}/transactions",
        "/api/v1/general-ledger/accounts/{0}/summary",
        "/api/v1/general-ledger/accounts/{0}/transactions/export",
        "/api/v1/trial-balance",
        "/api/v1/trial-balance/summary",
        "/api/v1/trial-balance/export",
    ];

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

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        await db.Database.MigrateAsync();

        // Jurnal di-truncate (trigger proteksi memblokir delete fisik jurnal non-Draft).
        await db.Database.ExecuteSqlRawAsync("""TRUNCATE TABLE "PeriodEndChecklistResults", "PeriodEndAdjustments", "PeriodEndClosings", "PeriodEndValidations", "PeriodEndWorkflows", "YearEndClosingSettings", "JournalEntries", "JournalLines", "CashTransactions", "BankTransactions", "StatementLines", "CashAccounts", "BankAccounts", "BankReconciliations", "TransactionSequences", "PaymentAllocations", "SalesInvoiceLines", "PurchaseInvoiceLines", "SalesInvoices", "PurchaseInvoices", "Receivables", "Payables", "Customers", "Suppliers", "FixedAssetDisposals", "DepreciationSchedules", "FixedAssets", "FixedAssetCategories" """);
        await db.Database.ExecuteSqlRawAsync("DELETE FROM \"JournalSequences\"");
        // Monthly dihapus dulu agar parent (annual) tidak melanggar CK_FiscalPeriods_AnnualParent.
        await db.FiscalPeriods.Where(x => x.PeriodType == FiscalPeriodType.Monthly).ExecuteDeleteAsync();
        await db.FiscalPeriods.Where(x => x.PeriodType == FiscalPeriodType.Annual).ExecuteDeleteAsync();
        await db.Accounts.ExecuteUpdateAsync(s => s.SetProperty(x => x.ParentAccountId, x => (Guid?)null));
        await db.Accounts.ExecuteDeleteAsync();
        await db.Companies.ExecuteDeleteAsync();

        foreach (var roleName in new[] { "Administrator", "Accountant", "Viewer" })
        {
            if (!await db.Roles.AnyAsync(role => role.Name == roleName))
                db.Roles.Add(new AppRole { Id = Guid.NewGuid(), Name = roleName, NormalizedName = roleName.ToUpperInvariant() });
        }
        await db.SaveChangesAsync();

        await SeedAccountingFixtureAsync(db);

        _adminEmail = await CreateUserWithRoleAsync(db, "Administrator", "admin");
        _accountantEmail = await CreateUserWithRoleAsync(db, "Accountant", "accountant");
        _viewerEmail = await CreateUserWithRoleAsync(db, "Viewer", "viewer");
        await FetchCsrfAsync();
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null) await _factory.DisposeAsync();
    }

    private async Task SeedAccountingFixtureAsync(FinoraDbContext db)
    {
        var headerAsset = AddAccount("1000", "Aset", AccountType.Asset, null, true, true);
        var headerEquity = AddAccount("3000", "Ekuitas", AccountType.Equity, null, true, true);
        var headerRevenue = AddAccount("4000", "Pendapatan", AccountType.Revenue, null, true, true);
        var kas = AddAccount("1001", "Kas", AccountType.Asset, headerAsset, false, true);
        var bank = AddAccount("1002", "Bank", AccountType.Asset, headerAsset, false, false);
        var modal = AddAccount("3001", "Modal Pemilik", AccountType.Equity, headerEquity, false, true);
        var revenue = AddAccount("4001", "Pendapatan Jasa", AccountType.Revenue, headerRevenue, false, true);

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
            PeriodType = FiscalPeriodType.Monthly, ParentPeriodId = annual.Id, Status = FiscalPeriodStatus.Closed
        };
        db.AddRange(annual, january, february);
        await db.SaveChangesAsync();

        _kasId = kas;
        _modalId = modal;
        _pendapatanId = revenue;
        _bankId = bank;
        _headerId = headerAsset;
        _openPeriodId = january.Id;
        _closedPeriodId = february.Id;

        Guid AddAccount(string code, string name, AccountType type, Guid? parent, bool isHeader, bool isActive)
        {
            var id = Guid.NewGuid();
            db.Accounts.Add(new Account
            {
                Id = id, AccountCode = code, AccountName = name, AccountType = type,
                NormalBalance = AccountingRules.ExpectedNormalBalance(type), ParentAccountId = parent,
                IsHeader = isHeader, IsActive = isActive, DisplayOrder = 0
            });
            return id;
        }
    }

    // ---------- helpers ----------

    private static object DebitLine(Guid accountId, decimal amount, string? description = null) =>
        new { accountId, description, debit = amount, credit = 0m };

    private static object CreditLine(Guid accountId, decimal amount, string? description = null) =>
        new { accountId, description, debit = 0m, credit = amount };

    private async Task<JsonElement> PostJournalAsync(DateOnly date, object[] lines,
        string description = "Jurnal Phase 4", string? reference = null, Guid? periodId = null)
    {
        var payload = new
        {
            journalDate = date,
            description,
            referenceNumber = reference,
            fiscalPeriodId = periodId ?? _openPeriodId,
            lines
        };
        var draft = await CreateDraftAsync(payload);
        return await PostDraftAsync(draft);
    }

    /// <summary>Jurnal standar Kas (debit) / Modal (credit) — sisi normal kedua akun.</summary>
    private Task<JsonElement> PostKasModalAsync(decimal amount, DateOnly date = default,
        string description = "Jurnal Phase 4", string? reference = null) =>
        PostJournalAsync(date == default ? DefaultDate : date,
            [DebitLine(_kasId, amount), CreditLine(_modalId, amount)], description, reference);

    private async Task<JsonElement> CreateDraftAsync(object payload)
    {
        var response = await SendWithCsrfAsync("/api/v1/journals", payload);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadDataAsync(response);
    }

    private async Task<JsonElement> PostDraftAsync(JsonElement draft)
    {
        var response = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(draft)}/post", null, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadDataAsync(response);
    }

    private static Guid IdOf(JsonElement data) => Guid.Parse(data.GetProperty("id").GetString()!);

    private static string NumberOf(JsonElement data) => data.GetProperty("journalNumber").GetString()!;

    private static string StatusOf(JsonElement data) => data.GetProperty("status").GetString()!;

    private static List<JsonElement> ItemsOf(JsonElement data) =>
        data.GetProperty("items").EnumerateArray().ToList();

    private static JsonElement FindByCode(IEnumerable<JsonElement> items, string code) =>
        items.First(item => item.GetProperty("accountCode").GetString() == code);

    private static decimal DecimalOf(JsonElement item, string property) => item.GetProperty(property).GetDecimal();

    private static async Task<string> CreateUserWithRoleAsync(FinoraDbContext db, string roleName, string prefix)
    {
        var email = $"phase4-{prefix}-{Guid.NewGuid():N}@example.test";
        var id = Guid.NewGuid();
        var role = await db.Roles.SingleAsync(item => item.Name == roleName);
        var user = new AppUser
        {
            Id = id, UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email,
            NormalizedEmail = email.ToUpperInvariant(), EmailConfirmed = true, IsActive = true,
            FullName = $"Phase4 {prefix}", SecurityStamp = Guid.NewGuid().ToString()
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

    private static async Task<JsonElement> ReadRootAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(json).RootElement;
    }

    private async Task<JsonElement> GetAsync(string path) => await ReadDataAsync(await _client!.GetAsync(path));

    private string LedgerPath(string suffix, Guid accountId) =>
        $"/api/v1/general-ledger/accounts/{accountId}{suffix}";

    // ---------- 12.1 General Ledger ----------

    [Fact]
    [Trait("Phase", "4")]
    public async Task Gl_transactions_show_opening_running_and_closing_balances()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var early = await PostKasModalAsync(10000000m, EarlyDate);
        var late = await PostKasModalAsync(5000000m, DefaultDate);
        _ = early;

        var page = await GetAsync(LedgerPath("/transactions", _kasId) + "?startDate=2026-01-15&endDate=2026-01-31");
        Assert.Equal(10000000m, DecimalOf(page, "openingBalance"));
        Assert.Equal(5000000m, DecimalOf(page, "totalDebit"));
        Assert.Equal(0m, DecimalOf(page, "totalCredit"));
        Assert.Equal(5000000m, DecimalOf(page, "difference"));
        Assert.Equal(15000000m, DecimalOf(page, "closingBalance"));
        Assert.Equal(1, page.GetProperty("total").GetInt32());
        Assert.Equal("2026-01-15", page.GetProperty("period").GetProperty("startDate").GetString());
        Assert.Equal("2026-01-31", page.GetProperty("period").GetProperty("endDate").GetString());
        Assert.Equal("1001", page.GetProperty("account").GetProperty("accountCode").GetString());
        Assert.Equal("Debit", page.GetProperty("account").GetProperty("normalBalance").GetString());

        var items = ItemsOf(page);
        Assert.Single(items);
        Assert.Equal(NumberOf(late), items[0].GetProperty("journalNumber").GetString());
        Assert.Equal(15000000m, DecimalOf(items[0], "runningBalance"));
        Assert.Equal(5000000m, DecimalOf(items[0], "debit"));
        Assert.Equal("Posted", items[0].GetProperty("status").GetString());

        // Summary endpoint menampilkan angka yang sama dengan mutasi + saldo.
        var summary = await GetAsync(LedgerPath("/summary", _kasId) + "?startDate=2026-01-15&endDate=2026-01-31");
        Assert.Equal(10000000m, DecimalOf(summary, "openingBalance"));
        Assert.Equal(5000000m, DecimalOf(summary, "totalDebit"));
        Assert.Equal(15000000m, DecimalOf(summary, "closingBalance"));
        Assert.Equal(1, summary.GetProperty("transactionCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("period").GetProperty("fiscalPeriodName").ValueKind);
        Assert.Equal("2026-01-15 s/d 2026-01-31", summary.GetProperty("period").GetProperty("label").GetString());
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Gl_running_balance_orders_deterministically_across_pages()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var first = await PostKasModalAsync(10000000m, EarlyDate);
        var numbers = new List<string> { NumberOf(first) };
        for (var i = 0; i < 4; i++)
            numbers.Add(NumberOf(await PostKasModalAsync(10000000m, DefaultDate)));

        var page1 = ItemsOf(await GetAsync(LedgerPath("/transactions", _kasId) + "?page=1&pageSize=2"));
        Assert.Equal(2, page1.Count);
        Assert.Equal(EarlyDate.ToString("yyyy-MM-dd"), page1[0].GetProperty("journalDate").GetString());
        Assert.Equal(numbers[0], page1[0].GetProperty("journalNumber").GetString());
        Assert.Equal(10000000m, DecimalOf(page1[0], "runningBalance"));
        Assert.Equal(numbers[1], page1[1].GetProperty("journalNumber").GetString());
        Assert.Equal(20000000m, DecimalOf(page1[1], "runningBalance"));

        // Halaman 2 memakai agregat baris sebelum baris pertama halaman (jalur prior aggregate).
        var page2 = ItemsOf(await GetAsync(LedgerPath("/transactions", _kasId) + "?page=2&pageSize=2"));
        Assert.Equal(2, page2.Count);
        Assert.Equal(numbers[2], page2[0].GetProperty("journalNumber").GetString());
        Assert.Equal(30000000m, DecimalOf(page2[0], "runningBalance"));
        Assert.Equal(numbers[3], page2[1].GetProperty("journalNumber").GetString());
        Assert.Equal(40000000m, DecimalOf(page2[1], "runningBalance"));

        var page3 = ItemsOf(await GetAsync(LedgerPath("/transactions", _kasId) + "?page=3&pageSize=2"));
        Assert.Single(page3);
        Assert.Equal(50000000m, DecimalOf(page3[0], "runningBalance"));

        // Nomor jurnal naik menentukannya pada tanggal sama; tanggal tidak pernah turun.
        var allPages = page1.Concat(page2).Concat(page3).ToList();
        for (var i = 1; i < allPages.Count; i++)
        {
            var previousDate = allPages[i - 1].GetProperty("journalDate").GetString();
            var currentDate = allPages[i].GetProperty("journalDate").GetString();
            Assert.True(string.CompareOrdinal(previousDate, currentDate) <= 0);
            if (previousDate == currentDate)
                Assert.True(string.CompareOrdinal(allPages[i - 1].GetProperty("journalNumber").GetString(),
                    allPages[i].GetProperty("journalNumber").GetString()) < 0);
        }

        // Halaman melewati rentang: kosong tetapi total tetap benar.
        var beyond = await GetAsync(LedgerPath("/transactions", _kasId) + "?page=99&pageSize=2");
        Assert.Empty(ItemsOf(beyond));
        Assert.Equal(5, beyond.GetProperty("total").GetInt32());
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Gl_sort_descending_keeps_chronological_running_balance()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        await PostKasModalAsync(10000000m, EarlyDate);
        await PostKasModalAsync(5000000m, DefaultDate);

        var page = await GetAsync(LedgerPath("/transactions", _kasId) + "?sort=-date");
        var items = ItemsOf(page);
        Assert.Equal(2, items.Count);
        // Baris terbaru tampil pertama dengan saldo penuh; baris lama mengurangi mutasi baris sebelumnya.
        Assert.Equal(DefaultDate.ToString("yyyy-MM-dd"), items[0].GetProperty("journalDate").GetString());
        Assert.Equal(15000000m, DecimalOf(items[0], "runningBalance"));
        Assert.Equal(EarlyDate.ToString("yyyy-MM-dd"), items[1].GetProperty("journalDate").GetString());
        Assert.Equal(10000000m, DecimalOf(items[1], "runningBalance"));
        Assert.Equal(15000000m, DecimalOf(page, "closingBalance"));
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Gl_credit_normal_account_uses_credit_minus_debit_math()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        await PostKasModalAsync(7000000m);

        var page = await GetAsync(LedgerPath("/transactions", _modalId));
        Assert.Equal("Credit", page.GetProperty("account").GetProperty("normalBalance").GetString());
        Assert.Equal(0m, DecimalOf(page, "openingBalance"));
        Assert.Equal(0m, DecimalOf(page, "totalDebit"));
        Assert.Equal(7000000m, DecimalOf(page, "totalCredit"));
        Assert.Equal(7000000m, DecimalOf(page, "closingBalance"));
        var items = ItemsOf(page);
        Assert.Single(items);
        Assert.Equal(7000000m, DecimalOf(items[0], "runningBalance"));
        Assert.Equal(7000000m, DecimalOf(items[0], "credit"));
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Gl_abnormal_balance_is_negative_and_not_hidden()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        // Kas (Debit-normal) dikreditkan → saldo abnormal negatif, tetap ditampilkan.
        await PostJournalAsync(DefaultDate, [CreditLine(_kasId, 4000000m), DebitLine(_modalId, 4000000m)],
            "Pengeluaran kas ke modal");

        var page = await GetAsync(LedgerPath("/transactions", _kasId));
        Assert.Equal(0m, DecimalOf(page, "totalDebit"));
        Assert.Equal(4000000m, DecimalOf(page, "totalCredit"));
        Assert.Equal(-4000000m, DecimalOf(page, "closingBalance"));
        var items = ItemsOf(page);
        Assert.Single(items);
        Assert.Equal(-4000000m, DecimalOf(items[0], "runningBalance"));
        Assert.Equal(4000000m, DecimalOf(items[0], "credit"));
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Gl_date_and_period_filters_apply_to_transactions()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var early = await PostKasModalAsync(10000000m, EarlyDate);
        await PostKasModalAsync(5000000m, LateDate);

        // endDate saja → saldo kumulatif hingga batas akhir.
        var until = await GetAsync(LedgerPath("/transactions", _kasId) + "?endDate=2026-01-15");
        Assert.Equal(1, until.GetProperty("total").GetInt32());
        Assert.Equal(NumberOf(early), ItemsOf(until)[0].GetProperty("journalNumber").GetString());
        Assert.Equal(10000000m, DecimalOf(until, "closingBalance"));

        // startDate eksplisit → hanya transaksi dalam rentang; saldo awal = mutasi sebelum startDate.
        var ranged = await GetAsync(LedgerPath("/transactions", _kasId) + "?startDate=2026-01-20&endDate=2026-01-31");
        Assert.Equal(1, ranged.GetProperty("total").GetInt32());
        Assert.Equal(10000000m, DecimalOf(ranged, "openingBalance"));
        Assert.Equal(5000000m, DecimalOf(ranged, "totalDebit"));
        Assert.Equal(15000000m, DecimalOf(ranged, "closingBalance"));

        // fiscalPeriodId mengisi kedua sisi rentang (transaksi di dalam periode).
        var period = await GetAsync(LedgerPath("/transactions", _kasId) + $"?fiscalPeriodId={_openPeriodId}");
        Assert.Equal(2, period.GetProperty("total").GetInt32());
        Assert.Equal("2026-01-01", period.GetProperty("period").GetProperty("startDate").GetString());
        Assert.Equal("2026-01-31", period.GetProperty("period").GetProperty("endDate").GetString());
        Assert.Equal("Januari 2026", period.GetProperty("period").GetProperty("fiscalPeriodName").GetString());
        Assert.Equal(15000000m, DecimalOf(period, "closingBalance"));

        // Tanggal eksplisit menang atas sisi periode yang kosong.
        var explicitStart = await GetAsync(LedgerPath("/transactions", _kasId) +
            $"?startDate=2026-01-20&fiscalPeriodId={_openPeriodId}");
        Assert.Equal(1, explicitStart.GetProperty("total").GetInt32());
        Assert.Equal("2026-01-20", explicitStart.GetProperty("period").GetProperty("startDate").GetString());
        Assert.Equal("2026-01-31", explicitStart.GetProperty("period").GetProperty("endDate").GetString());
        Assert.Equal(10000000m, DecimalOf(explicitStart, "openingBalance"));
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Gl_draft_is_excluded_and_posted_is_included()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var draft = await CreateDraftAsync(new
        {
            journalDate = DefaultDate,
            description = "Draft belum diposting",
            referenceNumber = (string?)null,
            fiscalPeriodId = _openPeriodId,
            lines = new object[]
            {
                DebitLine(_kasId, 3000000m),
                CreditLine(_modalId, 3000000m),
            }
        });
        Assert.Equal("Draft", StatusOf(draft));

        var draftPage = await GetAsync(LedgerPath("/transactions", _kasId));
        Assert.Equal(0, draftPage.GetProperty("total").GetInt32());
        Assert.Empty(ItemsOf(draftPage));
        Assert.Equal(0m, DecimalOf(draftPage, "closingBalance"));

        var posted = await PostDraftAsync(draft);
        Assert.Equal("Posted", StatusOf(posted));

        var postedPage = await GetAsync(LedgerPath("/transactions", _kasId));
        Assert.Equal(1, postedPage.GetProperty("total").GetInt32());
        var items = ItemsOf(postedPage);
        Assert.Equal("Posted", items[0].GetProperty("status").GetString());
        Assert.Equal(3000000m, DecimalOf(items[0], "runningBalance"));
        Assert.Equal(3000000m, DecimalOf(postedPage, "closingBalance"));
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Gl_reversal_original_and_reversal_rows_both_included_net_zero()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var original = await PostKasModalAsync(10000000m);
        var reversalResponse = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(original)}/reverse",
            new { journalDate = ReversalDate }, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Created, reversalResponse.StatusCode);
        var reversal = await ReadDataAsync(reversalResponse);

        var page = await GetAsync(LedgerPath("/transactions", _kasId));
        var items = ItemsOf(page);
        Assert.Equal(2, items.Count);
        // Jurnal original (Reversed) dan jurnal pembaliknya keduanya masuk laporan.
        Assert.Equal(NumberOf(original), items[0].GetProperty("journalNumber").GetString());
        Assert.Equal("Reversed", items[0].GetProperty("status").GetString());
        Assert.Equal(10000000m, DecimalOf(items[0], "debit"));
        Assert.Equal(10000000m, DecimalOf(items[0], "runningBalance"));
        Assert.Equal(NumberOf(reversal), items[1].GetProperty("journalNumber").GetString());
        Assert.Equal("Posted", items[1].GetProperty("status").GetString());
        Assert.Equal(ReversalDate.ToString("yyyy-MM-dd"), items[1].GetProperty("journalDate").GetString());
        Assert.Equal(10000000m, DecimalOf(items[1], "credit"));
        Assert.Equal(0m, DecimalOf(items[1], "runningBalance"));

        // Kedua sisi dihitung → total seimbang dan saldo akhir bersih nol (tanpa logika khusus).
        Assert.Equal(10000000m, DecimalOf(page, "totalDebit"));
        Assert.Equal(10000000m, DecimalOf(page, "totalCredit"));
        Assert.Equal(0m, DecimalOf(page, "closingBalance"));
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Gl_empty_account_ledger_returns_zero_balances()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        await PostKasModalAsync(10000000m);

        var page = await GetAsync(LedgerPath("/transactions", _bankId));
        Assert.Equal(0, page.GetProperty("total").GetInt32());
        Assert.Empty(ItemsOf(page));
        Assert.Equal(0m, DecimalOf(page, "openingBalance"));
        Assert.Equal(0m, DecimalOf(page, "totalDebit"));
        Assert.Equal(0m, DecimalOf(page, "totalCredit"));
        Assert.Equal(0m, DecimalOf(page, "closingBalance"));
        Assert.Equal("1002", page.GetProperty("account").GetProperty("accountCode").GetString());
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Gl_accounts_list_returns_balances_and_global_totals()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        await PostKasModalAsync(10000000m, EarlyDate);
        await PostKasModalAsync(5000000m, LateDate);

        var page = await GetAsync("/api/v1/general-ledger/accounts");
        var items = ItemsOf(page);
        Assert.Equal(7, page.GetProperty("total").GetInt32());
        var kas = FindByCode(items, "1001");
        Assert.Equal(0m, DecimalOf(kas, "openingBalance"));
        Assert.Equal(15000000m, DecimalOf(kas, "totalDebit"));
        Assert.Equal(0m, DecimalOf(kas, "totalCredit"));
        Assert.Equal(15000000m, DecimalOf(kas, "closingBalance"));
        Assert.Equal(2, kas.GetProperty("transactionCount").GetInt32());
        var modal = FindByCode(items, "3001");
        Assert.Equal(15000000m, DecimalOf(modal, "closingBalance"));
        Assert.Equal("Credit", modal.GetProperty("normalBalance").GetString());
        // Total integritas seluruh akun pada rentang: debit == kredit → difference 0.
        Assert.Equal(15000000m, DecimalOf(page, "totalDebit"));
        Assert.Equal(15000000m, DecimalOf(page, "totalCredit"));
        Assert.Equal(0m, DecimalOf(page, "difference"));
        Assert.Equal(JsonValueKind.Null, page.GetProperty("period").GetProperty("fiscalPeriodName").ValueKind);
        Assert.Equal("Semua tanggal", page.GetProperty("period").GetProperty("label").GetString());

        // Sort default: kode akun menaik (header1000 muncul paling awal).
        Assert.Equal("1000", items[0].GetProperty("accountCode").GetString());

        var searched = await GetAsync("/api/v1/general-ledger/accounts?search=kas");
        var searchItems = ItemsOf(searched);
        Assert.Single(searchItems);
        Assert.Equal("1001", searchItems[0].GetProperty("accountCode").GetString());
        // Total tetap global (bukan hanya hasil pencarian) agar cek integritas tetap valid.
        Assert.Equal(15000000m, DecimalOf(searched, "totalDebit"));

        var account = await GetAsync(LedgerPath("", _kasId));
        Assert.Equal("1001", account.GetProperty("accountCode").GetString());
        Assert.Equal("Kas", account.GetProperty("accountName").GetString());
        Assert.False(account.GetProperty("isHeader").GetBoolean());
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Gl_transaction_filters_search_journal_and_reference()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var first = await PostJournalAsync(DefaultDate,
            [DebitLine(_kasId, 2000000m, "Kas keluar"), CreditLine(_pendapatanId, 2000000m, "Jasa diterima")],
            "Pembelian perlengkapan kantor", "REF-A");
        var second = await PostKasModalAsync(1000000m, LateDate, "Jurnal lain", "REF-B");

        var byReference = await GetAsync(LedgerPath("/transactions", _kasId) + "?referenceNumber=REF-A");
        Assert.Equal(1, byReference.GetProperty("total").GetInt32());
        Assert.Equal(NumberOf(first), ItemsOf(byReference)[0].GetProperty("journalNumber").GetString());

        var byNumber = await GetAsync(LedgerPath("/transactions", _kasId) + $"?journalNumber={NumberOf(first)}");
        Assert.Equal(1, byNumber.GetProperty("total").GetInt32());

        var byDescription = await GetAsync(LedgerPath("/transactions", _kasId) + "?search=perlengkapan");
        Assert.Equal(1, byDescription.GetProperty("total").GetInt32());

        var byLineDescription = await GetAsync(LedgerPath("/transactions", _kasId) + "?search=Kas keluar");
        Assert.Equal(1, byLineDescription.GetProperty("total").GetInt32());

        var byJournalNumberSearch = await GetAsync(LedgerPath("/transactions", _kasId) + "?search=JV-2026");
        Assert.Equal(2, byJournalNumberSearch.GetProperty("total").GetInt32());

        var noMatch = await GetAsync(LedgerPath("/transactions", _kasId) + "?search=tidak-ada");
        Assert.Equal(0, noMatch.GetProperty("total").GetInt32());
        Assert.Empty(ItemsOf(noMatch));

        // Filter tidak mengubah saldo awal: baris tunggal tetap memakai saldo awal + mutasinya.
        var single = ItemsOf(byReference)[0];
        Assert.Equal(2000000m, DecimalOf(single, "runningBalance"));
        _ = second;
    }

    // ---------- 12.2 Trial Balance ----------

    [Fact]
    [Trait("Phase", "4")]
    public async Task Tb_rows_group_by_account_with_balanced_totals()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        await PostKasModalAsync(10000000m, EarlyDate);
        await PostKasModalAsync(5000000m, LateDate);

        var page = await GetAsync("/api/v1/trial-balance");
        var items = ItemsOf(page);
        Assert.Equal(2, items.Count);
        var kas = FindByCode(items, "1001");
        Assert.Equal(15000000m, DecimalOf(kas, "debitBalance"));
        Assert.Equal(0m, DecimalOf(kas, "creditBalance"));
        Assert.Equal(15000000m, DecimalOf(kas, "signedBalance"));
        Assert.Equal("Debit", kas.GetProperty("normalBalance").GetString());
        var modal = FindByCode(items, "3001");
        Assert.Equal(0m, DecimalOf(modal, "debitBalance"));
        Assert.Equal(15000000m, DecimalOf(modal, "creditBalance"));

        Assert.Equal(15000000m, DecimalOf(page, "totalDebit"));
        Assert.Equal(15000000m, DecimalOf(page, "totalCredit"));
        Assert.Equal(0m, DecimalOf(page, "difference"));
        Assert.True(page.GetProperty("isBalanced").GetBoolean());
        Assert.Equal(2, page.GetProperty("accountCount").GetInt32());
        Assert.Equal(2, page.GetProperty("zeroBalanceCount").GetInt32());

        // Ringkasan sama persis dengan baris (shared calculation).
        var summary = await GetAsync("/api/v1/trial-balance/summary");
        Assert.Equal(15000000m, DecimalOf(summary, "totalDebit"));
        Assert.Equal(15000000m, DecimalOf(summary, "totalCredit"));
        Assert.Equal(0m, DecimalOf(summary, "difference"));
        Assert.True(summary.GetProperty("isBalanced").GetBoolean());
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Tb_abnormal_balance_moves_to_opposite_column_not_hidden()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        await PostJournalAsync(DefaultDate, [CreditLine(_kasId, 4000000m), DebitLine(_modalId, 4000000m)],
            "Pengeluaran kas ke modal");

        var page = await GetAsync("/api/v1/trial-balance");
        var items = ItemsOf(page);
        var kas = FindByCode(items, "1001");
        // Kas (normal Debit) bersaldo abnormal → tampil di kolom Kredit, tidak disembunyikan.
        Assert.Equal(-4000000m, DecimalOf(kas, "signedBalance"));
        Assert.Equal(0m, DecimalOf(kas, "debitBalance"));
        Assert.Equal(4000000m, DecimalOf(kas, "creditBalance"));
        // Modal (normal Credit) bersaldo abnormal → tampil di kolom Debit.
        var modal = FindByCode(items, "3001");
        Assert.Equal(-4000000m, DecimalOf(modal, "signedBalance"));
        Assert.Equal(4000000m, DecimalOf(modal, "debitBalance"));
        Assert.Equal(0m, DecimalOf(modal, "creditBalance"));
        // Total kolom tetap seimbang karena kedua saldo abnormal dipindahkan utuh.
        Assert.Equal(4000000m, DecimalOf(page, "totalDebit"));
        Assert.Equal(4000000m, DecimalOf(page, "totalCredit"));
        Assert.True(page.GetProperty("isBalanced").GetBoolean());
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Tb_excludes_draft_and_nets_reversal_to_zero()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        await CreateDraftAsync(new
        {
            journalDate = DefaultDate,
            description = "Draft tidak boleh masuk TB",
            referenceNumber = (string?)null,
            fiscalPeriodId = _openPeriodId,
            lines = new object[] { DebitLine(_kasId, 9000000m), CreditLine(_modalId, 9000000m) }
        });

        var withDraft = await GetAsync("/api/v1/trial-balance");
        Assert.Empty(ItemsOf(withDraft));
        Assert.Equal(0m, DecimalOf(withDraft, "totalDebit"));

        var original = await PostKasModalAsync(10000000m);
        var posted = await GetAsync("/api/v1/trial-balance");
        var postedItems = ItemsOf(posted);
        Assert.Equal(10000000m, DecimalOf(FindByCode(postedItems, "1001"), "debitBalance"));
        Assert.Equal(10000000m, DecimalOf(FindByCode(postedItems, "3001"), "creditBalance"));

        var reversalResponse = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(original)}/reverse",
            new { journalDate = ReversalDate }, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Created, reversalResponse.StatusCode);

        // Original + reversal keduanya dihitung → bersih nol; includeZero menampilkannya sebagai 0.
        var afterReversal = await GetAsync("/api/v1/trial-balance");
        Assert.Empty(ItemsOf(afterReversal));
        Assert.Equal(0m, DecimalOf(afterReversal, "totalDebit"));
        Assert.Equal(0m, DecimalOf(afterReversal, "totalCredit"));
        // Tanpa includeZero tidak ada baris (semua saldo nol) — semua akun terhitung nol.
        Assert.Equal(0, afterReversal.GetProperty("accountCount").GetInt32());
        Assert.Equal(4, afterReversal.GetProperty("zeroBalanceCount").GetInt32());

        var withZero = await GetAsync("/api/v1/trial-balance?includeZeroBalance=true");
        var zeroItems = ItemsOf(withZero);
        Assert.Equal(4, zeroItems.Count);
        Assert.Equal(0m, DecimalOf(FindByCode(zeroItems, "1001"), "debitBalance"));
        Assert.Equal(0m, DecimalOf(FindByCode(zeroItems, "3001"), "creditBalance"));
        Assert.Equal(4, withZero.GetProperty("accountCount").GetInt32());
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Tb_date_and_period_filters_change_report_balance()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        await PostKasModalAsync(10000000m, EarlyDate);
        await PostKasModalAsync(5000000m, LateDate);

        // endDate / asOfDate → saldo kumulatif hingga tanggal laporan (§6.2).
        var until = await GetAsync("/api/v1/trial-balance?endDate=2026-01-15");
        Assert.Equal(10000000m, DecimalOf(FindByCode(ItemsOf(until), "1001"), "debitBalance"));
        var asOf = await GetAsync("/api/v1/trial-balance?asOfDate=2026-01-15");
        Assert.Equal(10000000m, DecimalOf(FindByCode(ItemsOf(asOf), "1001"), "debitBalance"));

        // endDate menang atas asOfDate bila keduanya diisi.
        var both = await GetAsync("/api/v1/trial-balance?endDate=2026-01-31&asOfDate=2026-01-15");
        Assert.Equal(15000000m, DecimalOf(FindByCode(ItemsOf(both), "1001"), "debitBalance"));

        // fiscalPeriodId mengisi tanggal akhir laporan tanpa memotong saldo sebelum periode.
        var period = await GetAsync($"/api/v1/trial-balance?fiscalPeriodId={_openPeriodId}");
        Assert.Equal(15000000m, DecimalOf(FindByCode(ItemsOf(period), "1001"), "debitBalance"));
        Assert.Equal("2026-01-31", period.GetProperty("period").GetProperty("endDate").GetString());
        // TB: fiscalPeriodId hanya mengisi tanggal akhir laporan (startDate tetap null → kumulatif).
        Assert.Equal(JsonValueKind.Null, period.GetProperty("period").GetProperty("startDate").ValueKind);
        Assert.Equal("Januari 2026", period.GetProperty("period").GetProperty("fiscalPeriodName").GetString());
        Assert.Equal("Hingga 2026-01-31", period.GetProperty("period").GetProperty("label").GetString());

        // startDate eksplisit → saldo mutasi dalam rentang (identitas: TB = GL akhir − GL awal).
        var ranged = await GetAsync("/api/v1/trial-balance?startDate=2026-01-20&endDate=2026-01-31");
        Assert.Equal(5000000m, DecimalOf(FindByCode(ItemsOf(ranged), "1001"), "debitBalance"));
        Assert.Equal(5000000m, DecimalOf(ranged, "totalDebit"));
        Assert.Equal(5000000m, DecimalOf(ranged, "totalCredit"));
        Assert.True(ranged.GetProperty("isBalanced").GetBoolean());
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Tb_zero_balance_inclusion_and_account_type_filter()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        await PostKasModalAsync(10000000m);

        var defaultPage = await GetAsync("/api/v1/trial-balance");
        var defaultItems = ItemsOf(defaultPage);
        Assert.Equal(2, defaultItems.Count);
        Assert.Equal(2, defaultPage.GetProperty("accountCount").GetInt32());
        Assert.Equal(2, defaultPage.GetProperty("zeroBalanceCount").GetInt32());

        var withZero = await GetAsync("/api/v1/trial-balance?includeZeroBalance=true");
        var zeroItems = ItemsOf(withZero);
        Assert.Equal(4, zeroItems.Count);
        Assert.Equal(4, withZero.GetProperty("accountCount").GetInt32());
        Assert.Equal(2, withZero.GetProperty("zeroBalanceCount").GetInt32());
        Assert.Equal(0m, DecimalOf(FindByCode(zeroItems, "1002"), "debitBalance"));
        Assert.Equal(0m, DecimalOf(FindByCode(zeroItems, "4001"), "creditBalance"));

        var assets = await GetAsync("/api/v1/trial-balance?accountType=Asset");
        var assetItems = ItemsOf(assets);
        Assert.Single(assetItems);
        Assert.Equal("1001", assetItems[0].GetProperty("accountCode").GetString());
        Assert.Equal(1, assets.GetProperty("accountCount").GetInt32());
        Assert.Equal(1, assets.GetProperty("zeroBalanceCount").GetInt32());

        var revenue = await GetAsync("/api/v1/trial-balance?accountType=Revenue&includeZeroBalance=true");
        var revenueItems = ItemsOf(revenue);
        Assert.Single(revenueItems);
        Assert.Equal("4001", revenueItems[0].GetProperty("accountCode").GetString());
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Tb_unbalanced_data_shows_difference_without_auto_balance()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);

        // Sengaja menyisipkan data rusak: total jurnal seimbang (memenuhi CHECK) tetapi jumlah
        // barisnya tidak seimbang (debit 1500 vs kredit 1000) — skenario §6.4.
        var corruptId = Guid.NewGuid();
        await using (var scope = _factory!.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            var now = DateTimeOffset.UtcNow;
            db.JournalEntries.Add(new JournalEntry
            {
                Id = corruptId,
                JournalNumber = "JV-2026-999999",
                JournalDate = new DateOnly(2026, 1, 16),
                Description = "Data rusak untuk uji integritas",
                Status = JournalStatus.Posted,
                TotalDebit = 1000m,
                TotalCredit = 1000m,
                FiscalPeriodId = _openPeriodId,
                PostedAt = now,
                CreatedAt = now,
                UpdatedAt = now,
                Lines = new List<JournalLine>
                {
                    new() { Id = Guid.NewGuid(), AccountId = _kasId, Debit = 1500m, Credit = 0m, LineNumber = 1, CreatedAt = now, UpdatedAt = now },
                    new() { Id = Guid.NewGuid(), AccountId = _modalId, Debit = 0m, Credit = 1000m, LineNumber = 2, CreatedAt = now, UpdatedAt = now },
                }
            });
            await db.SaveChangesAsync();
        }

        var page = await GetAsync("/api/v1/trial-balance");
        Assert.Equal(1500m, DecimalOf(page, "totalDebit"));
        Assert.Equal(1000m, DecimalOf(page, "totalCredit"));
        Assert.Equal(500m, DecimalOf(page, "difference"));
        Assert.False(page.GetProperty("isBalanced").GetBoolean());
        var items = ItemsOf(page);
        Assert.Equal(1500m, DecimalOf(FindByCode(items, "1001"), "debitBalance"));
        Assert.Equal(1000m, DecimalOf(FindByCode(items, "3001"), "creditBalance"));

        var summary = await GetAsync("/api/v1/trial-balance/summary");
        Assert.Equal(500m, DecimalOf(summary, "difference"));
        Assert.False(summary.GetProperty("isBalanced").GetBoolean());

        // Tidak ada penyeimbangan otomatis: tidak ada jurnal baru, data rusak tetap utuh.
        await using (var scope = _factory!.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            Assert.Equal(1, await db.JournalEntries.CountAsync());
            Assert.Equal(2, await db.JournalLines.CountAsync());
            var corrupt = await db.JournalEntries.AsNoTracking().SingleAsync(x => x.Id == corruptId);
            Assert.Equal(1000m, corrupt.TotalDebit);
            Assert.Equal(1000m, corrupt.TotalCredit);
            Assert.Equal(0, await db.JournalEntries.CountAsync(x => x.Status == JournalStatus.Draft));
        }
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Tb_preserves_decimal_precision()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        await PostJournalAsync(DefaultDate,
            [DebitLine(_kasId, 1234.56m), CreditLine(_modalId, 1234.56m)], "Pembelian desimal");

        var page = await GetAsync("/api/v1/trial-balance");
        var kas = FindByCode(ItemsOf(page), "1001");
        Assert.Equal(1234.56m, DecimalOf(kas, "debitBalance"));
        Assert.Equal(1234.56m, DecimalOf(kas, "signedBalance"));
        Assert.Equal(1234.56m, DecimalOf(page, "totalDebit"));
        Assert.Equal(1234.56m, DecimalOf(page, "totalCredit"));

        var summary = await GetAsync(LedgerPath("/summary", _kasId));
        Assert.Equal(1234.56m, DecimalOf(summary, "closingBalance"));
    }

    // ---------- 12.3 integrasi API ----------

    [Fact]
    [Trait("Phase", "4")]
    public async Task Report_endpoints_require_authentication()
    {
        if (_client is null) return;
        // Klien masih anonim (belum ada login pada test ini).
        foreach (var template in ReportPaths)
        {
            var path = template.Contains("{0}") ? string.Format(template, _kasId) : template;
            var response = await _client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        var accountPath = LedgerPath("", Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync(accountPath)).StatusCode);
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task All_roles_can_read_reports()
    {
        if (_client is null) return;
        foreach (var email in new[] { _viewerEmail, _accountantEmail, _adminEmail })
        {
            await LoginAsAsync(email);
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/general-ledger/accounts")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/trial-balance")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/trial-balance/summary")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync(LedgerPath("/transactions", _kasId))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync(LedgerPath("/transactions/export", _kasId))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/trial-balance/export")).StatusCode);
        }
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Invalid_filters_return_validation_errors()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);

        var startAfterEnd = await _client.GetAsync(LedgerPath("/transactions", _kasId) + "?startDate=2026-02-01&endDate=2026-01-01");
        Assert.Equal(HttpStatusCode.BadRequest, startAfterEnd.StatusCode);
        var startAfterEndJson = await ReadRootAsync(startAfterEnd);
        Assert.False(startAfterEndJson.GetProperty("success").GetBoolean());
        Assert.Contains("Tanggal awal", startAfterEndJson.GetProperty("message").GetString());

        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.GetAsync("/api/v1/trial-balance?startDate=2026-02-01&endDate=2026-01-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.GetAsync("/api/v1/trial-balance/export?startDate=2026-02-01&endDate=2026-01-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.GetAsync("/api/v1/general-ledger/accounts?startDate=2026-02-01&endDate=2026-01-01")).StatusCode);

        var unknownPeriod = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.GetAsync($"/api/v1/trial-balance?fiscalPeriodId={unknownPeriod}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.GetAsync(LedgerPath("/summary", _kasId) + $"?fiscalPeriodId={unknownPeriod}")).StatusCode);

        // startDate setelah akhir periode yang dipilih juga ditolak.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.GetAsync($"/api/v1/trial-balance?startDate=2026-03-01&fiscalPeriodId={_openPeriodId}")).StatusCode);

        var unknownAccount = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(LedgerPath("/transactions", unknownAccount))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(LedgerPath("/summary", unknownAccount))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(LedgerPath("", unknownAccount))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(LedgerPath("/transactions/export", unknownAccount))).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.GetAsync("/api/v1/trial-balance?accountType=NotAnAccountType")).StatusCode);
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Report_endpoints_are_read_only_and_drill_down_refs_resolve()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var original = await PostKasModalAsync(10000000m);
        var reversalResponse = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(original)}/reverse",
            new { journalDate = ReversalDate }, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Created, reversalResponse.StatusCode);

        async Task<(int Entries, int Lines, int Audits, List<JournalStatus> Statuses)> SnapshotAsync()
        {
            await using var scope = _factory!.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            return (await db.JournalEntries.CountAsync(), await db.JournalLines.CountAsync(),
                await db.AuditLogs.CountAsync(),
                await db.JournalEntries.AsNoTracking().Select(x => x.Status).OrderBy(x => x).ToListAsync());
        }

        var before = await SnapshotAsync();

        static void AssertSnapshotUnchanged(
            (int Entries, int Lines, int Audits, List<JournalStatus> Statuses) expected,
            (int Entries, int Lines, int Audits, List<JournalStatus> Statuses) actual)
        {
            Assert.Equal(expected.Entries, actual.Entries);
            Assert.Equal(expected.Lines, actual.Lines);
            Assert.Equal(expected.Audits, actual.Audits);
            Assert.Equal(expected.Statuses, actual.Statuses);
        }
        foreach (var template in ReportPaths)
        {
            var path = template.Contains("{0}") ? string.Format(template, _kasId) : template;
            var response = await _client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        AssertSnapshotUnchanged(before, await SnapshotAsync());

        // Endpoint laporan hanya GET: metode lain ditolak.
        Assert.Equal(HttpStatusCode.MethodNotAllowed,
            (await SendWithCsrfAsync("/api/v1/trial-balance", new { }, HttpMethod.Post)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed,
            (await SendWithCsrfAsync("/api/v1/general-ledger/accounts", null, HttpMethod.Delete)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed,
            (await SendWithCsrfAsync("/api/v1/trial-balance/summary", new { }, HttpMethod.Put)).StatusCode);
        AssertSnapshotUnchanged(before, await SnapshotAsync());

        // Drill-down: journalId pada mutasi mengarah ke jurnal asli.
        var transactions = await GetAsync(LedgerPath("/transactions", _kasId));
        var items = ItemsOf(transactions);
        Assert.Equal(2, items.Count);
        var journalId = Guid.Parse(items[0].GetProperty("journalId").GetString()!);
        var journal = await GetAsync($"/api/v1/journals/{journalId}");
        Assert.Equal(items[0].GetProperty("journalNumber").GetString(), journal.GetProperty("journalNumber").GetString());
        Assert.Equal("Reversed", journal.GetProperty("status").GetString());
        Assert.NotEqual(journalId, Guid.Parse(items[1].GetProperty("journalId").GetString()!));

        // Drill-down: accountId pada baris TB mengarah ke akun yang sama.
        // (Semua saldo nol setelah reversal → sertakan akun tanpa saldo agar barisnya ada.)
        var trial = await GetAsync("/api/v1/trial-balance?includeZeroBalance=true");
        var kasRow = FindByCode(ItemsOf(trial), "1001");
        var accountId = Guid.Parse(kasRow.GetProperty("accountId").GetString()!);
        Assert.Equal(_kasId, accountId);
        var account = await GetAsync(LedgerPath("", accountId));
        Assert.Equal("1001", account.GetProperty("accountCode").GetString());
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Csv_exports_contain_filtered_data_with_utf8_bom()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var first = await PostKasModalAsync(10000000m, EarlyDate, "Jurnal awal", "REF-A");
        await PostKasModalAsync(5000000m, LateDate, "Jurnal akhir", "REF-B");

        // Export juga wajib autentikasi (klien tidak boleh beralih ke anonim di sini — pakai akun terpisah).
        await using (var anonymousFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Development");
            web.ConfigureTestServices(services =>
            {
                services.AddDbContext<FinoraDbContext>(options => options.UseNpgsql(_connection));
            });
        }))
        {
            using var anonymous = anonymousFactory.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/trial-balance/export")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await anonymous.GetAsync(LedgerPath("/transactions/export", _kasId))).StatusCode);
        }

        var trialResponse = await _client.GetAsync("/api/v1/trial-balance/export?endDate=2026-01-15");
        Assert.Equal(HttpStatusCode.OK, trialResponse.StatusCode);
        Assert.Equal("text/csv", trialResponse.Content.Headers.ContentType?.MediaType);
        var trialBytes = await trialResponse.Content.ReadAsByteArrayAsync();
        Assert.Equal(0xEF, trialBytes[0]);
        Assert.Equal(0xBB, trialBytes[1]);
        Assert.Equal(0xBF, trialBytes[2]);
        var trialCsv = System.Text.Encoding.UTF8.GetString(trialBytes);
        Assert.Contains("Kode Akun,Nama Akun,Tipe Akun,Saldo Normal,Debit,Kredit", trialCsv);
        Assert.Contains("1001,Kas,Asset,Debit,10000000,0", trialCsv);
        Assert.Contains("TOTAL", trialCsv);
        Assert.Contains("Seimbang", trialCsv);
        Assert.DoesNotContain("5000000", trialCsv);
        Assert.Contains("trial-balance", trialResponse.Content.Headers.ContentDisposition?.FileName ?? "");

        var ledgerResponse = await _client.GetAsync(LedgerPath("/transactions/export", _kasId) + "?endDate=2026-01-15");
        Assert.Equal(HttpStatusCode.OK, ledgerResponse.StatusCode);
        var ledgerBytes = await ledgerResponse.Content.ReadAsByteArrayAsync();
        Assert.Equal(0xEF, ledgerBytes[0]);
        var ledgerCsv = System.Text.Encoding.UTF8.GetString(ledgerBytes);
        Assert.Contains("Saldo Awal", ledgerCsv);
        Assert.Contains("Saldo Akhir", ledgerCsv);
        Assert.Contains(NumberOf(first), ledgerCsv);
        Assert.Contains("REF-A", ledgerCsv);
        Assert.DoesNotContain("REF-B", ledgerCsv);
        Assert.Contains("general-ledger_1001", ledgerResponse.Content.Headers.ContentDisposition?.FileName ?? "");

        // Tanpa filter → kedua jurnal ikut terexport.
        var fullCsv = System.Text.Encoding.UTF8.GetString(
            await (await _client.GetAsync(LedgerPath("/transactions/export", _kasId))).Content.ReadAsByteArrayAsync());
        Assert.Contains("REF-A", fullCsv);
        Assert.Contains("REF-B", fullCsv);
    }

    [Fact]
    [Trait("Phase", "4")]
    public async Task Pagination_and_page_size_are_clamped()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        await PostKasModalAsync(10000000m, EarlyDate);
        await PostKasModalAsync(5000000m, DefaultDate);
        await PostKasModalAsync(2500000m, LateDate);

        var oversized = await GetAsync(LedgerPath("/transactions", _kasId) + "?pageSize=500");
        Assert.Equal(100, oversized.GetProperty("pageSize").GetInt32());
        Assert.Equal(3, oversized.GetProperty("total").GetInt32());
        Assert.Equal(3, ItemsOf(oversized).Count);

        var zeroPage = await GetAsync(LedgerPath("/transactions", _kasId) + "?page=0&pageSize=2");
        Assert.Equal(1, zeroPage.GetProperty("page").GetInt32());
        Assert.Equal(2, ItemsOf(zeroPage).Count);

        var oversizedAccounts = await GetAsync("/api/v1/general-ledger/accounts?pageSize=500");
        Assert.Equal(100, oversizedAccounts.GetProperty("pageSize").GetInt32());
        Assert.Equal(7, oversizedAccounts.GetProperty("total").GetInt32());

        // page lebih besar dari data → kosong, total tetap.
        var beyond = await GetAsync(LedgerPath("/transactions", _kasId) + "?page=50");
        Assert.Empty(ItemsOf(beyond));
        Assert.Equal(3, beyond.GetProperty("total").GetInt32());
    }
}
