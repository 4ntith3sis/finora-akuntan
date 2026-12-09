using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Identity;
using Finora.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Finora.IntegrationTests;

[Collection("finora-postgres")]
public sealed class Phase3JournalTests : IAsyncLifetime
{
    private const string Password = "Strong-pass-123!";
    private static readonly Regex NumberFormat = new(@"^JV-\d{4}-\d{6}$", RegexOptions.Compiled);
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
    private Guid _inactiveId;
    private Guid _headerId;
    private Guid _openPeriodId;
    private Guid _closedPeriodId;
    private static readonly DateOnly DefaultDate = new(2026, 1, 15);
    private static readonly DateOnly ReversalDate = new(2026, 1, 20);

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

        // Phase 3 journals are truncated (row triggers would block physical delete of non-Draft
        // journals); sequence counters restart so numbering assertions stay deterministic.
        await db.Database.ExecuteSqlRawAsync("""TRUNCATE TABLE "PeriodEndChecklistResults", "PeriodEndAdjustments", "PeriodEndClosings", "PeriodEndValidations", "PeriodEndWorkflows", "YearEndClosingSettings", "JournalEntries", "JournalLines", "CashTransactions", "BankTransactions", "StatementLines", "CashAccounts", "BankAccounts", "BankReconciliations", "TransactionSequences", "PaymentAllocations", "SalesInvoiceLines", "PurchaseInvoiceLines", "SalesInvoices", "PurchaseInvoices", "Receivables", "Payables", "Customers", "Suppliers", "FixedAssetDisposals", "DepreciationSchedules", "FixedAssets", "FixedAssetCategories" """);
        await db.Database.ExecuteSqlRawAsync("DELETE FROM \"JournalSequences\"");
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
        _inactiveId = bank;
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

    private object DraftRequest(DateOnly date, Guid periodId, decimal debitKas, decimal creditModal,
        Guid? kasId = null, Guid? modalId = null, string description = "Setoran modal pemilik", string? reference = null) => new
    {
        journalDate = date,
        description,
        referenceNumber = reference,
        fiscalPeriodId = periodId,
        lines = new object[]
        {
            new { accountId = kasId ?? _kasId, description = (string?)null, debit = debitKas, credit = 0m },
            new { accountId = modalId ?? _modalId, description = (string?)null, debit = 0m, credit = creditModal },
        }
    };

    private async Task<JsonElement> CreateDraftAsync(object payload)
    {
        var response = await SendWithCsrfAsync("/api/v1/journals", payload);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadDataAsync(response);
    }

    private async Task<JsonElement> CreateBalancedDraftAsync(decimal amount = 10000000m, string? reference = null) =>
        await CreateDraftAsync(DraftRequest(DefaultDate, _openPeriodId, amount, amount, reference: reference));

    private async Task<JsonElement> PostDraftAsync(JsonElement draft)
    {
        var response = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(draft)}/post", null, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadDataAsync(response);
    }

    private async Task<JsonElement> GetJournalAsync(Guid id) =>
        await ReadDataAsync(await _client!.GetAsync($"/api/v1/journals/{id}"));

    private static Guid IdOf(JsonElement data) => Guid.Parse(data.GetProperty("id").GetString()!);

    private static string StatusOf(JsonElement data) => data.GetProperty("status").GetString()!;

    private static List<JsonElement> ItemsOf(JsonElement data) =>
        data.GetProperty("items").EnumerateArray().ToList();

    private static async Task<string> CreateUserWithRoleAsync(FinoraDbContext db, string roleName, string prefix)
    {
        var email = $"phase3-{prefix}-{Guid.NewGuid():N}@example.test";
        var id = Guid.NewGuid();
        var role = await db.Roles.SingleAsync(item => item.Name == roleName);
        var user = new AppUser
        {
            Id = id, UserName = email, NormalizedUserName = email.ToUpperInvariant(), Email = email,
            NormalizedEmail = email.ToUpperInvariant(), EmailConfirmed = true, IsActive = true,
            FullName = $"Phase3 {prefix}", SecurityStamp = Guid.NewGuid().ToString()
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

    private async Task<List<string>> AuditActionsAsync(Guid? journalId = null)
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        var query = db.AuditLogs.AsQueryable();
        if (journalId.HasValue)
            query = query.Where(x => x.EntityName == "JournalEntry" && x.EntityId == journalId.Value.ToString());
        return await query.Select(x => x.Action).ToListAsync();
    }

    // ---------- 13.1 creation ----------

    [Fact]
    public async Task Valid_draft_is_created_with_backend_numbering_totals_and_audit()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var created = await CreateBalancedDraftAsync(10000000m, "REF-001");
        var number = created.GetProperty("journalNumber").GetString();
        Assert.Matches(NumberFormat, number);
        Assert.Equal("JV-2026-000001", number);
        Assert.Equal("Draft", StatusOf(created));
        Assert.Equal(10000000m, created.GetProperty("totalDebit").GetDecimal());
        Assert.Equal(10000000m, created.GetProperty("totalCredit").GetDecimal());
        Assert.Equal("REF-001", created.GetProperty("referenceNumber").GetString());
        Assert.Equal("Phase3 admin", created.GetProperty("createdByName").GetString());
        Assert.Equal(2, created.GetProperty("lines").GetArrayLength());
        Assert.Equal("1001", created.GetProperty("lines")[0].GetProperty("accountCode").GetString());
        Assert.Equal("Kas", created.GetProperty("lines")[0].GetProperty("accountName").GetString());
        Assert.Equal(10000000m, created.GetProperty("lines")[0].GetProperty("debit").GetDecimal());
        Assert.Equal(0m, created.GetProperty("lines")[0].GetProperty("credit").GetDecimal());
        Assert.Contains("JournalCreated", await AuditActionsAsync(IdOf(created)));
    }

    [Fact]
    public async Task Draft_with_multiple_lines_sums_all_lines_in_backend()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var payload = new
        {
            journalDate = DefaultDate,
            description = "Beberapa baris",
            referenceNumber = (string?)null,
            fiscalPeriodId = _openPeriodId,
            lines = new object[]
            {
                new { accountId = _kasId, description = (string?)null, debit = 5000000m, credit = 0m },
                new { accountId = _pendapatanId, description = "Jasa 1", debit = 0m, credit = 3000000m },
                new { accountId = _modalId, description = (string?)null, debit = 0m, credit = 2000000m },
            }
        };
        var created = await CreateDraftAsync(payload);
        Assert.Equal(5000000m, created.GetProperty("totalDebit").GetDecimal());
        Assert.Equal(5000000m, created.GetProperty("totalCredit").GetDecimal());
        Assert.Equal(3, created.GetProperty("lines").GetArrayLength());
        Assert.Equal(3, created.GetProperty("lines")[2].GetProperty("lineNumber").GetInt32());
    }

    [Fact]
    public async Task Create_rejects_invalid_inactive_and_header_accounts()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var missing = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/journals",
            DraftRequest(DefaultDate, _openPeriodId, 1000m, 1000m, kasId: missing))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/journals",
            DraftRequest(DefaultDate, _openPeriodId, 1000m, 1000m, kasId: _inactiveId, modalId: _modalId))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/journals",
            DraftRequest(DefaultDate, _openPeriodId, 1000m, 1000m, kasId: _headerId, modalId: _modalId))).StatusCode);
    }

    [Fact]
    public async Task Create_rejects_unknown_fiscal_period_and_date_outside_period()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/journals",
            DraftRequest(DefaultDate, Guid.NewGuid(), 1000m, 1000m))).StatusCode);
        var outside = await SendWithCsrfAsync("/api/v1/journals",
            DraftRequest(new DateOnly(2026, 3, 15), _openPeriodId, 1000m, 1000m));
        Assert.Equal(HttpStatusCode.BadRequest, outside.StatusCode);
        using var json = JsonDocument.Parse(await outside.Content.ReadAsStringAsync());
        Assert.Contains("luar rentang", json.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Create_rejects_invalid_line_amounts()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        object Payload(decimal debitKas, decimal creditKas, decimal debitModal, decimal creditModal) => new
        {
            journalDate = DefaultDate,
            description = "Baris tidak valid",
            referenceNumber = (string?)null,
            fiscalPeriodId = _openPeriodId,
            lines = new object[]
            {
                new { accountId = _kasId, description = (string?)null, debit = debitKas, credit = creditKas },
                new { accountId = _modalId, description = (string?)null, debit = debitModal, credit = creditModal },
            }
        };
        // Kedua sisi terisi pada baris yang sama.
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/journals", Payload(1000m, 1000m, 0m, 0m))).StatusCode);
        // Nilai negatif.
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/journals", Payload(-1000m, 0m, 0m, 1000m))).StatusCode);
        // Baris tanpa nilai sama sekali.
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/journals", Payload(1000m, 0m, 0m, 0m))).StatusCode);
        // Lebih dari dua desimal.
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/journals", Payload(1000.505m, 0m, 0m, 1000.505m))).StatusCode);
        // Tanpa baris.
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync("/api/v1/journals", new
        {
            journalDate = DefaultDate, description = "Kosong", referenceNumber = (string?)null,
            fiscalPeriodId = _openPeriodId, lines = Array.Empty<object>()
        })).StatusCode);
    }

    [Fact]
    public async Task Concurrent_creates_generate_unique_sequential_numbers()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var tasks = Enumerable.Range(0, 5).Select(_ => SendWithCsrfAsync("/api/v1/journals",
            DraftRequest(DefaultDate, _openPeriodId, 1000m, 1000m))).ToArray();
        var responses = await Task.WhenAll(tasks);
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        var numbers = new List<string>();
        foreach (var response in responses)
        {
            var data = await ReadDataAsync(response);
            numbers.Add(data.GetProperty("journalNumber").GetString()!);
        }
        Assert.Equal(5, numbers.Distinct().Count());
        Assert.All(numbers, number => Assert.Matches(NumberFormat, number));
        var sequences = numbers.Select(number => int.Parse(number.Split('-')[2])).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, sequences);
    }

    [Fact]
    public async Task Next_number_preview_reports_next_value_without_allocating()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var preview = await ReadDataAsync(await _client.GetAsync("/api/v1/journals/next-number?year=2026"));
        Assert.Equal("JV-2026-000001", preview.GetProperty("journalNumber").GetString());
        await CreateBalancedDraftAsync();
        var after = await ReadDataAsync(await _client.GetAsync("/api/v1/journals/next-number?year=2026"));
        Assert.Equal("JV-2026-000002", after.GetProperty("journalNumber").GetString());
        // Preview tidak mengalokasikan nomor: jurnal pertama tetap 000001.
        var items = ItemsOf(await ReadDataAsync(await _client.GetAsync("/api/v1/journals?pageSize=100")));
        Assert.Equal("JV-2026-000001", items.Single().GetProperty("journalNumber").GetString());
    }

    // ---------- 13.2 update ----------

    [Fact]
    public async Task Draft_can_be_edited_with_recalculated_totals_and_kept_number()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var draft = await CreateBalancedDraftAsync(10000000m);
        var originalNumber = draft.GetProperty("journalNumber").GetString();

        var payload = new
        {
            journalDate = new DateOnly(2026, 1, 20),
            description = "Setoran modal diperbarui",
            referenceNumber = "REF-EDIT",
            fiscalPeriodId = _openPeriodId,
            lines = new object[]
            {
                new { accountId = _kasId, description = "Kas masuk", debit = 7500000.25m, credit = 0m },
                new { accountId = _pendapatanId, description = "Pendapatan", debit = 0m, credit = 2500000.25m },
                new { accountId = _modalId, description = (string?)null, debit = 0m, credit = 5000000m },
            }
        };
        var response = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(draft)}", payload, HttpMethod.Put);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await ReadDataAsync(response);
        Assert.Equal(originalNumber, updated.GetProperty("journalNumber").GetString());
        Assert.Equal("Draft", StatusOf(updated));
        Assert.Equal(7500000.25m, updated.GetProperty("totalDebit").GetDecimal());
        Assert.Equal(7500000.25m, updated.GetProperty("totalCredit").GetDecimal());
        Assert.Equal("REF-EDIT", updated.GetProperty("referenceNumber").GetString());
        Assert.Equal(3, updated.GetProperty("lines").GetArrayLength());
        Assert.Contains("JournalUpdated", await AuditActionsAsync(IdOf(draft)));
    }

    [Fact]
    public async Task Posted_and_reversed_journals_cannot_be_updated()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var posted = await PostDraftAsync(await CreateBalancedDraftAsync());
        var update = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(posted)}",
            DraftRequest(DefaultDate, _openPeriodId, 1000m, 1000m), HttpMethod.Put);
        Assert.Equal(HttpStatusCode.Conflict, update.StatusCode);

        var original = await PostDraftAsync(await CreateBalancedDraftAsync());
        var reversalData = await ReadDataAsync(await SendWithCsrfAsync(
            $"/api/v1/journals/{IdOf(original)}/reverse", new { journalDate = ReversalDate }, HttpMethod.Post));
        var reversedUpdate = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(original)}",
            DraftRequest(DefaultDate, _openPeriodId, 1000m, 1000m), HttpMethod.Put);
        Assert.Equal(HttpStatusCode.Conflict, reversedUpdate.StatusCode);

        // Reversal yang sudah dibuat juga tidak dapat diedit.
        var reversalUpdate = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(reversalData)}",
            DraftRequest(ReversalDate, _openPeriodId, 1000m, 1000m), HttpMethod.Put);
        Assert.Equal(HttpStatusCode.Conflict, reversalUpdate.StatusCode);
    }

    [Fact]
    public async Task Viewer_cannot_update_draft()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var draft = await CreateBalancedDraftAsync();
        await LoginAsAsync(_viewerEmail);
        var response = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(draft)}",
            DraftRequest(DefaultDate, _openPeriodId, 1000m, 1000m), HttpMethod.Put);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ---------- 13.3 posting ----------

    [Fact]
    public async Task Balanced_journal_posts_successfully()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var draft = await CreateBalancedDraftAsync(10000000m);
        var posted = await PostDraftAsync(draft);
        Assert.Equal("Posted", StatusOf(posted));
        Assert.Equal(10000000m, posted.GetProperty("totalDebit").GetDecimal());
        Assert.Equal(10000000m, posted.GetProperty("totalCredit").GetDecimal());
        Assert.Equal("Phase3 admin", posted.GetProperty("postedByName").GetString());
        Assert.NotNull(posted.GetProperty("postedAt").GetString());
        Assert.Contains("JournalPosted", await AuditActionsAsync(IdOf(posted)));
    }

    [Fact]
    public async Task Unbalanced_journal_is_rejected_and_stays_draft()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var draft = await CreateDraftAsync(DraftRequest(DefaultDate, _openPeriodId, 10000000m, 8000000m));
        var response = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(draft)}/post", null, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var message = json.RootElement.GetProperty("message").GetString();
        Assert.Contains("Selisih", message);
        Assert.Contains("2.000.000", message);

        var after = await GetJournalAsync(IdOf(draft));
        Assert.Equal("Draft", StatusOf(after));
        Assert.False(after.TryGetProperty("postedAt", out var postedAt) && postedAt.ValueKind != JsonValueKind.Null);
        // Tidak ada baris debit/kredit tambahan yang dibuat otomatis.
        Assert.Equal(2, after.GetProperty("lines").GetArrayLength());
        Assert.DoesNotContain("JournalPosted", await AuditActionsAsync(IdOf(draft)));
    }

    [Fact]
    public async Task Posting_requires_at_least_two_lines()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var oneLine = await CreateDraftAsync(new
        {
            journalDate = DefaultDate,
            description = "Satu baris",
            referenceNumber = (string?)null,
            fiscalPeriodId = _openPeriodId,
            lines = new object[] { new { accountId = _kasId, description = (string?)null, debit = 1000m, credit = 0m } }
        });
        var response = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(oneLine)}/post", null, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains("dua baris", json.RootElement.GetProperty("message").GetString());
        Assert.Equal("Draft", StatusOf(await GetJournalAsync(IdOf(oneLine))));
    }

    [Fact]
    public async Task Posting_rejects_closed_period_inactive_and_header_accounts()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);

        // Periode tertutup.
        var inClosed = await CreateDraftAsync(DraftRequest(new DateOnly(2026, 2, 10), _closedPeriodId, 1000m, 1000m));
        var closedResponse = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(inClosed)}/post", null, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.BadRequest, closedResponse.StatusCode);
        using (var json = JsonDocument.Parse(await closedResponse.Content.ReadAsStringAsync()))
            Assert.Contains("Open", json.RootElement.GetProperty("message").GetString());

        // Akun dinonaktifkan setelah Draft dibuat.
        var withInactive = await CreateBalancedDraftAsync();
        await using (var scope = _factory!.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            await db.Accounts.Where(x => x.Id == _kasId).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false));
        }
        var inactiveResponse = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(withInactive)}/post", null, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.BadRequest, inactiveResponse.StatusCode);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            await db.Accounts.Where(x => x.Id == _kasId).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, true));
        }

        // Akun diubah menjadi header setelah Draft dibuat.
        var withHeader = await CreateBalancedDraftAsync();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            await db.Accounts.Where(x => x.Id == _kasId).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsHeader, true));
        }
        var headerResponse = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(withHeader)}/post", null, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.BadRequest, headerResponse.StatusCode);

        // Seluruh percobaan gagal: ketiga jurnal tetap Draft dan tidak ada audit posting.
        Assert.Equal("Draft", StatusOf(await GetJournalAsync(IdOf(inClosed))));
        Assert.Equal("Draft", StatusOf(await GetJournalAsync(IdOf(withInactive))));
        Assert.Equal("Draft", StatusOf(await GetJournalAsync(IdOf(withHeader))));
        foreach (var journalId in new[] { IdOf(inClosed), IdOf(withInactive), IdOf(withHeader) })
            Assert.DoesNotContain("JournalPosted", await AuditActionsAsync(journalId));
    }

    [Fact]
    public async Task Posting_rejects_date_outside_fiscal_period()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var draft = await CreateBalancedDraftAsync();
        // Rentang periode dipersempit setelah Draft dibuat agar validasi waktu-posting yang teruji.
        await using (var scope = _factory!.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
            await db.FiscalPeriods.Where(x => x.Id == _openPeriodId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.EndDate, new DateOnly(2026, 1, 10)));
        }
        var response = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(draft)}/post", null, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains("luar rentang", json.RootElement.GetProperty("message").GetString());
        Assert.Equal("Draft", StatusOf(await GetJournalAsync(IdOf(draft))));
    }

    [Fact]
    public async Task Duplicate_posting_is_rejected()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var draft = await CreateBalancedDraftAsync();
        await PostDraftAsync(draft);
        var again = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(draft)}/post", null, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var postedAudits = (await AuditActionsAsync(IdOf(draft))).Count(a => a == "JournalPosted");
        Assert.Equal(1, postedAudits);
    }

    [Fact]
    public async Task Concurrent_posting_allows_exactly_one_winner()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var draft = await CreateBalancedDraftAsync();
        var id = IdOf(draft);
        var tasks = Enumerable.Range(0, 2)
            .Select(_ => SendWithCsrfAsync($"/api/v1/journals/{id}/post", null, HttpMethod.Post))
            .ToArray();
        var responses = await Task.WhenAll(tasks);
        var statuses = responses.Select(r => (int)r.StatusCode).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { 200, 409 }, statuses);

        var after = await GetJournalAsync(id);
        Assert.Equal("Posted", StatusOf(after));
        var postedAudits = (await AuditActionsAsync(id)).Count(a => a == "JournalPosted");
        Assert.Equal(1, postedAudits);
    }

    // ---------- 13.4 reversal ----------

    [Fact]
    public async Task Posted_journal_reverses_with_swapped_values_and_traceable_relationship()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var original = await PostDraftAsync(await CreateBalancedDraftAsync(10000000m));
        var originalId = IdOf(original);
        var originalNumber = original.GetProperty("journalNumber").GetString();

        var response = await SendWithCsrfAsync($"/api/v1/journals/{originalId}/reverse",
            new { journalDate = ReversalDate }, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var reversal = await ReadDataAsync(response);
        Assert.Equal("Posted", StatusOf(reversal));
        Assert.NotEqual(originalNumber, reversal.GetProperty("journalNumber").GetString());
        Assert.Matches(NumberFormat, reversal.GetProperty("journalNumber").GetString());
        Assert.Equal(ReversalDate.ToString("yyyy-MM-dd"), reversal.GetProperty("journalDate").GetString());
        Assert.Equal(originalId.ToString(), reversal.GetProperty("reversalOf").GetProperty("id").GetString());
        Assert.Equal(10000000m, reversal.GetProperty("totalDebit").GetDecimal());
        Assert.Equal(10000000m, reversal.GetProperty("totalCredit").GetDecimal());

        // Nilai debit/kredit terbalik per baris.
        var originalLines = original.GetProperty("lines").EnumerateArray().ToList();
        var reversalLines = reversal.GetProperty("lines").EnumerateArray().ToList();
        for (var i = 0; i < originalLines.Count; i++)
        {
            Assert.Equal(originalLines[i].GetProperty("debit").GetDecimal(), reversalLines[i].GetProperty("credit").GetDecimal());
            Assert.Equal(originalLines[i].GetProperty("credit").GetDecimal(), reversalLines[i].GetProperty("debit").GetDecimal());
            Assert.Equal(originalLines[i].GetProperty("accountId").GetString(), reversalLines[i].GetProperty("accountId").GetString());
        }

        // Jurnal original tetap utuh dan ditandai Reversed.
        var afterOriginal = await GetJournalAsync(originalId);
        Assert.Equal("Reversed", StatusOf(afterOriginal));
        Assert.Equal(10000000m, afterOriginal.GetProperty("totalDebit").GetDecimal());
        Assert.Equal(originalLines.Count, afterOriginal.GetProperty("lines").GetArrayLength());
        Assert.Equal(reversal.GetProperty("journalNumber").GetString(),
            afterOriginal.GetProperty("reversedByJournal").GetProperty("journalNumber").GetString());
        Assert.Equal("Phase3 admin", afterOriginal.GetProperty("reversedByName").GetString());
        Assert.NotNull(afterOriginal.GetProperty("reversedAt").GetString());
        Assert.Contains("JournalReversed", await AuditActionsAsync(originalId));
        Assert.Contains("JournalCreated", await AuditActionsAsync(IdOf(reversal)));
    }

    [Fact]
    public async Task Draft_and_reversed_journals_cannot_be_reversed()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var draft = await CreateBalancedDraftAsync();
        var draftReverse = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(draft)}/reverse",
            new { journalDate = ReversalDate }, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Conflict, draftReverse.StatusCode);

        var posted = await PostDraftAsync(await CreateBalancedDraftAsync());
        var first = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(posted)}/reverse",
            new { journalDate = ReversalDate }, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var second = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(posted)}/reverse",
            new { journalDate = ReversalDate }, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        using var json = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        Assert.Contains("sudah pernah di-reverse", json.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Reversal_requires_existing_open_period_for_its_date()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var posted = await PostDraftAsync(await CreateBalancedDraftAsync());

        var noPeriod = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(posted)}/reverse",
            new { journalDate = new DateOnly(2027, 6, 15) }, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.BadRequest, noPeriod.StatusCode);

        var closed = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(posted)}/reverse",
            new { journalDate = new DateOnly(2026, 2, 10) }, HttpMethod.Post);
        Assert.Equal(HttpStatusCode.BadRequest, closed.StatusCode);

        // Jurnal tetap Posted (reversal gagal total, atomik).
        Assert.Equal("Posted", StatusOf(await GetJournalAsync(IdOf(posted))));
        Assert.DoesNotContain("JournalReversed", await AuditActionsAsync(IdOf(posted)));
    }

    // ---------- 13.5 authorization ----------

    [Fact]
    public async Task Anonymous_access_to_journals_is_denied()
    {
        if (_client is null) return;
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/journals")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync($"/api/v1/journals/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/v1/journals/next-number")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendWithCsrfAsync("/api/v1/journals",
            DraftRequest(DefaultDate, _openPeriodId, 1000m, 1000m))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendWithCsrfAsync($"/api/v1/journals/{Guid.NewGuid()}/post", null, HttpMethod.Post)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendWithCsrfAsync($"/api/v1/journals/{Guid.NewGuid()}/reverse",
            new { journalDate = ReversalDate }, HttpMethod.Post)).StatusCode);
    }

    [Fact]
    public async Task Viewer_has_read_only_access_to_journals()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var draft = await CreateBalancedDraftAsync();
        var posted = await PostDraftAsync(await CreateBalancedDraftAsync());
        await LoginAsAsync(_viewerEmail);

        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/journals")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"/api/v1/journals/{IdOf(draft)}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync("/api/v1/journals",
            DraftRequest(DefaultDate, _openPeriodId, 1000m, 1000m))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync($"/api/v1/journals/{IdOf(draft)}",
            DraftRequest(DefaultDate, _openPeriodId, 1000m, 1000m), HttpMethod.Put)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync($"/api/v1/journals/{IdOf(draft)}", null, HttpMethod.Delete)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync($"/api/v1/journals/{IdOf(draft)}/post", null, HttpMethod.Post)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync($"/api/v1/journals/{IdOf(posted)}/reverse",
            new { journalDate = ReversalDate }, HttpMethod.Post)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync($"/api/v1/journals/{IdOf(draft)}/audit-history")).StatusCode);

        // Tidak ada perubahan yang terjadi.
        Assert.Equal("Draft", StatusOf(await GetJournalAsync(IdOf(draft))));
    }

    [Fact]
    public async Task Accountant_can_manage_the_full_journal_lifecycle()
    {
        if (_client is null) return;
        await LoginAsAsync(_accountantEmail);
        var draft = await CreateBalancedDraftAsync(5000000m);
        Assert.Equal("Phase3 accountant", draft.GetProperty("createdByName").GetString());

        var edit = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(draft)}",
            DraftRequest(DefaultDate, _openPeriodId, 5000000m, 5000000m, description: "Modal dari akuntan"), HttpMethod.Put);
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);

        var posted = await PostDraftAsync(draft);
        var reversal = await ReadDataAsync(await SendWithCsrfAsync($"/api/v1/journals/{IdOf(posted)}/reverse",
            new { journalDate = ReversalDate }, HttpMethod.Post));
        Assert.Equal("Posted", StatusOf(reversal));

        var disposable = await CreateBalancedDraftAsync(1000m);
        var delete = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(disposable)}", null, HttpMethod.Delete);
        Assert.Equal(HttpStatusCode.OK, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v1/journals/{IdOf(disposable)}")).StatusCode);
    }

    [Fact]
    public async Task Journal_mutations_require_writer_role_and_correct_methods()
    {
        if (_client is null) return;
        await LoginAsAsync(_accountantEmail);
        var draft = await CreateBalancedDraftAsync();
        // Accountant tidak memiliki akses audit-history (Administrator only).
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync($"/api/v1/journals/{IdOf(draft)}/audit-history")).StatusCode);
        // Tidak ada jurnal yang diubah oleh percobaan tanpa izin.
        Assert.Equal("Draft", StatusOf(await GetJournalAsync(IdOf(draft))));
    }

    [Fact]
    public async Task Audit_history_is_admin_only()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var draft = await CreateBalancedDraftAsync();
        await PostDraftAsync(draft);
        await LoginAsAsync(_viewerEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync($"/api/v1/journals/{IdOf(draft)}/audit-history")).StatusCode);
        await LoginAsAsync(_accountantEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync($"/api/v1/journals/{IdOf(draft)}/audit-history")).StatusCode);
        await LoginAsAsync(_adminEmail);
        var history = await ReadDataAsync(await _client.GetAsync($"/api/v1/journals/{IdOf(draft)}/audit-history"));
        var actions = history.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("action").GetString()).ToList();
        Assert.Contains("JournalCreated", actions);
        Assert.Contains("JournalPosted", actions);
        Assert.Equal("Phase3 admin", history.GetProperty("items")[0].GetProperty("userName").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/v1/journals/{Guid.NewGuid()}/audit-history")).StatusCode);
    }

    // ---------- 13.6 audit ----------

    [Fact]
    public async Task Journal_lifecycle_is_fully_audited_without_credentials()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var draft = await CreateBalancedDraftAsync();
        var id = IdOf(draft);
        await SendWithCsrfAsync($"/api/v1/journals/{id}", DraftRequest(DefaultDate, _openPeriodId, 2000000m, 2000000m,
            description: "Jurnal diaudit"), HttpMethod.Put);
        await PostDraftAsync(draft);
        await SendWithCsrfAsync($"/api/v1/journals/{id}/reverse", new { journalDate = ReversalDate }, HttpMethod.Post);
        var deleted = await CreateBalancedDraftAsync(1000m);
        await SendWithCsrfAsync($"/api/v1/journals/{IdOf(deleted)}", null, HttpMethod.Delete);

        var actions = await AuditActionsAsync();
        Assert.Contains("JournalCreated", actions);
        Assert.Contains("JournalUpdated", actions);
        Assert.Contains("JournalDeleted", actions);
        Assert.Contains("JournalPosted", actions);
        Assert.Contains("JournalReversed", actions);

        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        var journalLogs = await db.AuditLogs.Where(x => x.EntityName == "JournalEntry").ToListAsync();
        Assert.NotEmpty(journalLogs);
        Assert.All(journalLogs, log =>
        {
            Assert.DoesNotContain("password", log.Description, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Password, log.Description, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Strong-pass", log.Description, StringComparison.OrdinalIgnoreCase);
        });
        var created = journalLogs.Single(x => x.Action == "JournalCreated" && x.EntityId == id.ToString());
        Assert.Equal(id.ToString(), created.EntityId);
        Assert.NotNull(created.UserId);
    }

    // ---------- listing & filtering ----------

    [Fact]
    public async Task List_supports_search_filters_pagination_and_sorting()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var a = await CreateDraftAsync(DraftRequest(new DateOnly(2026, 1, 5), _openPeriodId, 1000m, 1000m,
            description: "Setoran awal", reference: "REF-A"));
        var b = await CreateDraftAsync(DraftRequest(new DateOnly(2026, 1, 10), _openPeriodId, 2000m, 2000m,
            description: "Beban listrik", reference: "REF-B"));
        var c = await CreateBalancedDraftAsync(3000m);
        await PostDraftAsync(c);

        // Search nomor, deskripsi, dan referensi.
        var byNumber = ItemsOf(await ReadDataAsync(await _client.GetAsync(
            $"/api/v1/journals?search={Uri.EscapeDataString(b.GetProperty("journalNumber").GetString()!)}")));
        Assert.Single(byNumber);
        Assert.Equal("Beban listrik", byNumber[0].GetProperty("description").GetString());

        var byDescription = ItemsOf(await ReadDataAsync(await _client.GetAsync(
            $"/api/v1/journals?search={Uri.EscapeDataString("Setoran awal")}")));
        Assert.Single(byDescription);
        Assert.Equal(IdOf(a), Guid.Parse(byDescription[0].GetProperty("id").GetString()!));

        var byReference = ItemsOf(await ReadDataAsync(await _client.GetAsync("/api/v1/journals?search=REF-B")));
        Assert.Single(byReference);

        // Filter status.
        var drafts = ItemsOf(await ReadDataAsync(await _client.GetAsync("/api/v1/journals?status=Draft")));
        Assert.Equal(2, drafts.Count);
        var postedItems = ItemsOf(await ReadDataAsync(await _client.GetAsync("/api/v1/journals?status=Posted")));
        Assert.Single(postedItems);

        // Filter rentang tanggal.
        var ranged = ItemsOf(await ReadDataAsync(await _client.GetAsync(
            "/api/v1/journals?startDate=2026-01-08&endDate=2026-01-31")));
        Assert.Equal(2, ranged.Count);

        // Filter periode dan akun.
        var byPeriod = ItemsOf(await ReadDataAsync(await _client.GetAsync($"/api/v1/journals?fiscalPeriodId={_openPeriodId}")));
        Assert.Equal(3, byPeriod.Count);
        var byAccount = ItemsOf(await ReadDataAsync(await _client.GetAsync($"/api/v1/journals?accountId={_modalId}")));
        Assert.Equal(3, byAccount.Count);

        // Filter pembuat.
        var me = await ReadDataAsync(await _client.GetAsync("/api/v1/auth/me"));
        var byCreator = ItemsOf(await ReadDataAsync(await _client.GetAsync(
            $"/api/v1/journals?createdBy={me.GetProperty("id").GetString()}")));
        Assert.Equal(3, byCreator.Count);

        // Pagination.
        var page1 = await ReadDataAsync(await _client.GetAsync("/api/v1/journals?page=1&pageSize=2"));
        Assert.Equal(3, page1.GetProperty("total").GetInt32());
        Assert.Equal(2, page1.GetProperty("items").GetArrayLength());
        var page2 = await ReadDataAsync(await _client.GetAsync("/api/v1/journals?page=2&pageSize=2"));
        Assert.Single(ItemsOf(page2));

        // Sorting.
        var ascending = ItemsOf(await ReadDataAsync(await _client.GetAsync("/api/v1/journals?sort=journalDate")));
        Assert.Equal(new DateOnly(2026, 1, 5), DateOnly.Parse(ascending[0].GetProperty("journalDate").GetString()!));
        var descending = ItemsOf(await ReadDataAsync(await _client.GetAsync("/api/v1/journals?sort=-journalDate")));
        Assert.Equal(new DateOnly(2026, 1, 15), DateOnly.Parse(descending[0].GetProperty("journalDate").GetString()!));
        var byNumberSort = ItemsOf(await ReadDataAsync(await _client.GetAsync("/api/v1/journals?sort=journalNumber")));
        Assert.Equal("JV-2026-000001", byNumberSort[0].GetProperty("journalNumber").GetString());
    }

    // ---------- database-level protection ----------

    [Fact]
    public async Task Database_blocks_physical_delete_of_non_draft_journals()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var posted = await PostDraftAsync(await CreateBalancedDraftAsync());
        var original = await PostDraftAsync(await CreateBalancedDraftAsync());
        await SendWithCsrfAsync($"/api/v1/journals/{IdOf(original)}/reverse", new { journalDate = ReversalDate }, HttpMethod.Post);

        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();

        var postedEntry = await db.JournalEntries.SingleAsync(x => x.Id == IdOf(posted));
        db.JournalEntries.Remove(postedEntry);
        var postedEx = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(postedEx.InnerException).SqlState);
        db.ChangeTracker.Clear();

        var reversedEntry = await db.JournalEntries.SingleAsync(x => x.Id == IdOf(original));
        db.JournalEntries.Remove(reversedEntry);
        var reversedEx = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(reversedEx.InnerException).SqlState);
        db.ChangeTracker.Clear();

        // Jurnal Posted masih ada dan utuh.
        Assert.Equal("Posted", StatusOf(await GetJournalAsync(IdOf(posted))));
        Assert.Equal("Reversed", StatusOf(await GetJournalAsync(IdOf(original))));
    }

    [Fact]
    public async Task Database_blocks_line_changes_on_non_draft_journals()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var posted = await PostDraftAsync(await CreateBalancedDraftAsync());

        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        var line = await db.JournalLines.FirstAsync(x => x.JournalEntryId == IdOf(posted));
        line.Debit = 999999m;
        line.Credit = 0m;
        var updateEx = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(updateEx.InnerException).SqlState);
        db.ChangeTracker.Clear();

        db.JournalLines.Remove(await db.JournalLines.FirstAsync(x => x.JournalEntryId == IdOf(posted)));
        var deleteEx = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(deleteEx.InnerException).SqlState);
        db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task Database_enforces_journal_and_line_integrity_constraints()
    {
        if (_client is null) return;
        await LoginAsAsync(_adminEmail);
        var draft = await CreateBalancedDraftAsync();

        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();

        // Nomor jurnal unik.
        var existing = await db.JournalEntries.AsNoTracking().FirstAsync(x => x.Id == IdOf(draft));
        db.JournalEntries.Add(new JournalEntry
        {
            Id = Guid.NewGuid(), JournalNumber = existing.JournalNumber, JournalDate = DefaultDate,
            Description = "Duplikat", Status = JournalStatus.Draft, FiscalPeriodId = _openPeriodId
        });
        var uniqueEx = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(uniqueEx.InnerException).SqlState);
        db.ChangeTracker.Clear();

        // Status di luar rentang.
        db.JournalEntries.Add(new JournalEntry
        {
            Id = Guid.NewGuid(), JournalNumber = "JV-2026-999999", JournalDate = DefaultDate,
            Description = "Status buruk", Status = (JournalStatus)9, FiscalPeriodId = _openPeriodId
        });
        var statusEx = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(statusEx.InnerException).SqlState);
        db.ChangeTracker.Clear();

        // Posted tanpa metadata posting.
        db.JournalEntries.Add(new JournalEntry
        {
            Id = Guid.NewGuid(), JournalNumber = "JV-2026-999998", JournalDate = DefaultDate,
            Description = "Posting tanpa waktu", Status = JournalStatus.Posted,
            TotalDebit = 1000m, TotalCredit = 1000m, FiscalPeriodId = _openPeriodId
        });
        var metaEx = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(metaEx.InnerException).SqlState);
        db.ChangeTracker.Clear();

        // Baris negatif dan baris dua sisi.
        var lineEntry = new JournalEntry
        {
            Id = Guid.NewGuid(), JournalNumber = "JV-2026-999997", JournalDate = DefaultDate,
            Description = "Baris buruk", Status = JournalStatus.Draft, FiscalPeriodId = _openPeriodId
        };
        db.JournalEntries.Add(lineEntry);
        db.JournalLines.Add(new JournalLine
        {
            Id = Guid.NewGuid(), JournalEntryId = lineEntry.Id, AccountId = _kasId,
            Debit = -5m, Credit = 0m, LineNumber = 1
        });
        var negativeEx = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(negativeEx.InnerException).SqlState);
        db.ChangeTracker.Clear();

        db.JournalEntries.Add(lineEntry);
        db.JournalLines.Add(new JournalLine
        {
            Id = Guid.NewGuid(), JournalEntryId = lineEntry.Id, AccountId = _kasId,
            Debit = 5m, Credit = 5m, LineNumber = 1
        });
        var bothEx = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(bothEx.InnerException).SqlState);
        db.ChangeTracker.Clear();
    }
}
