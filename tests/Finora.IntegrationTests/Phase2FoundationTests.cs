using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Finora.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Finora.IntegrationTests;

[Collection("finora-postgres")]
public sealed class Phase2FoundationTests : IAsyncLifetime
{
    private const string Password = "Strong-pass-123!";
    private readonly string? _connection = Environment.GetEnvironmentVariable("FINORA_TEST_CONNECTION");
    private WebApplicationFactory<Program>? _factory;
    private HttpClient? _client;
    private string _csrf = "";
    private string _adminEmail = "";
    private string _accountantEmail = "";
    private string _viewerEmail = "";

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

        // Phase 2 tables start empty for every test; Phase 1 identity data stays intact.
        // Cross-phase (Phase 3): General Journal rows reference FiscalPeriods and Accounts, so they
        // are truncated first — otherwise the deletes below fail with FK violation FK_JournalEntries_FiscalPeriods.
        await db.Database.ExecuteSqlRawAsync(
            """TRUNCATE TABLE "PeriodEndChecklistResults", "PeriodEndAdjustments", "PeriodEndClosings", "PeriodEndValidations", "PeriodEndWorkflows", "YearEndClosingSettings", "JournalLines", "JournalEntries", "CashTransactions", "BankTransactions", "StatementLines", "CashAccounts", "BankAccounts", "BankReconciliations", "TransactionSequences", "PaymentAllocations", "SalesInvoiceLines", "PurchaseInvoiceLines", "SalesInvoices", "PurchaseInvoices", "Receivables", "Payables", "Customers", "Suppliers", "FixedAssetDisposals", "DepreciationSchedules", "FixedAssets", "FixedAssetCategories" """);
        // Monthly periods are deleted first because their parent must stay non-null (CK_FiscalPeriods_AnnualParent).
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

    [Fact]
    public async Task Anonymous_access_is_denied_for_phase2_modules()
    {
        if (_client is null) return;
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/company")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/accounts/tree")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/fiscal-periods")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/fiscal-periods/current")).StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/company")
        { Content = JsonContent.Create(new { companyName = "Tanpa Login", fiscalYearStartMonth = 1 }) };
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Company_profile_is_singleton_admin_managed_and_audited()
    {
        if (_client is null || _factory is null) return;
        await LoginAsAsync(_adminEmail);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/v1/company")).StatusCode);
        var request = new { companyName = "Perusahaan Tes", businessName = "Usaha Tes", fiscalYearStartMonth = 4 };
        var create = await SendWithCsrfAsync("/api/v1/company", request);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await ReadDataAsync(create);
        Assert.Equal("IDR", created.GetProperty("currencyCode").GetString());
        Assert.Equal("Asia/Jakarta", created.GetProperty("timeZone").GetString());
        Assert.Equal(4, created.GetProperty("fiscalYearStartMonth").GetInt32());
        Assert.Equal("Indonesia", created.GetProperty("country").GetString());

        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync("/api/v1/company", request)).StatusCode);
        var read = await ReadDataAsync(await _client.GetAsync("/api/v1/company"));
        Assert.Equal("Perusahaan Tes", read.GetProperty("companyName").GetString());
        Assert.Equal(4, read.GetProperty("fiscalYearStartMonth").GetInt32());

        var update = await SendWithCsrfAsync("/api/v1/company", new { companyName = "Perusahaan Diperbarui", fiscalYearStartMonth = 4 }, HttpMethod.Put);
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var updated = await ReadDataAsync(update);
        Assert.Equal("Perusahaan Diperbarui", updated.GetProperty("companyName").GetString());

        var actions = await AuditActionsAsync();
        Assert.Contains("CompanyCreated", actions);
        Assert.Contains("CompanyUpdated", actions);
        await using var verifyScope = _factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        Assert.Single(await verifyDb.Companies.ToListAsync());
    }

    [Fact]
    public async Task Company_validation_rejects_invalid_profile_input()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/company", new { companyName = " ", fiscalYearStartMonth = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/company", new { companyName = "X", currencyCode = "USD", fiscalYearStartMonth = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/company", new { companyName = "X", timeZone = "Mars/Olympus", fiscalYearStartMonth = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/company", new { companyName = "X", fiscalYearStartMonth = 13 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/company", new { companyName = "X", fiscalYearStartMonth = 0 })).StatusCode);

        var create = await SendWithCsrfAsync("/api/v1/company", new { companyName = "Perusahaan Valid", fiscalYearStartMonth = 7 });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var data = await ReadDataAsync(create);
        Assert.Equal(7, data.GetProperty("fiscalYearStartMonth").GetInt32());
        Assert.Equal("IDR", data.GetProperty("currencyCode").GetString());
        Assert.Equal("Asia/Jakarta", data.GetProperty("timeZone").GetString());
    }

    [Fact]
    public async Task Phase2_reads_allow_all_roles_and_mutations_require_administrator()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        Assert.Equal(HttpStatusCode.Created, (await SendWithCsrfAsync("/api/v1/company", new { companyName = "Perusahaan Otorisasi", fiscalYearStartMonth = 1 })).StatusCode);

        foreach (var roleEmail in new[] { _viewerEmail, _accountantEmail })
        {
            await LoginAsAsync(roleEmail);
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/company")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/accounts")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/accounts/tree")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/fiscal-periods")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/accounts/types")).StatusCode);

            Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync("/api/v1/company", new { companyName = "X", fiscalYearStartMonth = 1 }, HttpMethod.Put)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "1", accountName = "X", accountType = "Asset", normalBalance = "Debit", parentAccountId = (Guid?)null, isHeader = true, displayOrder = 1 })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync("/api/v1/accounts/template")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync($"/api/v1/accounts/{Guid.NewGuid()}/status", new { isActive = false }, HttpMethod.Patch)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync("/api/v1/fiscal-periods", new { name = "X", startDate = "2026-01-01", endDate = "2026-12-31", periodType = "Annual", isCurrent = false })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync("/api/v1/fiscal-periods/generate", new { calendarStartYear = 2026 })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync($"/api/v1/fiscal-periods/{Guid.NewGuid()}/status", new { status = "Closed" }, HttpMethod.Patch)).StatusCode);
        }
    }

    [Fact]
    public async Task Coa_template_seeding_is_idempotent_and_preserves_existing_accounts()
    {
        if (_client is null || _factory is null) return;
        await LoginAsAsync(_adminEmail);

        var first = await SendWithCsrfAsync("/api/v1/accounts/template");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstData = await ReadDataAsync(first);
        var templateCount = firstData.GetProperty("added").GetInt32();
        Assert.True(templateCount > 0, "Template COA harus menambahkan akun.");
        Assert.Equal(0, firstData.GetProperty("unchanged").GetInt32());

        var kas = await FindAccountAsync("1-1100");
        var rename = await SendWithCsrfAsync($"/api/v1/accounts/{IdOf(kas)}", new
        {
            accountCode = "1-1100",
            accountName = "Kas Operasional",
            accountType = "Asset",
            normalBalance = "Debit",
            parentAccountId = kas.GetProperty("parentAccountId").GetString(),
            isHeader = false,
            displayOrder = 30
        }, HttpMethod.Put);
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);

        var custom = await SendWithCsrfAsync("/api/v1/accounts", new
        {
            accountCode = "99",
            accountName = "Akun Khusus",
            accountType = "Asset",
            normalBalance = "Debit",
            parentAccountId = (Guid?)null,
            isHeader = true,
            displayOrder = 9900,
            description = "akun khusus"
        });
        Assert.Equal(HttpStatusCode.Created, custom.StatusCode);

        var second = await SendWithCsrfAsync("/api/v1/accounts/template");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var secondData = await ReadDataAsync(second);
        Assert.Equal(0, secondData.GetProperty("added").GetInt32());
        Assert.Equal(templateCount, secondData.GetProperty("unchanged").GetInt32());

        var items = await ListAccountsAsync();
        Assert.Equal(templateCount + 1, items.Count);
        Assert.Contains(items, x => x.GetProperty("accountCode").GetString() == "99");
        var renamed = items.Single(x => x.GetProperty("accountCode").GetString() == "1-1100");
        Assert.Equal("Kas Operasional", renamed.GetProperty("accountName").GetString());
        Assert.Contains(await AuditActionsAsync(), x => x == "CoaTemplateInitialized");
    }

    [Fact]
    public async Task Account_crud_hierarchy_and_validation_rules()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);

        var a = await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "9", accountName = "Kelompok Uji", accountType = "Asset", normalBalance = "Debit", parentAccountId = (Guid?)null, isHeader = true, displayOrder = 900 });
        Assert.Equal(HttpStatusCode.Created, a.StatusCode);
        var aId = IdOf(await ReadDataAsync(a));

        var b = await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "9-1000", accountName = "Kelompok Anak", accountType = "Asset", normalBalance = "Debit", parentAccountId = aId, isHeader = true, displayOrder = 910 });
        Assert.Equal(HttpStatusCode.Created, b.StatusCode);
        var bId = IdOf(await ReadDataAsync(b));

        var c = await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "9-1100", accountName = "Detail Uji", accountType = "Asset", normalBalance = "Debit", parentAccountId = bId, isHeader = false, displayOrder = 920 });
        Assert.Equal(HttpStatusCode.Created, c.StatusCode);
        var cData = await ReadDataAsync(c);
        var cId = IdOf(cData);
        Assert.Equal("Kelompok Anak", cData.GetProperty("parentAccountName").GetString());

        // Duplicate code is rejected.
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "9", accountName = "Duplikat", accountType = "Asset", normalBalance = "Debit", parentAccountId = (Guid?)null, isHeader = true, displayOrder = 1 })).StatusCode);

        // Required and typed fields.
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "9-1200", accountName = " ", accountType = "Asset", normalBalance = "Debit", parentAccountId = bId, isHeader = false, displayOrder = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "9-1300", accountName = "Salah Jenis", accountType = "Cash", normalBalance = "Debit", parentAccountId = bId, isHeader = false, displayOrder = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "9-1300", accountName = "Salah Jenis", accountType = 99, normalBalance = 0, parentAccountId = bId, isHeader = false, displayOrder = 1 })).StatusCode);

        // Normal balance must match account type (Asset => Debit).
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "9-1350", accountName = "Salah Saldo", accountType = "Asset", normalBalance = "Credit", parentAccountId = bId, isHeader = false, displayOrder = 1 })).StatusCode);

        // Parent rules: missing, unknown, inactive, non-header, self and cycle.
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "9-1400", accountName = "Tanpa Induk", accountType = "Asset", normalBalance = "Debit", parentAccountId = (Guid?)null, isHeader = false, displayOrder = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "9-1410", accountName = "Induk Hilang", accountType = "Asset", normalBalance = "Debit", parentAccountId = Guid.NewGuid(), isHeader = false, displayOrder = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "9-1420", accountName = "Di Bawah Detail", accountType = "Asset", normalBalance = "Debit", parentAccountId = cId, isHeader = false, displayOrder = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync($"/api/v1/accounts/{cId}", new { accountCode = "9-1100", accountName = "Detail Uji", accountType = "Asset", normalBalance = "Debit", parentAccountId = cId, isHeader = false, displayOrder = 920 }, HttpMethod.Put)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync($"/api/v1/accounts/{aId}", new { accountCode = "9", accountName = "Kelompok Uji", accountType = "Asset", normalBalance = "Debit", parentAccountId = cId, isHeader = true, displayOrder = 900 }, HttpMethod.Put)).StatusCode);

        // Header with children cannot become a detail account.
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync($"/api/v1/accounts/{aId}", new { accountCode = "9", accountName = "Kelompok Uji", accountType = "Asset", normalBalance = "Debit", parentAccountId = bId, isHeader = false, displayOrder = 900 }, HttpMethod.Put)).StatusCode);

        // Parent must be active.
        var e = await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "8", accountName = "Kelompok Nonaktif", accountType = "Asset", normalBalance = "Debit", parentAccountId = (Guid?)null, isHeader = true, displayOrder = 800 });
        Assert.Equal(HttpStatusCode.Created, e.StatusCode);
        var eId = IdOf(await ReadDataAsync(e));
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync($"/api/v1/accounts/{eId}/status", new { isActive = false }, HttpMethod.Patch)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "8-1000", accountName = "Di Bawah Nonaktif", accountType = "Asset", normalBalance = "Debit", parentAccountId = eId, isHeader = false, displayOrder = 1 })).StatusCode);

        // Read endpoints.
        var detail = await ReadDataAsync(await _client.GetAsync($"/api/v1/accounts/{cId}"));
        Assert.Equal("Detail Uji", detail.GetProperty("accountName").GetString());
        Assert.Equal("Kelompok Anak", detail.GetProperty("parentAccountName").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v1/accounts/{Guid.NewGuid()}")).StatusCode);
        Assert.Contains(await AuditActionsAsync(), x => x == "AccountCreated");
        Assert.Contains(await AuditActionsAsync(), x => x == "AccountUpdated");
        Assert.Contains(await AuditActionsAsync(), x => x == "AccountDeactivated");
    }

    [Fact]
    public async Task Account_status_system_and_header_protection()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync("/api/v1/accounts/template")).StatusCode);

        // Header with active children cannot be deactivated.
        var group = await FindAccountAsync("1-1000");
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync($"/api/v1/accounts/{IdOf(group)}/status", new { isActive = false }, HttpMethod.Patch)).StatusCode);

        // System accounts keep their structure and status.
        var system = await FindAccountAsync("1");
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync($"/api/v1/accounts/{IdOf(system)}", new { accountCode = "1-RENAMED", accountName = "ASET", accountType = "Asset", normalBalance = "Debit", parentAccountId = (Guid?)null, isHeader = true, displayOrder = 10 }, HttpMethod.Put)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync($"/api/v1/accounts/{IdOf(system)}/status", new { isActive = false }, HttpMethod.Patch)).StatusCode);
        var renameAllowed = await SendWithCsrfAsync($"/api/v1/accounts/{IdOf(system)}", new { accountCode = "1", accountName = "ASET UTAMA", accountType = "Asset", normalBalance = "Debit", parentAccountId = (Guid?)null, isHeader = true, displayOrder = 10 }, HttpMethod.Put);
        Assert.Equal(HttpStatusCode.OK, renameAllowed.StatusCode);

        // Status flow on custom accounts: guard, deactivate, reactivate.
        var h = await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "88", accountName = "Kelompok Status", accountType = "Asset", normalBalance = "Debit", parentAccountId = (Guid?)null, isHeader = true, displayOrder = 880 });
        Assert.Equal(HttpStatusCode.Created, h.StatusCode);
        var hId = IdOf(await ReadDataAsync(h));
        var ch = await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "88-100", accountName = "Anak Status", accountType = "Asset", normalBalance = "Debit", parentAccountId = hId, isHeader = false, displayOrder = 881 });
        Assert.Equal(HttpStatusCode.Created, ch.StatusCode);
        var chId = IdOf(await ReadDataAsync(ch));

        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync($"/api/v1/accounts/{hId}/status", new { isActive = false }, HttpMethod.Patch)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync($"/api/v1/accounts/{chId}/status", new { isActive = false }, HttpMethod.Patch)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync($"/api/v1/accounts/{hId}/status", new { isActive = false }, HttpMethod.Patch)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync($"/api/v1/accounts/{chId}/status", new { isActive = true }, HttpMethod.Patch)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync($"/api/v1/accounts/{hId}/status", new { isActive = true }, HttpMethod.Patch)).StatusCode);

        var actions = await AuditActionsAsync();
        Assert.Contains("AccountDeactivated", actions);
        Assert.Contains("AccountActivated", actions);
        Assert.Contains("CoaTemplateInitialized", actions);
    }

    [Fact]
    public async Task Account_tree_and_filtered_listing_work()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var marker = await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "ZZZ", accountName = "Penanda Urutan", accountType = "Asset", normalBalance = "Debit", parentAccountId = (Guid?)null, isHeader = true, displayOrder = 5 });
        Assert.Equal(HttpStatusCode.Created, marker.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync("/api/v1/accounts/template")).StatusCode);

        var defaultList = await ListAccountsAsync();
        Assert.Equal(29, defaultList.Count);
        Assert.Equal("1", defaultList[0].GetProperty("accountCode").GetString());

        var orderList = await ListAccountsAsync("sort=order");
        Assert.Equal("ZZZ", orderList[0].GetProperty("accountCode").GetString());
        Assert.Equal(29, (await ListAccountsAsync("sort=name")).Count);

        var tree = await ReadDataAsync(await _client.GetAsync("/api/v1/accounts/tree"));
        var roots = tree.EnumerateArray().ToList();
        Assert.Equal(6, roots.Count);
        Assert.Contains(roots, x => x.GetProperty("accountCode").GetString() == "ZZZ");
        var assetRoot = roots.Single(x => x.GetProperty("accountCode").GetString() == "1");
        var childCodes = assetRoot.GetProperty("children").EnumerateArray().Select(x => x.GetProperty("accountCode").GetString()).ToList();
        Assert.Equal(new[] { "1-1000", "1-2000" }, childCodes);
        var current = assetRoot.GetProperty("children").EnumerateArray().First(x => x.GetProperty("accountCode").GetString() == "1-1000");
        Assert.Contains(current.GetProperty("children").EnumerateArray(), x => x.GetProperty("accountCode").GetString() == "1-1100");

        // Case-insensitive search.
        var search = await ListAccountsAsync("search=kas");
        Assert.Contains(search, x => x.GetProperty("accountCode").GetString() == "1-1100");

        // Type, header and status filters.
        var liability = await ListAccountsAsync("type=Liability");
        Assert.Equal(5, liability.Count);
        Assert.All(liability, x => Assert.Equal("Liability", x.GetProperty("accountType").GetString()));
        var headers = await ListAccountsAsync("header=true");
        Assert.Equal(9, headers.Count);
        Assert.All(headers, x => Assert.True(x.GetProperty("isHeader").GetBoolean()));

        var kas = await FindAccountAsync("1-1100");
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync($"/api/v1/accounts/{IdOf(kas)}/status", new { isActive = false }, HttpMethod.Patch)).StatusCode);
        var inactive = await ListAccountsAsync("active=false");
        Assert.Single(inactive);
        Assert.Equal("1-1100", inactive[0].GetProperty("accountCode").GetString());
        var activeOnly = await ListAccountsAsync("active=true");
        Assert.Equal(28, activeOnly.Count);
        Assert.All(activeOnly, x => Assert.True(x.GetProperty("isActive").GetBoolean()));
    }

    [Fact]
    public async Task Fiscal_generation_is_idempotent_and_supports_non_january_leap_year()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        Assert.Equal(HttpStatusCode.Created, (await SendWithCsrfAsync("/api/v1/company", new { companyName = "Fiskal April", fiscalYearStartMonth = 4 })).StatusCode);

        var generate = await SendWithCsrfAsync("/api/v1/fiscal-periods/generate", new { calendarStartYear = 2023 });
        Assert.Equal(HttpStatusCode.OK, generate.StatusCode);
        var generated = await ReadDataAsync(generate);
        Assert.Equal(13, generated.GetProperty("added").GetInt32());
        Assert.Equal("Tahun Buku 2023", generated.GetProperty("fiscalYear").GetString());

        var items = await ListPeriodsAsync();
        Assert.Equal(13, items.Count);
        var annual = items.Single(x => x.GetProperty("periodType").GetString() == "Annual");
        Assert.Equal("Tahun Buku 2023", annual.GetProperty("name").GetString());
        Assert.Equal("2023-04-01", annual.GetProperty("startDate").GetString());
        Assert.Equal("2024-03-31", annual.GetProperty("endDate").GetString());
        Assert.Equal(JsonValueKind.Null, annual.GetProperty("parentPeriodId").ValueKind);

        var months = items.Where(x => x.GetProperty("periodType").GetString() == "Monthly").ToList();
        Assert.Equal(12, months.Count);
        Assert.All(months, x => Assert.Equal(annual.GetProperty("id").GetString(), x.GetProperty("parentPeriodId").GetString()));
        Assert.Contains(months, x => x.GetProperty("name").GetString() == "April 2023"
            && x.GetProperty("startDate").GetString() == "2023-04-01" && x.GetProperty("endDate").GetString() == "2023-04-30");
        Assert.Contains(months, x => x.GetProperty("name").GetString() == "Maret 2024"
            && x.GetProperty("startDate").GetString() == "2024-03-01" && x.GetProperty("endDate").GetString() == "2024-03-31");
        // Leap year: February 2024 ends on day 29.
        Assert.Contains(months, x => x.GetProperty("name").GetString() == "Februari 2024"
            && x.GetProperty("startDate").GetString() == "2024-02-01" && x.GetProperty("endDate").GetString() == "2024-02-29");

        var again = await SendWithCsrfAsync("/api/v1/fiscal-periods/generate", new { calendarStartYear = 2023 });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(0, (await ReadDataAsync(again)).GetProperty("added").GetInt32());
        Assert.Equal(13, (await ListPeriodsAsync()).Count);
        Assert.Contains(await AuditActionsAsync(), x => x == "FiscalPeriodGenerated");
    }

    [Fact]
    public async Task Fiscal_period_validation_current_uniqueness_and_hierarchy()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        Assert.Equal(HttpStatusCode.Created, (await SendWithCsrfAsync("/api/v1/company", new { companyName = "Fiskal Validasi", fiscalYearStartMonth = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/v1/fiscal-periods/current")).StatusCode);

        var annual = await SendWithCsrfAsync("/api/v1/fiscal-periods", new { name = "Tahun Buku 2026", startDate = "2026-01-01", endDate = "2026-12-31", periodType = "Annual", isCurrent = false });
        Assert.Equal(HttpStatusCode.Created, annual.StatusCode);
        var annualId = IdOf(await ReadDataAsync(annual));

        // Monthly period resolves its annual parent automatically.
        var jan = await SendWithCsrfAsync("/api/v1/fiscal-periods", new { name = "Januari 2026", startDate = "2026-01-01", endDate = "2026-01-31", periodType = "Monthly", isCurrent = false });
        Assert.Equal(HttpStatusCode.Created, jan.StatusCode);
        var janData = await ReadDataAsync(jan);
        var janId = IdOf(janData);
        Assert.Equal(annualId.ToString(), janData.GetProperty("parentPeriodId").GetString());

        var annual2027 = await SendWithCsrfAsync("/api/v1/fiscal-periods", new { name = "Tahun Buku 2027", startDate = "2027-01-01", endDate = "2027-12-31", periodType = "Annual", isCurrent = false });
        Assert.Equal(HttpStatusCode.Created, annual2027.StatusCode);

        // Validation rules.
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync("/api/v1/fiscal-periods", new { name = "Januari 2026", startDate = "2027-01-01", endDate = "2027-01-31", periodType = "Monthly", isCurrent = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/fiscal-periods", new { name = "Tumpang Tindih", startDate = "2026-01-15", endDate = "2026-02-15", periodType = "Monthly", isCurrent = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/fiscal-periods", new { name = "Terbalik", startDate = "2026-03-31", endDate = "2026-03-01", periodType = "Monthly", isCurrent = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/fiscal-periods", new { name = "Tanpa Tahun", startDate = "2028-01-01", endDate = "2028-01-31", periodType = "Monthly", isCurrent = false })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/fiscal-periods", new { name = "Tahun Buku 2025", startDate = "2025-01-01", endDate = "2025-12-31", periodType = "Annual", isCurrent = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/fiscal-periods", new { name = "Tahun Buku 2026 Versi B", startDate = "2026-06-01", endDate = "2027-05-31", periodType = "Annual", isCurrent = false })).StatusCode);

        // Exactly one monthly period may be current.
        var setJanCurrent = await SendWithCsrfAsync($"/api/v1/fiscal-periods/{janId}", new { name = "Januari 2026", startDate = "2026-01-01", endDate = "2026-01-31", periodType = "Monthly", isCurrent = true }, HttpMethod.Put);
        Assert.Equal(HttpStatusCode.OK, setJanCurrent.StatusCode);
        var current = await ReadDataAsync(await _client.GetAsync("/api/v1/fiscal-periods/current"));
        Assert.Equal(janId.ToString(), current.GetProperty("id").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/fiscal-periods", new { name = "Februari 2026", startDate = "2026-02-01", endDate = "2026-02-28", periodType = "Monthly", isCurrent = true })).StatusCode);
        var feb = await SendWithCsrfAsync("/api/v1/fiscal-periods", new { name = "Februari 2026", startDate = "2026-02-01", endDate = "2026-02-28", periodType = "Monthly", isCurrent = false });
        Assert.Equal(HttpStatusCode.Created, feb.StatusCode);
        var febId = IdOf(await ReadDataAsync(feb));
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync($"/api/v1/fiscal-periods/{febId}", new { name = "Februari 2026", startDate = "2026-02-01", endDate = "2026-02-28", periodType = "Monthly", isCurrent = true }, HttpMethod.Put)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync($"/api/v1/fiscal-periods/{janId}", new { name = "Januari 2026", startDate = "2026-01-01", endDate = "2026-01-31", periodType = "Monthly", isCurrent = false }, HttpMethod.Put)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync($"/api/v1/fiscal-periods/{febId}", new { name = "Februari 2026", startDate = "2026-02-01", endDate = "2026-02-28", periodType = "Monthly", isCurrent = true }, HttpMethod.Put)).StatusCode);
        current = await ReadDataAsync(await _client.GetAsync("/api/v1/fiscal-periods/current"));
        Assert.Equal(febId.ToString(), current.GetProperty("id").GetString());

        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        Assert.Equal(1, await db.FiscalPeriods.CountAsync(x => x.IsCurrent));
        Assert.Equal(0, await db.FiscalPeriods.CountAsync(x => x.PeriodType == FiscalPeriodType.Monthly && x.ParentPeriodId == null));
        Assert.Contains(await AuditActionsAsync(), x => x == "FiscalPeriodCreated");
        Assert.Contains(await AuditActionsAsync(), x => x == "FiscalPeriodUpdated");
    }

    [Fact]
    public async Task Fiscal_period_status_changes_are_audited_and_closed_is_protected()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        Assert.Equal(HttpStatusCode.Created, (await SendWithCsrfAsync("/api/v1/company", new { companyName = "Fiskal Status", fiscalYearStartMonth = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync("/api/v1/fiscal-periods/generate", new { calendarStartYear = 2026 })).StatusCode);

        var jan = (await ListPeriodsAsync()).Single(x => x.GetProperty("name").GetString() == "Januari 2026");
        var janId = IdOf(jan);

        var close = await SendWithCsrfAsync($"/api/v1/fiscal-periods/{janId}/status", new { status = "Closed" }, HttpMethod.Patch);
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);
        Assert.Equal("Closed", (await ReadDataAsync(close)).GetProperty("status").GetString());

        var beforeNoop = await AuditCountAsync();
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync($"/api/v1/fiscal-periods/{janId}/status", new { status = "Closed" }, HttpMethod.Patch)).StatusCode);
        Assert.Equal(beforeNoop, await AuditCountAsync());

        // Closed period keeps its dates and type frozen but may be renamed.
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync($"/api/v1/fiscal-periods/{janId}", new { name = "Januari 2026", startDate = "2026-01-01", endDate = "2026-01-30", periodType = "Monthly", isCurrent = false }, HttpMethod.Put)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync($"/api/v1/fiscal-periods/{janId}", new { name = "Januari 2026 Ditutup", startDate = "2026-01-01", endDate = "2026-01-31", periodType = "Monthly", isCurrent = false }, HttpMethod.Put)).StatusCode);

        var reopen = await SendWithCsrfAsync($"/api/v1/fiscal-periods/{janId}/status", new { status = "Open" }, HttpMethod.Patch);
        Assert.Equal(HttpStatusCode.OK, reopen.StatusCode);
        Assert.Equal("Open", (await ReadDataAsync(reopen)).GetProperty("status").GetString());

        var actions = await AuditActionsAsync();
        Assert.Contains("FiscalPeriodClosed", actions);
        Assert.Contains("FiscalPeriodOpened", actions);
        Assert.Contains("FiscalPeriodGenerated", actions);
    }

    [Fact]
    public async Task Failed_mutations_do_not_write_audit_records()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        Assert.Equal(HttpStatusCode.Created, (await SendWithCsrfAsync("/api/v1/company", new { companyName = "Audit Gagal", fiscalYearStartMonth = 1 })).StatusCode);
        var afterCompany = await AuditCountAsync();

        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync("/api/v1/company", new { companyName = "Duplikat", fiscalYearStartMonth = 1 })).StatusCode);
        Assert.Equal(afterCompany, await AuditCountAsync());

        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/accounts", new { accountCode = "", accountName = "", accountType = "Asset", normalBalance = "Debit", parentAccountId = (Guid?)null, isHeader = true, displayOrder = 0 })).StatusCode);
        Assert.Equal(afterCompany, await AuditCountAsync());

        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/fiscal-periods", new { name = "Tanpa Tahun", startDate = "2029-01-01", endDate = "2029-01-31", periodType = "Monthly", isCurrent = false })).StatusCode);
        Assert.Equal(afterCompany, await AuditCountAsync());
    }

    [Fact]
    public async Task Database_constraints_enforce_phase2_integrity()
    {
        if (_factory is null) return;
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();

        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.Contains("20261123211329_CompanyAccountingFoundation", applied);
        Assert.Contains("20261123212321_AddAccountingIntegrityConstraints", applied);

        // Singleton company is enforced by check constraint CK_Companies_Singleton.
        db.Companies.Add(new Company { Id = Guid.NewGuid(), CompanyName = "Duplikat", Country = "Indonesia", CurrencyCode = "IDR", TimeZone = "Asia/Jakarta", FiscalYearStartMonth = 1 });
        var ex1 = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(Npgsql.PostgresErrorCodes.CheckViolation, Assert.IsType<Npgsql.PostgresException>(ex1.InnerException).SqlState);
        db.ChangeTracker.Clear();

        // Unique account code.
        db.Accounts.Add(NewAccount("UNIK", true));
        await db.SaveChangesAsync();
        db.Accounts.Add(NewAccount("UNIK", true));
        var ex2 = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(Npgsql.PostgresErrorCodes.UniqueViolation, Assert.IsType<Npgsql.PostgresException>(ex2.InnerException).SqlState);
        db.ChangeTracker.Clear();

        // Normal balance must match account type (CK_Accounts_NormalBalanceMatchesType).
        var wrong = NewAccount("SALAH", true);
        wrong.NormalBalance = NormalBalance.Credit;
        db.Accounts.Add(wrong);
        var ex3 = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(Npgsql.PostgresErrorCodes.CheckViolation, Assert.IsType<Npgsql.PostgresException>(ex3.InnerException).SqlState);
        db.ChangeTracker.Clear();

        // Referenced parent accounts cannot be deleted (FK restrict).
        var parent = NewAccount("INDUK", true);
        var child = NewAccount("ANAK", false);
        child.ParentAccountId = parent.Id;
        db.AddRange(parent, child);
        await db.SaveChangesAsync();

        // EF fixup always nulls a tracked optional dependent's FK when the principal is
        // deleted (documented behavior for Restrict/NoAction/SetNull), which would bypass
        // the database check. Detach everything and re-load only the parent, so the DELETE
        // reaches the database where ON DELETE RESTRICT must reject the orphaning row.
        db.ChangeTracker.Clear();
        var parentOnly = await db.Accounts.SingleAsync(x => x.Id == parent.Id);
        db.Accounts.Remove(parentOnly);
        var ex4 = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(Npgsql.PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<Npgsql.PostgresException>(ex4.InnerException).SqlState);
        db.ChangeTracker.Clear();

        // Only one current period (partial unique index IX_FiscalPeriods_IsCurrent).
        var annualId = Guid.NewGuid();
        db.FiscalPeriods.Add(new FiscalPeriod { Id = annualId, Name = "DB Annual 2030", StartDate = new DateOnly(2030, 1, 1), EndDate = new DateOnly(2030, 12, 31), PeriodType = FiscalPeriodType.Annual });
        db.FiscalPeriods.Add(NewPeriod("DB Jan 2030", new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 31), annualId, true));
        db.FiscalPeriods.Add(NewPeriod("DB Feb 2030", new DateOnly(2030, 2, 1), new DateOnly(2030, 2, 28), annualId, true));
        var ex5 = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(Npgsql.PostgresErrorCodes.UniqueViolation, Assert.IsType<Npgsql.PostgresException>(ex5.InnerException).SqlState);
        db.ChangeTracker.Clear();

        // Monthly periods must belong to an annual period (CK_FiscalPeriods_AnnualParent).
        db.FiscalPeriods.Add(NewPeriod("DB Yatim", new DateOnly(2031, 1, 1), new DateOnly(2031, 1, 31), null, false));
        var ex6 = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(Npgsql.PostgresErrorCodes.CheckViolation, Assert.IsType<Npgsql.PostgresException>(ex6.InnerException).SqlState);
        db.ChangeTracker.Clear();

        static Account NewAccount(string code, bool isHeader) => new()
        {
            Id = Guid.NewGuid(), AccountCode = code, AccountName = $"DB {code}", AccountType = AccountType.Asset,
            NormalBalance = NormalBalance.Debit, IsHeader = isHeader, IsActive = true
        };

        static FiscalPeriod NewPeriod(string name, DateOnly start, DateOnly end, Guid? parentId, bool isCurrent) => new()
        {
            Id = Guid.NewGuid(), Name = name, StartDate = start, EndDate = end,
            PeriodType = FiscalPeriodType.Monthly, ParentPeriodId = parentId, IsCurrent = isCurrent
        };
    }

    private static async Task<string> CreateUserWithRoleAsync(FinoraDbContext db, string roleName, string prefix)
    {
        var email = $"phase2-{prefix}-{Guid.NewGuid():N}@example.test";
        var id = Guid.NewGuid();
        var role = await db.Roles.SingleAsync(item => item.Name == roleName);
        var user = new AppUser
        {
            Id = id, UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email,
            NormalizedEmail = email.ToUpperInvariant(), EmailConfirmed = true, IsActive = true,
            FullName = $"Phase2 {prefix}", SecurityStamp = Guid.NewGuid().ToString()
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
                // Non-JSON error bodies (e.g. empty 403) are fine for status assertions.
            }
        }
        return response;
    }

    private static async Task<JsonElement> ReadDataAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(json).RootElement.GetProperty("data");
    }

    private static Guid IdOf(JsonElement data) => Guid.Parse(data.GetProperty("id").GetString()!);

    private async Task<List<JsonElement>> ListAccountsAsync(string query = "")
    {
        var data = await ReadDataAsync(await _client!.GetAsync($"/api/v1/accounts?pageSize=100{(query.Length > 0 ? "&" + query : "")}"));
        return data.GetProperty("items").EnumerateArray().ToList();
    }

    private async Task<List<JsonElement>> ListPeriodsAsync()
    {
        var data = await ReadDataAsync(await _client!.GetAsync("/api/v1/fiscal-periods"));
        return data.GetProperty("items").EnumerateArray().ToList();
    }

    private async Task<JsonElement> FindAccountAsync(string code)
    {
        var items = await ListAccountsAsync($"search={Uri.EscapeDataString(code)}");
        return items.Single(item => item.GetProperty("accountCode").GetString() == code);
    }

    private async Task<List<string>> AuditActionsAsync()
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        return await db.AuditLogs.Select(x => x.Action).ToListAsync();
    }

    private async Task<int> AuditCountAsync()
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        return await db.AuditLogs.CountAsync();
    }
}
