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
/// Phase 5 — Financial Statements: Laporan Posisi Keuangan (persamaan akuntansi + laba
/// periode berjalan), Laporan Laba Rugi (laba/rugi, reversal, rentang), CALK (info perusahaan,
/// rincian saldo, catatan naratif + audit), otorisasi, konsistensi dengan Trial Balance,
/// ekspor CSV, dan jaminan read-only (matriks §15).
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase5FinancialStatementsTests : IAsyncLifetime
{
    private const string Password = "Strong-pass-123!";
    private readonly string? _connection = Environment.GetEnvironmentVariable("FINORA_TEST_CONNECTION");
    private WebApplicationFactory<Program>? _factory;
    private HttpClient? _client;
    private HttpClient? _anon;
    private string _csrf = "";
    private string _adminEmail = "";
    private string _accountantEmail = "";
    private string _viewerEmail = "";
    private Guid _kasId;
    private Guid _piutangId;
    private Guid _asetTetapId;
    private Guid _utangId;
    private Guid _modalId;
    private Guid _pendapatanId;
    private Guid _bebanId;
    private Guid _openPeriodId;
    private Guid _februaryPeriodId;

    // Jurnal uji: J1 modal · J2 pendapatan · J3 beban · J4 pendapatan dibalik · J5 draft ·
    // J6 beban/utang (saldo abnormal Utang) · J8 pendapatan desimal (presisi).
    private static readonly DateOnly ModalDate = new(2026, 1, 10);
    private static readonly DateOnly RevenueDate = new(2026, 1, 15);
    private static readonly DateOnly ExpenseDate = new(2026, 1, 20);
    private static readonly DateOnly ReversalSourceDate = new(2026, 1, 21);
    private static readonly DateOnly DraftDate = new(2026, 1, 22);
    private static readonly DateOnly ExpensePayableDate = new(2026, 2, 10);
    private static readonly DateOnly AbnormalDate = new(2026, 2, 15);
    private static readonly DateOnly PrecisionDate = new(2026, 1, 5);
    private static readonly DateOnly MidMonth = new(2026, 1, 18);

    private static readonly string[] ReportPaths =
    [
        "/api/v1/financial-statements/financial-position",
        "/api/v1/financial-statements/financial-position/export",
        "/api/v1/financial-statements/income-statement",
        "/api/v1/financial-statements/income-statement/export",
        "/api/v1/financial-statements/notes",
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
        _anon = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        await db.Database.MigrateAsync();

        // Reset terisolasi (bukan database development): jurnal di-truncate (trigger proteksi
        // memblokir delete fisik jurnal non-Draft), catatan & master data dihapus langsung.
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
        await SeedJournalsAsync();
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        _anon?.Dispose();
        if (_factory is not null) await _factory.DisposeAsync();
    }

    private async Task SeedFixtureAsync(FinoraDbContext db)
    {
        var headerAsset = AddAccount("1000", "ASET", AccountType.Asset, null, true);
        var headerLancar = AddAccount("1100", "ASET LANCAR", AccountType.Asset, headerAsset, true);
        var headerTidakLancar = AddAccount("1200", "ASET TIDAK LANCAR", AccountType.Asset, headerAsset, true);
        var headerLiability = AddAccount("2000", "LIABILITAS", AccountType.Liability, null, true);
        var headerJangkaPendek = AddAccount("2100", "LIABILITAS JANGKA PENDEK", AccountType.Liability, headerLiability, true);
        var headerEquity = AddAccount("3000", "EKUITAS", AccountType.Equity, null, true);
        var headerRevenue = AddAccount("4000", "PENDAPATAN", AccountType.Revenue, null, true);
        var headerExpense = AddAccount("5000", "BEBAN", AccountType.Expense, null, true);

        var kas = AddAccount("1101", "Kas", AccountType.Asset, headerLancar, false);
        var piutang = AddAccount("1102", "Piutang Usaha", AccountType.Asset, headerLancar, false);
        var asetTetap = AddAccount("1201", "Aset Tetap", AccountType.Asset, headerTidakLancar, false);
        var utang = AddAccount("2101", "Utang Usaha", AccountType.Liability, headerJangkaPendek, false);
        var modal = AddAccount("3001", "Modal Pemilik", AccountType.Equity, headerEquity, false);
        AddAccount("3002", "Saldo Laba", AccountType.Equity, headerEquity, false);
        var pendapatan = AddAccount("4001", "Pendapatan Usaha", AccountType.Revenue, headerRevenue, false);
        var beban = AddAccount("5001", "Beban Gaji", AccountType.Expense, headerExpense, false);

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
            CompanyName = "PT Uji Financial Statements",
            BusinessType = "Jasa",
            Country = "Indonesia",
            CurrencyCode = "IDR",
            TimeZone = "Asia/Jakarta",
            FiscalYearStartMonth = 1
        });

        _kasId = kas;
        _piutangId = piutang;
        _asetTetapId = asetTetap;
        _utangId = utang;
        _modalId = modal;
        _pendapatanId = pendapatan;
        _bebanId = beban;
        _openPeriodId = january.Id;
        _februaryPeriodId = february.Id;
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

    /// <summary>
    /// Jurnal uji (semua Posted kecuali Draft): J1 modal 10jt · J2 pendapatan 5jt ·
    /// J3 beban 2jt · J4 pendapatan 1jt lalu DIBALIK (pasangan neto nol) · J5 draft 500rb
    /// (tidak pernah diposting) · J8 pendapatan desimal 1.234,56 (presisi) — semuanya Januari.
    /// Februari: J6 beban 2jt/utang 2jt · J7 utang dibayar 500rb · J9 piutang diterima 5.000
    /// melebihi saldo (1.234,56) sehingga piutang berakhir bersaldo abnormal negatif.
    /// </summary>
    private async Task SeedJournalsAsync()
    {
        _ = await PostJournalAsync(ModalDate, [Debit(_kasId, 10000000m), Credit(_modalId, 10000000m)], "Modal awal");
        _ = await PostJournalAsync(PrecisionDate, [Debit(_piutangId, 1234.56m), Credit(_pendapatanId, 1234.56m)], "Pendapatan desimal");
        _ = await PostJournalAsync(RevenueDate, [Debit(_kasId, 5000000m), Credit(_pendapatanId, 5000000m)], "Pendapatan usaha");
        _ = await PostJournalAsync(ExpenseDate, [Debit(_bebanId, 2000000m), Credit(_kasId, 2000000m)], "Beban gaji");
        var reversible = await PostJournalAsync(ReversalSourceDate, [Debit(_kasId, 1000000m), Credit(_pendapatanId, 1000000m)], "Pendapatan akan dibalik");
        var reversal = await ReverseJournalAsync(IdOf(reversible), new DateOnly(2026, 1, 22));
        Assert.Equal("Posted", StatusOf(reversal));
        _ = await CreateDraftAsync(new
        {
            journalDate = DraftDate, description = "Draft tidak boleh masuk laporan",
            fiscalPeriodId = _openPeriodId,
            lines = new object[] { Debit(_bebanId, 500000m), Credit(_kasId, 500000m) }
        });
        _ = await PostJournalAsync(ExpensePayableDate, [Debit(_bebanId, 2000000m), Credit(_utangId, 2000000m)],
            "Beban dengan utang", _februaryPeriodId);
        _ = await PostJournalAsync(AbnormalDate, [Debit(_utangId, 500000m), Credit(_kasId, 500000m)],
            "Utang dibayar sebagian", _februaryPeriodId);
        _ = await PostJournalAsync(AbnormalDate, [Credit(_piutangId, 5000m), Debit(_kasId, 5000m)],
            "Piutang diterima melebihi saldo", _februaryPeriodId);
    }

    // ---------- helpers ----------

    private static object Debit(Guid accountId, decimal amount, string? description = null) =>
        new { accountId, description, debit = amount, credit = 0m };

    private static object Credit(Guid accountId, decimal amount, string? description = null) =>
        new { accountId, description, debit = 0m, credit = amount };

    private async Task<JsonElement> PostJournalAsync(DateOnly date, object[] lines, string description,
        Guid? fiscalPeriodId = null)
    {
        var draft = await CreateDraftAsync(new
        {
            journalDate = date,
            description,
            fiscalPeriodId = fiscalPeriodId ?? _openPeriodId,
            lines
        });
        return await PostDraftAsync(draft);
    }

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

    private async Task<JsonElement> ReverseJournalAsync(Guid id, DateOnly journalDate)
    {
        // Reverse wajib menyertakan tanggal dalam periode Open; endpoint mengembalikan 201 + jurnal reversal (Posted).
        var response = await SendWithCsrfAsync($"/api/v1/journals/{id}/reverse",
            new { journalDate }, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadDataAsync(response);
    }

    private static Guid IdOf(JsonElement data) => Guid.Parse(data.GetProperty("id").GetString()!);
    private static string StatusOf(JsonElement data) => data.GetProperty("status").GetString()!;

    private static async Task<string> CreateUserWithRoleAsync(FinoraDbContext db, string roleName, string prefix)
    {
        var email = $"phase5-{prefix}-{Guid.NewGuid():N}@example.test";
        var id = Guid.NewGuid();
        var role = await db.Roles.SingleAsync(item => item.Name == roleName);
        var user = new AppUser
        {
            Id = id, UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email,
            NormalizedEmail = email.ToUpperInvariant(), EmailConfirmed = true, IsActive = true,
            FullName = $"Phase5 {prefix}", SecurityStamp = Guid.NewGuid().ToString()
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

    private static decimal DecimalOf(JsonElement item, string property) => item.GetProperty(property).GetDecimal();

    private static JsonElement FindSection(JsonElement data, string title) =>
        data.GetProperty("sections").EnumerateArray().First(s => s.GetProperty("title").GetString() == title);

    private static List<JsonElement> LinesOf(JsonElement section) =>
        section.GetProperty("groups").EnumerateArray()
            .SelectMany(g => g.GetProperty("lines").EnumerateArray()).ToList();

    private static JsonElement LineByCode(JsonElement section, string code) =>
        LinesOf(section).First(l => l.GetProperty("accountCode").GetString() == code);

    private static JsonElement LineByName(JsonElement section, string name) =>
        LinesOf(section).First(l => l.GetProperty("accountName").GetString() == name);

    // ---------- 15.1 Laporan Posisi Keuangan ----------

    [Fact]
    [Trait("Phase", "5")]
    public async Task Financial_position_totals_hold_the_accounting_equation()
    {
        if (_client is null) return;
        var data = await GetAsync("/api/v1/financial-statements/financial-position");

        // Aset 12.501.234,56 = Liabilitas 1.500.000 + Ekuitas 11.001.234,56 (modal 10jt + laba 1.001.234,56).
        Assert.Equal(12501234.56m, DecimalOf(data, "totalAsset"));
        Assert.Equal(1500000m, DecimalOf(data, "totalLiability"));
        Assert.Equal(11001234.56m, DecimalOf(data, "totalEquity"));
        Assert.Equal(1001234.56m, DecimalOf(data, "currentPeriodProfit"));
        Assert.Equal(0m, DecimalOf(data, "difference"));
        Assert.True(data.GetProperty("isBalanced").GetBoolean());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("asOfDate").ValueKind);
        Assert.Equal("Semua tanggal", data.GetProperty("label").GetString());

        var titles = data.GetProperty("sections").EnumerateArray()
            .Select(s => s.GetProperty("title").GetString()).ToList();
        Assert.Equal(new[] { "ASET", "LIABILITAS", "EKUITAS" }, titles);
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Financial_position_groups_accounts_by_coa_hierarchy()
    {
        if (_client is null) return;
        var data = await GetAsync("/api/v1/financial-statements/financial-position");

        var asset = FindSection(data, "ASET");
        var lancar = asset.GetProperty("groups").EnumerateArray()
            .First(g => g.GetProperty("title").GetString() == "ASET LANCAR");
        Assert.Equal(12501234.56m, DecimalOf(lancar, "total"));
        var kas = lancar.GetProperty("lines").EnumerateArray()
            .First(l => l.GetProperty("accountCode").GetString() == "1101");
        Assert.Equal(12505000m, DecimalOf(kas, "amount"));
        Assert.NotNull(kas.GetProperty("accountId").GetString());
        // Piutang berakhir bersaldo abnormal negatif tetap tampil pada bagian aset.
        var piutang = lancar.GetProperty("lines").EnumerateArray()
            .First(l => l.GetProperty("accountCode").GetString() == "1102");
        Assert.Equal(-3765.44m, DecimalOf(piutang, "amount"));

        var tidakLancar = asset.GetProperty("groups").EnumerateArray()
            .First(g => g.GetProperty("title").GetString() == "ASET TIDAK LANCAR");
        Assert.Equal(0m, DecimalOf(tidakLancar, "total"));

        var liability = FindSection(data, "LIABILITAS");
        var jangkaPendek = liability.GetProperty("groups").EnumerateArray()
            .First(g => g.GetProperty("title").GetString() == "LIABILITAS JANGKA PENDEK");
        Assert.Equal(1500000m, DecimalOf(jangkaPendek, "total"));

        // Ekuitas: baris langsung tanpa subjudul + baris turunan laba tanpa accountId (tanpa drill-down).
        var equity = FindSection(data, "EKUITAS");
        Assert.Equal(11001234.56m, DecimalOf(equity, "total"));
        var modal = LineByCode(equity, "3001");
        Assert.Equal(10000000m, DecimalOf(modal, "amount"));
        var profitLine = LineByName(equity, "Laba/Rugi Periode Berjalan");
        Assert.Equal(1001234.56m, DecimalOf(profitLine, "amount"));
        Assert.Equal(JsonValueKind.Null, profitLine.GetProperty("accountId").ValueKind);
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Financial_position_as_of_date_filters_later_journals()
    {
        if (_client is null) return;
        var data = await GetAsync("/api/v1/financial-statements/financial-position?asOfDate=2026-01-18");

        // Hanya J8 (05/01), J1 (10/01), J2 (15/01) yang sudah tercatat hingga 18/01.
        Assert.Equal(15001234.56m, DecimalOf(data, "totalAsset"));
        Assert.Equal(0m, DecimalOf(data, "totalLiability"));
        Assert.Equal(15001234.56m, DecimalOf(data, "totalEquity"));
        Assert.Equal(5001234.56m, DecimalOf(data, "currentPeriodProfit"));
        Assert.Equal(0m, DecimalOf(data, "difference"));
        Assert.Equal("2026-01-18", data.GetProperty("asOfDate").GetString());
        Assert.Equal("Hingga 2026-01-18", data.GetProperty("label").GetString());
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Financial_position_fiscal_period_fills_report_date()
    {
        if (_client is null) return;
        var data = await GetAsync($"/api/v1/financial-statements/financial-position?fiscalPeriodId={_openPeriodId}");

        // Periode mengisi tanggal laporan = akhir periode (kumulatif hingga 31/01).
        Assert.Equal("2026-01-31", data.GetProperty("asOfDate").GetString());
        Assert.Equal("Januari 2026", data.GetProperty("fiscalPeriodName").GetString());
        Assert.Equal("Hingga 2026-01-31", data.GetProperty("label").GetString());
        Assert.Equal(13001234.56m, DecimalOf(data, "totalAsset"));
        Assert.Equal(0m, DecimalOf(data, "totalLiability"));
        Assert.Equal(13001234.56m, DecimalOf(data, "totalEquity"));
        Assert.Equal(3001234.56m, DecimalOf(data, "currentPeriodProfit"));

        // Tanggal eksplisit menang atas periode.
        var explicitDate = await GetAsync(
            $"/api/v1/financial-statements/financial-position?asOfDate=2026-01-18&fiscalPeriodId={_openPeriodId}");
        Assert.Equal("2026-01-18", explicitDate.GetProperty("asOfDate").GetString());
        Assert.Equal("Januari 2026", explicitDate.GetProperty("fiscalPeriodName").GetString());
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Financial_position_shows_abnormal_balance_on_opposite_side()
    {
        if (_client is null) return;
        var data = await GetAsync("/api/v1/financial-statements/financial-position");

        // Piutang (Debit-normal) berakhir bersaldo KREDIT −3.765,44 karena penerimaan melebihi
        // saldo tagihan → saldo abnormal tetap tampil pada bagian aset (tidak disembunyikan).
        var asset = FindSection(data, "ASET");
        var piutang = LineByCode(asset, "1102");
        Assert.Equal(-3765.44m, DecimalOf(piutang, "amount"));

        // Utang (Credit-normal) tetap positif; persamaan akuntansi tetap terpenuhi meski ada saldo abnormal.
        var liability = FindSection(data, "LIABILITAS");
        Assert.Equal(1500000m, DecimalOf(liability, "total"));
        Assert.Equal(0m, DecimalOf(data, "difference"));
        Assert.True(data.GetProperty("isBalanced").GetBoolean());
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Financial_position_excludes_draft_and_nets_reversal_pair()
    {
        if (_client is null) return;
        var data = await GetAsync("/api/v1/financial-statements/financial-position");

        // Pendapatan = 5.000.000 + 1.234,56 + (1.000.000 − 1.000.000 reversal) → pasangan neto nol,
        // bukan 6.000.000 (original tanpa reversal) maupun 4.000.000 (reversal tanpa original).
        var revenue = FindSection(data, "EKUITAS"); // profit line membawa angka pendapatan−beban
        Assert.Equal(1001234.56m, DecimalOf(LineByName(revenue, "Laba/Rugi Periode Berjalan"), "amount"));

        var income = await GetAsync("/api/v1/financial-statements/income-statement");
        Assert.Equal(5001234.56m, DecimalOf(income, "totalRevenue"));
        // Beban = 2.000.000 + 2.000.000; draft 500.000 tidak ikut (bukan 4.500.000).
        Assert.Equal(4000000m, DecimalOf(income, "totalExpense"));
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Financial_position_is_consistent_with_trial_balance()
    {
        if (_client is null) return;
        var position = await GetAsync("/api/v1/financial-statements/financial-position?asOfDate=2026-01-18");
        var trial = await GetAsync("/api/v1/trial-balance?endDate=2026-01-18");

        decimal SumByType(string type) =>
            trial.GetProperty("items").EnumerateArray()
                .Where(i => i.GetProperty("accountType").GetString() == type)
                .Sum(i => DecimalOf(i, "signedBalance"));

        // Seluruh angka posisi keuangan = penjumlahan saldo signed baris neraca saldo yang sama.
        Assert.Equal(SumByType("Asset"), DecimalOf(position, "totalAsset"));
        Assert.Equal(SumByType("Liability"), DecimalOf(position, "totalLiability"));
        Assert.Equal(SumByType("Revenue") - SumByType("Expense"),
            DecimalOf(position, "currentPeriodProfit"));
        Assert.Equal(SumByType("Equity"), DecimalOf(position, "totalEquity") - DecimalOf(position, "currentPeriodProfit"));
        Assert.Equal(0m, DecimalOf(position, "difference"));
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Financial_position_warns_on_difference_without_auto_balancing()
    {
        if (_client is null) return;

        // Sisipkan jurnal Posted yang lolos CHECK (TotalDebit = TotalCredit) tetapi barisnya
        // tidak seimbang: debit 1.500 vs kredit 1.000 → selisih persamaan 500 (§6.4).
        await using (var scope = _factory!.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            var kas = await db.Accounts.SingleAsync(x => x.AccountCode == "1101");
            var utang = await db.Accounts.SingleAsync(x => x.AccountCode == "2101");
            var now = DateTimeOffset.UtcNow;
            db.JournalEntries.Add(new JournalEntry
            {
                Id = Guid.NewGuid(),
                JournalNumber = "JV-2026-999999",
                JournalDate = new DateOnly(2026, 1, 31),
                Description = "Data rusak buatan uji selisih",
                Status = JournalStatus.Posted,
                TotalDebit = 1000m,
                TotalCredit = 1000m,
                FiscalPeriodId = _openPeriodId,
                PostedAt = now,
                CreatedAt = now,
                UpdatedAt = now,
                Lines =
                [
                    new JournalLine { Id = Guid.NewGuid(), AccountId = kas.Id, LineNumber = 1,
                        Description = "Baris rusak debit", Debit = 1500m, Credit = 0m, CreatedAt = now, UpdatedAt = now },
                    new JournalLine { Id = Guid.NewGuid(), AccountId = utang.Id, LineNumber = 2,
                        Description = "Baris rusak kredit", Debit = 0m, Credit = 1000m, CreatedAt = now, UpdatedAt = now },
                ]
            });
            await db.SaveChangesAsync();
        }

        var data = await GetAsync("/api/v1/financial-statements/financial-position");

        // Aset +1.500 vs Liabilitas +1.000 → selisih 500, bukan nol, dan status tidak seimbang.
        Assert.Equal(500m, DecimalOf(data, "difference"));
        Assert.False(data.GetProperty("isBalanced").GetBoolean());

        // Laporan TIDAK membuat jurnal penyeimbang otomatis: jumlah jurnal tetap 11
        // (10 jurnal seed termasuk draft + 1 jurnal rusak) — angka laporan tidak pernah dipaksa seimbang.
        await using (var scope2 = _factory!.Services.CreateAsyncScope())
        {
            var db2 = scope2.ServiceProvider.GetRequiredService<FinoraDbContext>();
            Assert.Equal(11, await db2.JournalEntries.CountAsync());
        }
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Financial_position_rejects_unknown_fiscal_period()
    {
        if (_client is null) return;
        var response = await _client.GetAsync(
            $"/api/v1/financial-statements/financial-position?fiscalPeriodId={Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Periode fiskal tidak ditemukan.", body.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Financial_position_export_csv_matches_report_data()
    {
        if (_client is null) return;
        var response = await _client.GetAsync("/api/v1/financial-statements/financial-position/export");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("financial-position_akhir.csv", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));

        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(0xEF, bytes[0]); // UTF-8 BOM
        var csv = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.Contains("Bagian,Kelompok,Kode Akun,Nama Akun,Nilai", csv);
        Assert.Contains("ASET LANCAR", csv);
        Assert.Contains("TOTAL ASET", csv);
        Assert.Contains("12501234.56", csv); // angka invariant tanpa pemisah ribuan
        Assert.Contains("Laba/Rugi Periode Berjalan", csv);
        Assert.Contains("Seimbang", csv);
    }

    // ---------- 15.2 Laporan Laba Rugi ----------

    [Fact]
    [Trait("Phase", "5")]
    public async Task Income_statement_reports_revenue_expense_and_profit()
    {
        if (_client is null) return;
        var data = await GetAsync("/api/v1/financial-statements/income-statement");

        Assert.Equal(5001234.56m, DecimalOf(data, "totalRevenue"));
        Assert.Equal(4000000m, DecimalOf(data, "totalExpense"));
        Assert.Equal(1001234.56m, DecimalOf(data, "profit"));
        Assert.True(data.GetProperty("isProfit").GetBoolean());

        var titles = data.GetProperty("sections").EnumerateArray()
            .Select(s => s.GetProperty("title").GetString()).ToList();
        Assert.Equal(new[] { "PENDAPATAN", "BEBAN" }, titles);

        var revenue = FindSection(data, "PENDAPATAN");
        var pendapatan = LineByCode(revenue, "4001");
        Assert.Equal(5001234.56m, DecimalOf(pendapatan, "amount"));
        Assert.Equal(5001234.56m, DecimalOf(revenue, "total"));

        var expense = FindSection(data, "BEBAN");
        Assert.Equal(4000000m, DecimalOf(LineByCode(expense, "5001"), "amount"));
        Assert.Equal(4000000m, DecimalOf(expense, "total"));
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Income_statement_reports_loss_without_absolute_value()
    {
        if (_client is null) return;
        // Rentang 20/01 saja: hanya beban 2.000.000 tanpa pendapatan → rugi −2.000.000.
        var data = await GetAsync("/api/v1/financial-statements/income-statement?startDate=2026-01-20&endDate=2026-01-20");
        Assert.Equal(0m, DecimalOf(data, "totalRevenue"));
        Assert.Equal(2000000m, DecimalOf(data, "totalExpense"));
        Assert.Equal(-2000000m, DecimalOf(data, "profit"));
        Assert.False(data.GetProperty("isProfit").GetBoolean());
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Income_statement_range_and_fiscal_period_filters()
    {
        if (_client is null) return;

        // Periode fiskal mengisi kedua sisi rentang = penuh Januari 2026.
        var byPeriod = await GetAsync($"/api/v1/financial-statements/income-statement?fiscalPeriodId={_openPeriodId}");
        Assert.Equal("2026-01-01", byPeriod.GetProperty("startDate").GetString());
        Assert.Equal("2026-01-31", byPeriod.GetProperty("endDate").GetString());
        Assert.Equal("Januari 2026", byPeriod.GetProperty("fiscalPeriodName").GetString());
        Assert.Equal("2026-01-01 s/d 2026-01-31", byPeriod.GetProperty("label").GetString());
        Assert.Equal(5001234.56m, DecimalOf(byPeriod, "totalRevenue"));
        // Januari hanya berisi beban J3 (2.000.000); J6 beban 2.000.000 ada di Februari.
        Assert.Equal(2000000m, DecimalOf(byPeriod, "totalExpense"));

        // Rentang eksplisit 15–19/01: hanya J2 pendapatan 5.000.000 (J3 tgl 20 di luar).
        var explicitRange = await GetAsync(
            "/api/v1/financial-statements/income-statement?startDate=2026-01-15&endDate=2026-01-19");
        Assert.Equal(5000000m, DecimalOf(explicitRange, "totalRevenue"));
        Assert.Equal(0m, DecimalOf(explicitRange, "totalExpense"));
        Assert.Equal(5000000m, DecimalOf(explicitRange, "profit"));
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Income_statement_nets_reversal_pair_to_zero()
    {
        if (_client is null) return;
        // Rentang 21–24/01 hanya berisi J4 (21/01) + jurnal pembaliknya (22/01).
        var data = await GetAsync("/api/v1/financial-statements/income-statement?startDate=2026-01-21&endDate=2026-01-24");
        Assert.Equal(0m, DecimalOf(data, "totalRevenue"));
        Assert.Equal(0m, DecimalOf(data, "totalExpense"));
        Assert.Equal(0m, DecimalOf(data, "profit"));
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Income_statement_preserves_decimal_precision()
    {
        if (_client is null) return;
        var data = await GetAsync("/api/v1/financial-statements/income-statement?startDate=2026-01-05&endDate=2026-01-05");
        Assert.Equal(1234.56m, DecimalOf(data, "totalRevenue"));
        Assert.Equal(0m, DecimalOf(data, "totalExpense"));
        Assert.Equal(1234.56m, DecimalOf(data, "profit"));
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Income_statement_rejects_invalid_range()
    {
        if (_client is null) return;
        var response = await _client.GetAsync(
            "/api/v1/financial-statements/income-statement?startDate=2026-02-01&endDate=2026-01-01");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Tanggal awal tidak boleh lebih besar dari tanggal akhir.",
            body.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Income_statement_export_csv_matches_report_data()
    {
        if (_client is null) return;
        var response = await _client.GetAsync("/api/v1/financial-statements/income-statement/export");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("income-statement_awal_akhir.csv",
            response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));

        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(0xEF, bytes[0]);
        var csv = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.Contains("TOTAL PENDAPATAN", csv);
        Assert.Contains("TOTAL BEBAN", csv);
        Assert.Contains("5001234.56", csv);
        Assert.Contains("4000000", csv);
        Assert.Contains("Laba", csv);
    }

    // ---------- 15.3 CALK ----------

    [Fact]
    [Trait("Phase", "5")]
    public async Task Calk_returns_company_basis_and_traceable_account_details()
    {
        if (_client is null) return;
        var data = await GetAsync("/api/v1/financial-statements/notes");

        var company = data.GetProperty("company");
        Assert.Equal("PT Uji Financial Statements", company.GetProperty("companyName").GetString());
        Assert.Equal("IDR", company.GetProperty("currencyCode").GetString());

        var basis = data.GetProperty("basis");
        Assert.Equal("Double-entry", basis.GetProperty("metode").GetString());
        Assert.Equal("Akrual", basis.GetProperty("dasar").GetString());
        Assert.Contains("Posted", basis.GetProperty("sumberData").GetString());

        // Rincian saldo diturunkan dari data Posted: Kas 12.505.000, Utang 1.500.000,
        // Piutang abnormal −3.765,44, akun bersaldo nol (Aset Tetap) tidak ditampilkan.
        var details = data.GetProperty("accountDetails").EnumerateArray().ToList();
        var kas = details.First(d => d.GetProperty("accountCode").GetString() == "1101");
        Assert.Equal(12505000m, DecimalOf(kas, "amount"));
        var utang = details.First(d => d.GetProperty("accountCode").GetString() == "2101");
        Assert.Equal(1500000m, DecimalOf(utang, "amount"));
        var piutang = details.First(d => d.GetProperty("accountCode").GetString() == "1102");
        Assert.Equal(-3765.44m, DecimalOf(piutang, "amount"));
        Assert.DoesNotContain(details, d => d.GetProperty("accountCode").GetString() == "1201");
        Assert.Equal("Semua tanggal", data.GetProperty("label").GetString());
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Calk_notes_crud_requires_writer_and_writes_audit_log()
    {
        if (_client is null) return;

        // Viewer (read-only) tidak boleh menulis catatan.
        await LoginAsAsync(_viewerEmail);
        var viewerCreate = await SendWithCsrfAsync("/api/v1/financial-statements/notes",
            new { title = "Ditolak", content = "Viewer tidak boleh menulis." });
        Assert.Equal(HttpStatusCode.Forbidden, viewerCreate.StatusCode);

        // Accountant (AccountingWriter) boleh membuat, memperbarui, dan menghapus catatan.
        await LoginAsAsync(_accountantEmail);
        var created = await SendWithCsrfAsync("/api/v1/financial-statements/notes",
            new { title = "Dasar penyusunan", content = "Laporan disusun metode double-entry, dasar akrual, mata uang IDR." });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var note = await ReadDataAsync(created);
        var noteId = IdOf(note);
        Assert.Equal("Dasar penyusunan", note.GetProperty("title").GetString());
        Assert.False(string.IsNullOrEmpty(note.GetProperty("createdBy").GetString()));

        var list = await GetAsync("/api/v1/financial-statements/notes");
        Assert.Single(list.GetProperty("notes").EnumerateArray());

        var single = await GetAsync($"/api/v1/financial-statements/notes/{noteId}");
        Assert.Equal("Dasar penyusunan", single.GetProperty("title").GetString());

        var updated = await SendWithCsrfAsync($"/api/v1/financial-statements/notes/{noteId}",
            new { title = "Kebijakan akuntansi", content = "Pendapatan diakui saat jurnal Posted." }, HttpMethod.Put);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal("Kebijakan akuntansi", (await ReadDataAsync(updated)).GetProperty("title").GetString());

        var deleted = await SendWithCsrfAsync($"/api/v1/financial-statements/notes/{noteId}", null, HttpMethod.Delete);
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        var afterDelete = await _client.GetAsync($"/api/v1/financial-statements/notes/{noteId}");
        Assert.Equal(HttpStatusCode.NotFound, afterDelete.StatusCode);

        // Seluruh perubahan tercatat di audit log.
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        Assert.Equal(1, await db.AuditLogs.CountAsync(x => x.Action == "FinancialNoteCreated"));
        Assert.Equal(1, await db.AuditLogs.CountAsync(x => x.Action == "FinancialNoteUpdated"));
        Assert.Equal(1, await db.AuditLogs.CountAsync(x => x.Action == "FinancialNoteDeleted"));
        Assert.All(await db.AuditLogs.Where(x => x.Action.StartsWith("FinancialNote")).ToListAsync(),
            log => Assert.Equal("FinancialNote", log.EntityName));
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Calk_notes_validation_and_missing_note()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);

        var emptyTitle = await SendWithCsrfAsync("/api/v1/financial-statements/notes",
            new { title = " ", content = "Isi ada." });
        Assert.Equal(HttpStatusCode.BadRequest, emptyTitle.StatusCode);

        var tooLong = await SendWithCsrfAsync("/api/v1/financial-statements/notes",
            new { title = new string('x', 201), content = "Isi ada." });
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);

        var missing = await SendWithCsrfAsync($"/api/v1/financial-statements/notes/{Guid.NewGuid()}",
            new { title = "Baru", content = "Isi baru." }, HttpMethod.Put);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    // ---------- otorisasi & read-only (§14) ----------

    [Fact]
    [Trait("Phase", "5")]
    public async Task Report_endpoints_allow_all_roles_and_reject_anonymous()
    {
        if (_client is null || _anon is null) return;

        await LoginAsAsync(_viewerEmail);
        foreach (var path in ReportPaths)
        {
            var viewerResponse = await _client.GetAsync(path);
            Assert.True(viewerResponse.IsSuccessStatusCode,
                $"Viewer harus dapat membaca {path} tapi mendapat {(int)viewerResponse.StatusCode}");
        }

        foreach (var path in ReportPaths)
        {
            var anonymousResponse = await _anon.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);
        }
    }

    [Fact]
    [Trait("Phase", "5")]
    public async Task Report_endpoints_are_read_only_get_only()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);

        // Tidak ada endpoint tulis pada path laporan — POST/PUT/DELETE ditolak routing (404/405).
        foreach (var path in new[] { "/api/v1/financial-statements/financial-position", "/api/v1/financial-statements/income-statement" })
        {
            foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete })
            {
                using var request = new HttpRequestMessage(method, path);
                request.Headers.Add("X-CSRF-TOKEN", _csrf);
                var response = await _client.SendAsync(request);
                Assert.True((int)response.StatusCode is 404 or 405,
                    $"{method} {path} harus ditolak routing, bukan {(int)response.StatusCode}");
            }
        }
    }
}
