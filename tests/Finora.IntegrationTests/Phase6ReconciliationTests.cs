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
/// Phase 6 — Bank Reconciliation (§9, §14.5): validasi pembuatan &amp; duplikat rekonsiliasi,
/// input baris statement terkontrol, match 1:1 nominal + arah persis, blok penyelesaian
/// (baris/transaksi belum cocok, selisih ≠ 0, statement tidak konsisten, ledger variance
/// dari jurnal manual), Completed sebagai status final, bukti modul tidak pernah menulis
/// jurnal/saldo, konsistensi saldo modul ↔ neraca saldo ↔ posisi keuangan, jejak audit
/// 7 aksi tanpa nomor rekening penuh, serta otorisasi Anonymous/Viewer/Accountant.
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase6ReconciliationTests : IAsyncLifetime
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

    // COA uji.
    private Guid _kasCoa;
    private Guid _bcaCoa;
    private Guid _mandiriCoa;
    private Guid _piutangCoa;
    private Guid _kasKecilCoa;
    private Guid _cimbCoa;
    private Guid _danamonCoa;
    private Guid _utangCoa;
    private Guid _pendapatanCoa;
    private Guid _bebanCoa;
    private Guid _januaryPeriodId;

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
        _utangCoa = AddAccount("2101", "Utang Usaha", AccountType.Liability, headerLiability, false);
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
        _januaryPeriodId = january.Id;

        db.Companies.Add(new Company
        {
            Id = AccountingRules.SingletonCompanyId,
            CompanyName = "PT Uji Rekonsiliasi",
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

    private static decimal SignedBalanceOf(JsonElement trial, string accountCode) =>
        trial.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("accountCode").GetString() == accountCode)
            .GetProperty("signedBalance").GetDecimal();

    // ---------- pembuat rekonsiliasi & baris statement ----------

    private async Task<JsonElement> CreateRecAsync(Guid bankAccountId, DateOnly start, DateOnly end,
        decimal opening, decimal closing) =>
        await PostAndGetDataAsync("/api/v1/bank/reconciliations", new
        {
            bankAccountId, periodStart = start, periodEnd = end,
            openingBalance = opening, closingBalance = closing
        }, HttpStatusCode.Created);

    private async Task<JsonElement> AddLineAsync(Guid recId, DateOnly date, string description,
        decimal debit, decimal credit) =>
        await PostAndGetDataAsync($"/api/v1/bank/reconciliations/{recId}/statement-lines", new
        {
            transactionDate = date, description, referenceNumber = (string?)null,
            debit, credit, externalReference = (string?)null
        }, HttpStatusCode.Created);

    private async Task<JsonElement> MatchAsync(Guid recId, Guid lineId, Guid txId) =>
        await PostAndGetDataAsync($"/api/v1/bank/reconciliations/{recId}/match",
            new { statementLineId = lineId, transactionId = txId });

    private async Task<string> CompleteAsync(Guid recId) =>
        await ExpectMessageAsync($"/api/v1/bank/reconciliations/{recId}/complete", null, HttpStatusCode.OK);

    // ---------- pemuat transaksi bank ----------

    private async Task<Guid> SeedBankReceiptAsync(decimal amount, DateOnly date, string description,
        Guid? bankAccountId = null, bool post = true)
    {
        var tx = await PostAndGetDataAsync("/api/v1/bank/receipts", new
        {
            transactionDate = date, bankAccountId = bankAccountId ?? _bcaAccountId,
            counterpartAccountId = _piutangCoa, description, amount
        }, HttpStatusCode.Created);
        if (post) _ = await PostAndGetDataAsync($"/api/v1/bank/transactions/{IdOf(tx)}/post");
        return IdOf(tx);
    }

    private async Task<Guid> SeedBankPaymentAsync(decimal amount, DateOnly date, string description)
    {
        var tx = await PostAndGetDataAsync("/api/v1/bank/payments", new
        {
            transactionDate = date, bankAccountId = _bcaAccountId,
            counterpartAccountId = _bebanCoa, description, amount
        }, HttpStatusCode.Created);
        _ = await PostAndGetDataAsync($"/api/v1/bank/transactions/{IdOf(tx)}/post");
        return IdOf(tx);
    }

    private async Task<Guid> SeedCashToBankAsync(decimal amount, DateOnly date, string description)
    {
        var tx = await PostAndGetDataAsync("/api/v1/bank/transfers", new
        {
            transferType = "CashToBank", sourceCashAccountId = _cashAccountId,
            destinationBankAccountId = _bcaAccountId, transactionDate = date, description, amount
        }, HttpStatusCode.Created);
        _ = await PostAndGetDataAsync($"/api/v1/bank/transactions/{IdOf(tx)}/post");
        return IdOf(tx);
    }

    /// <summary>Jurnal manual Phase 3 (di luar modul Cash &amp; Bank) menyentuh COA bank — pemicu ledger variance.</summary>
    private async Task<Guid> PostManualJournalAsync(decimal amount)
    {
        var draft = await PostAndGetDataAsync("/api/v1/journals", new
        {
            journalDate = new DateOnly(2026, 1, 20), description = "Koreksi bank di luar modul",
            referenceNumber = (string?)null, fiscalPeriodId = _januaryPeriodId,
            lines = new object[]
            {
                new { accountId = _bcaCoa, description = (string?)null, debit = amount, credit = 0m },
                new { accountId = _utangCoa, description = (string?)null, debit = 0m, credit = amount }
            }
        }, HttpStatusCode.Created);
        _ = await PostAndGetDataAsync($"/api/v1/journals/{IdOf(draft)}/post");
        return IdOf(draft);
    }

    /// <summary>Snapshot jurnal: jumlah + sebaran status + total debit/kredit (bukti modul tidak menulis jurnal).</summary>
    private async Task<(int Count, int Posted, int Reversed, int Draft, decimal TotalDebit, decimal TotalCredit)>
        JournalSnapshotAsync()
    {
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        var entries = await db.JournalEntries.AsNoTracking().ToListAsync();
        return (entries.Count,
            entries.Count(x => x.Status == JournalStatus.Posted),
            entries.Count(x => x.Status == JournalStatus.Reversed),
            entries.Count(x => x.Status == JournalStatus.Draft),
            entries.Sum(x => x.TotalDebit), entries.Sum(x => x.TotalCredit));
    }

    // ---------- 14.5 pembuatan & duplikat ----------

    [Fact]
    [Trait("Phase", "6")]
    public async Task Reconciliation_create_validates_rejects_duplicates_and_updates()
    {
        if (_client is null) return;
        var start = new DateOnly(2026, 1, 1);
        var end = new DateOnly(2026, 1, 31);
        const string path = "/api/v1/bank/reconciliations";

        // Validasi input.
        Assert.Equal("Rekening bank wajib dipilih.", await ExpectMessageAsync(path, new
        {
            bankAccountId = Guid.Empty, periodStart = start, periodEnd = end,
            openingBalance = 0m, closingBalance = 0m
        }, HttpStatusCode.BadRequest));
        Assert.Equal("Tanggal akhir periode harus setelah atau sama dengan tanggal awal.",
            await ExpectMessageAsync(path, new
            {
                bankAccountId = _bcaAccountId, periodStart = end, periodEnd = start,
                openingBalance = 0m, closingBalance = 0m
            }, HttpStatusCode.BadRequest));
        Assert.Equal("Saldo statement tidak boleh negatif.", await ExpectMessageAsync(path, new
        {
            bankAccountId = _bcaAccountId, periodStart = start, periodEnd = end,
            openingBalance = -1m, closingBalance = 0m
        }, HttpStatusCode.BadRequest));
        Assert.Equal("Saldo statement maksimal dua desimal.", await ExpectMessageAsync(path, new
        {
            bankAccountId = _bcaAccountId, periodStart = start, periodEnd = end,
            openingBalance = 0m, closingBalance = 100.005m
        }, HttpStatusCode.BadRequest));
        Assert.Equal("Rekening bank tidak ditemukan.", await ExpectMessageAsync(path, new
        {
            bankAccountId = Guid.NewGuid(), periodStart = start, periodEnd = end,
            openingBalance = 0m, closingBalance = 0m
        }, HttpStatusCode.BadRequest));

        // Pembuatan valid → detail + ringkasan awal.
        var rec = await CreateRecAsync(_bcaAccountId, start, end, 1000000m, 1000000m);
        var recId = IdOf(rec);
        Assert.Equal("Draft", StatusOf(rec));
        Assert.Equal("BCA", rec.GetProperty("bankName").GetString());
        Assert.Equal("****7890", rec.GetProperty("accountNumberMasked").GetString());
        Assert.Equal("Phase6 admin", rec.GetProperty("createdByName").GetString());
        Assert.Empty(rec.GetProperty("lines").EnumerateArray());
        var summary = rec.GetProperty("summary");
        Assert.Equal(1000000m, DecimalOf(summary, "statementOpeningBalance"));
        Assert.Equal(1000000m, DecimalOf(summary, "statementClosingBalance"));
        Assert.Equal(0m, DecimalOf(summary, "statementMovement"));
        Assert.True(summary.GetProperty("statementConsistent").GetBoolean());
        Assert.Equal(0m, DecimalOf(summary, "internalModuleMovement"));
        Assert.Equal(0m, DecimalOf(summary, "difference"));
        Assert.True(summary.GetProperty("canComplete").GetBoolean());
        Assert.Empty(summary.GetProperty("blockers").EnumerateArray());

        // Duplikat rekening + periode identik → 409.
        Assert.Equal("Rekonsiliasi untuk rekening dan periode tersebut sudah ada.",
            await ExpectMessageAsync(path, new
            {
                bankAccountId = _bcaAccountId, periodStart = start, periodEnd = end,
                openingBalance = 0m, closingBalance = 0m
            }, HttpStatusCode.Conflict));

        // Daftar + filter.
        var list = await GetAsync($"{path}?bankAccountId={_bcaAccountId}&status=Draft");
        var item = ItemsOf(list).Single();
        Assert.Equal(recId, IdOf(item));
        Assert.Equal("****7890", item.GetProperty("accountNumberMasked").GetString());
        Assert.Equal(0, item.GetProperty("lineCount").GetInt32());
        Assert.Equal(0, item.GetProperty("matchedCount").GetInt32());

        // Pembaruan: ada perubahan, tanpa perubahan, dan rekening yang tidak boleh diganti.
        Assert.Equal("Rekonsiliasi diperbarui.", await ExpectMessageAsync($"{path}/{recId}", new
        {
            bankAccountId = _bcaAccountId, periodStart = start, periodEnd = end,
            openingBalance = 2000000m, closingBalance = 1000000m
        }, HttpStatusCode.OK, HttpMethod.Put));
        var updated = await GetAsync($"{path}/{recId}");
        Assert.Equal(2000000m, DecimalOf(updated, "openingBalance"));

        Assert.Equal("Tidak ada perubahan pada rekonsiliasi.", await ExpectMessageAsync($"{path}/{recId}", new
        {
            bankAccountId = _bcaAccountId, periodStart = start, periodEnd = end,
            openingBalance = 2000000m, closingBalance = 1000000m
        }, HttpStatusCode.OK, HttpMethod.Put));

        Assert.Equal("Rekening bank rekonsiliasi tidak dapat diubah setelah dibuat.",
            await ExpectMessageAsync($"{path}/{recId}", new
            {
                bankAccountId = _mandiriAccountId, periodStart = start, periodEnd = end,
                openingBalance = 2000000m, closingBalance = 1000000m
            }, HttpStatusCode.Conflict, HttpMethod.Put));
    }

    // ---------- 14.5 baris statement ----------

    [Fact]
    [Trait("Phase", "6")]
    public async Task Statement_line_validation_and_lifecycle()
    {
        if (_client is null) return;
        var rec = await CreateRecAsync(_bcaAccountId, new DateOnly(2026, 1, 1),
            new DateOnly(2026, 1, 31), 0m, 0m);
        var recId = IdOf(rec);
        var linesPath = $"/api/v1/bank/reconciliations/{recId}/statement-lines";
        var recPath = $"/api/v1/bank/reconciliations/{recId}";

        // Validasi baris statement.
        Assert.Equal("Tanggal baris statement harus berada di dalam periode rekonsiliasi.",
            await ExpectMessageAsync(linesPath, new
            {
                transactionDate = new DateOnly(2026, 2, 5), description = "Di luar periode",
                referenceNumber = (string?)null, debit = 0m, credit = 1000m,
                externalReference = (string?)null
            }, HttpStatusCode.BadRequest));
        Assert.Equal("Isi salah satu sisi saja: Debit (penarikan) ATAU Credit (setoran).",
            await ExpectMessageAsync(linesPath, new
            {
                transactionDate = new DateOnly(2026, 1, 10), description = "Dua sisi",
                referenceNumber = (string?)null, debit = 1000m, credit = 1000m,
                externalReference = (string?)null
            }, HttpStatusCode.BadRequest));
        Assert.Equal("Nominal baris statement harus lebih besar dari nol.",
            await ExpectMessageAsync(linesPath, new
            {
                transactionDate = new DateOnly(2026, 1, 10), description = "Nol",
                referenceNumber = (string?)null, debit = 0m, credit = 0m,
                externalReference = (string?)null
            }, HttpStatusCode.BadRequest));
        Assert.Equal("Nominal penarikan/setoran tidak boleh negatif.",
            await ExpectMessageAsync(linesPath, new
            {
                transactionDate = new DateOnly(2026, 1, 10), description = "Negatif",
                referenceNumber = (string?)null, debit = -5m, credit = 0m,
                externalReference = (string?)null
            }, HttpStatusCode.BadRequest));
        Assert.Equal("Deskripsi baris statement wajib diisi.",
            await ExpectMessageAsync(linesPath, new
            {
                transactionDate = new DateOnly(2026, 1, 10), description = "   ",
                referenceNumber = (string?)null, debit = 0m, credit = 1000m,
                externalReference = (string?)null
            }, HttpStatusCode.BadRequest));

        // Baris valid → status rekonsiliasi InProgress + ringkasan menghitung baris unmatched.
        var line = await AddLineAsync(recId, new DateOnly(2026, 1, 10), "Setoran giro", 0m, 3000000m);
        var lineId = IdOf(line);
        Assert.Equal("Unmatched", line.GetProperty("matchStatus").GetString());

        var detail = await GetAsync(recPath);
        Assert.Equal("InProgress", StatusOf(detail));
        Assert.Single(detail.GetProperty("lines").EnumerateArray());
        var summary = detail.GetProperty("summary");
        Assert.Equal(1, summary.GetProperty("unmatchedStatementCount").GetInt32());
        Assert.Equal(3000000m, DecimalOf(summary, "unmatchedStatementNet"));

        var item = ItemsOf(await GetAsync($"/api/v1/bank/reconciliations?bankAccountId={_bcaAccountId}")).Single();
        Assert.Equal(1, item.GetProperty("lineCount").GetInt32());
        Assert.Equal(0, item.GetProperty("matchedCount").GetInt32());

        // Hapus: hanya baris unmatched; hapus kedua kali → 404.
        var deleted = await PostAndGetDataAsync($"{linesPath}/{lineId}", null, HttpStatusCode.OK, HttpMethod.Delete);
        Assert.Equal(lineId, IdOf(deleted));
        Assert.Equal("Baris statement tidak ditemukan.",
            await ExpectMessageAsync($"{linesPath}/{lineId}", null, HttpStatusCode.NotFound, HttpMethod.Delete));
        detail = await GetAsync(recPath);
        Assert.Empty(detail.GetProperty("lines").EnumerateArray());

        // Periode baru wajib menaungi seluruh baris yang sudah dicatat.
        _ = await AddLineAsync(recId, new DateOnly(2026, 1, 12), "Biaya admin", 500000m, 0m);
        Assert.Equal("Periode baru tidak menaungi seluruh baris statement yang sudah dicatat.",
            await ExpectMessageAsync(recPath, new
            {
                bankAccountId = _bcaAccountId, periodStart = new DateOnly(2026, 2, 1),
                periodEnd = new DateOnly(2026, 2, 28), openingBalance = 0m, closingBalance = 0m
            }, HttpStatusCode.BadRequest, HttpMethod.Put));

        Assert.Equal("Rekonsiliasi diperbarui.", await ExpectMessageAsync(recPath, new
        {
            bankAccountId = _bcaAccountId, periodStart = new DateOnly(2026, 1, 12),
            periodEnd = new DateOnly(2026, 1, 31), openingBalance = 0m, closingBalance = 0m
        }, HttpStatusCode.OK, HttpMethod.Put));
        detail = await GetAsync(recPath);
        Assert.Equal("2026-01-12", detail.GetProperty("periodStart").GetString());
    }

    // ---------- 14.5 match 1:1 ----------

    [Fact]
    [Trait("Phase", "6")]
    public async Task Match_requires_exact_amount_direction_and_membership()
    {
        if (_client is null) return;

        var receiptId = await SeedBankReceiptAsync(3000000m, new DateOnly(2026, 1, 10), "Terima piutang");
        var receiptNumber = (await GetAsync($"/api/v1/bank/transactions/{receiptId}"))
            .GetProperty("transactionNumber").GetString();
        var paymentId = await SeedBankPaymentAsync(1000000m, new DateOnly(2026, 1, 12), "Bayar beban");
        var mandiriReceiptId = await SeedBankReceiptAsync(3000000m, new DateOnly(2026, 1, 10),
            "Masuk Mandiri", bankAccountId: _mandiriAccountId);
        var februaryReceiptId = await SeedBankReceiptAsync(5000000m, new DateOnly(2026, 2, 10), "Masuk Februari");
        var draftId = await SeedBankReceiptAsync(4000000m, new DateOnly(2026, 1, 20), "Belum diposting", post: false);

        var recId = IdOf(await CreateRecAsync(_bcaAccountId, new DateOnly(2026, 1, 1),
            new DateOnly(2026, 1, 31), 0m, 0m));
        var matchPath = $"/api/v1/bank/reconciliations/{recId}/match";
        var unmatchPath = $"/api/v1/bank/reconciliations/{recId}/unmatch";
        var recPath = $"/api/v1/bank/reconciliations/{recId}";
        var line1 = IdOf(await AddLineAsync(recId, new DateOnly(2026, 1, 10), "Setoran giro", 0m, 3000000m));
        var line2 = IdOf(await AddLineAsync(recId, new DateOnly(2026, 1, 20), "Setoran kedua", 0m, 3000000m));

        // Nominal/arah tidak persis → ditolak tanpa auto-adjust.
        Assert.Equal("Nominal atau arah transaksi tidak sesuai dengan baris statement.",
            await ExpectMessageAsync(matchPath,
                new { statementLineId = line1, transactionId = paymentId }, HttpStatusCode.BadRequest));
        // Draft tidak dapat di-match.
        Assert.Equal("Hanya transaksi Posted yang dapat di-match.",
            await ExpectMessageAsync(matchPath,
                new { statementLineId = line1, transactionId = draftId }, HttpStatusCode.BadRequest));
        // Di luar periode maupun rekening lain → ditolak.
        Assert.Equal("Transaksi tidak termasuk rekening atau periode rekonsiliasi ini.",
            await ExpectMessageAsync(matchPath,
                new { statementLineId = line1, transactionId = februaryReceiptId }, HttpStatusCode.BadRequest));
        Assert.Equal("Transaksi tidak termasuk rekening atau periode rekonsiliasi ini.",
            await ExpectMessageAsync(matchPath,
                new { statementLineId = line1, transactionId = mandiriReceiptId }, HttpStatusCode.BadRequest));
        // Tidak ditemukan → 404.
        Assert.Equal("Transaksi bank tidak ditemukan.",
            await ExpectMessageAsync(matchPath,
                new { statementLineId = line1, transactionId = Guid.NewGuid() }, HttpStatusCode.NotFound));
        Assert.Equal("Baris statement tidak ditemukan.",
            await ExpectMessageAsync(matchPath,
                new { statementLineId = Guid.NewGuid(), transactionId = receiptId }, HttpStatusCode.NotFound));

        // Match persis → baris Matched; transaksi 1:1 (tidak boleh dipakai baris lain).
        var matched = await MatchAsync(recId, line1, receiptId);
        Assert.Equal(line1, Guid.Parse(matched.GetProperty("lineId").GetString()!));
        Assert.Equal("Baris statement sudah di-match.",
            await ExpectMessageAsync(matchPath,
                new { statementLineId = line1, transactionId = receiptId }, HttpStatusCode.Conflict));
        Assert.Equal("Transaksi sudah cocok dengan baris statement lain.",
            await ExpectMessageAsync(matchPath,
                new { statementLineId = line2, transactionId = receiptId }, HttpStatusCode.Conflict));

        // Unmatch lalu match ulang.
        Assert.Equal("Match baris statement dibatalkan.",
            await ExpectMessageAsync(unmatchPath, new { statementLineId = line1 }, HttpStatusCode.OK));
        Assert.Equal("Baris statement belum di-match.",
            await ExpectMessageAsync(unmatchPath, new { statementLineId = line1 }, HttpStatusCode.Conflict));
        _ = await MatchAsync(recId, line1, receiptId);

        // Detail: nomor transaksi + pihak yang match terekam pada baris.
        var detail = await GetAsync(recPath);
        var matchedLine = detail.GetProperty("lines").EnumerateArray()
            .Single(l => l.GetProperty("id").GetString() == line1.ToString());
        Assert.Equal("Matched", matchedLine.GetProperty("matchStatus").GetString());
        Assert.Equal(receiptNumber, matchedLine.GetProperty("matchedTransactionNumber").GetString());
        Assert.Equal("Phase6 admin", matchedLine.GetProperty("matchedByName").GetString());

        var summary = detail.GetProperty("summary");
        Assert.Equal(1, summary.GetProperty("matchedCount").GetInt32());
        Assert.Equal(1, summary.GetProperty("unmatchedStatementCount").GetInt32());
        Assert.Equal(1, summary.GetProperty("unmatchedInternalCount").GetInt32());
        var unmatchedRow = detail.GetProperty("unmatchedTransactions").EnumerateArray().Single();
        Assert.Equal(paymentId, Guid.Parse(unmatchedRow.GetProperty("id").GetString()!));
        Assert.Equal(-1000000m, DecimalOf(unmatchedRow, "effectOnBank"));
    }

    // ---------- 14.5 penyelesaian terkontrol ----------

    [Fact]
    [Trait("Phase", "6")]
    public async Task Completion_blockers_list_all_issues_until_fully_matched()
    {
        if (_client is null) return;

        var receiptId = await SeedBankReceiptAsync(3000000m, new DateOnly(2026, 1, 10), "Terima piutang");
        var paymentId = await SeedBankPaymentAsync(1000000m, new DateOnly(2026, 1, 12), "Bayar beban");
        var transferId = await SeedCashToBankAsync(1500000m, new DateOnly(2026, 1, 14), "Setor ke BCA");

        var recId = IdOf(await CreateRecAsync(_bcaAccountId, new DateOnly(2026, 1, 1),
            new DateOnly(2026, 1, 31), 0m, 3500000m));
        var recPath = $"/api/v1/bank/reconciliations/{recId}";
        var line1 = IdOf(await AddLineAsync(recId, new DateOnly(2026, 1, 10), "Setoran giro", 0m, 3000000m));
        var line2 = IdOf(await AddLineAsync(recId, new DateOnly(2026, 1, 12), "Tarik tunai", 1000000m, 0m));
        var line3 = IdOf(await AddLineAsync(recId, new DateOnly(2026, 1, 14), "Setor tunai", 0m, 1500000m));

        // Sebelum match: seluruh blokir diumumkan sekaligus (selisih sudah nol, statement konsisten).
        Assert.Equal("3 baris statement belum di-match. 3 transaksi internal belum di-match.",
            await ExpectMessageAsync($"{recPath}/complete", null, HttpStatusCode.BadRequest));

        var summary = (await GetAsync(recPath)).GetProperty("summary");
        Assert.Equal(3500000m, DecimalOf(summary, "statementMovement"));
        Assert.Equal(3500000m, DecimalOf(summary, "internalModuleMovement"));
        Assert.Equal(3500000m, DecimalOf(summary, "glMovement"));
        Assert.Equal(0m, DecimalOf(summary, "ledgerVariance"));
        Assert.Equal(0m, DecimalOf(summary, "difference"));
        Assert.False(summary.GetProperty("canComplete").GetBoolean());

        // Match ketiganya (termasuk transfer yang menaungi rekening ini) lalu selesaikan.
        _ = await MatchAsync(recId, line1, receiptId);
        _ = await MatchAsync(recId, line2, paymentId);
        _ = await MatchAsync(recId, line3, transferId);
        Assert.Equal("Rekonsiliasi diselesaikan.", await CompleteAsync(recId));

        var completed = await GetAsync(recPath);
        Assert.Equal("Completed", StatusOf(completed));
        Assert.Equal("Phase6 admin", completed.GetProperty("completedByName").GetString());
        Assert.NotEqual(JsonValueKind.Null, completed.GetProperty("completedAt").ValueKind);
        var finalSummary = completed.GetProperty("summary");
        Assert.True(finalSummary.GetProperty("canComplete").GetBoolean());
        Assert.Equal(3, finalSummary.GetProperty("matchedCount").GetInt32());

        // Completed = final: setiap mutasi ditolak.
        Assert.Equal("Rekonsiliasi yang sudah Completed tidak dapat diubah.",
            await ExpectMessageAsync($"{recPath}/statement-lines", new
            {
                transactionDate = new DateOnly(2026, 1, 25), description = "Tambah setelah selesai",
                referenceNumber = (string?)null, debit = 0m, credit = 1000m,
                externalReference = (string?)null
            }, HttpStatusCode.Conflict));
        Assert.Equal("Rekonsiliasi yang sudah Completed tidak dapat diubah.",
            await ExpectMessageAsync($"{recPath}/statement-lines/{line1}", null,
                HttpStatusCode.Conflict, HttpMethod.Delete));
        Assert.Equal("Rekonsiliasi yang sudah Completed tidak dapat diubah.",
            await ExpectMessageAsync($"{recPath}/match",
                new { statementLineId = line1, transactionId = receiptId }, HttpStatusCode.Conflict));
        Assert.Equal("Rekonsiliasi yang sudah Completed tidak dapat diubah.",
            await ExpectMessageAsync($"{recPath}/unmatch", new { statementLineId = line1 },
                HttpStatusCode.Conflict));
        Assert.Equal("Rekonsiliasi yang sudah Completed tidak dapat diubah.",
            await ExpectMessageAsync(recPath, new
            {
                bankAccountId = _bcaAccountId, periodStart = new DateOnly(2026, 1, 1),
                periodEnd = new DateOnly(2026, 1, 31), openingBalance = 0m, closingBalance = 3500000m
            }, HttpStatusCode.Conflict, HttpMethod.Put));
        Assert.Equal("Rekonsiliasi sudah Completed.",
            await ExpectMessageAsync($"{recPath}/complete", null, HttpStatusCode.Conflict));

        // Daftar mencerminkan status final + hitungan baris.
        var item = ItemsOf(await GetAsync(
            $"/api/v1/bank/reconciliations?bankAccountId={_bcaAccountId}&status=Completed")).Single();
        Assert.Equal(recId, IdOf(item));
        Assert.Equal(3, item.GetProperty("lineCount").GetInt32());
        Assert.Equal(3, item.GetProperty("matchedCount").GetInt32());
    }

    [Fact]
    [Trait("Phase", "6")]
    public async Task Completion_rejects_inconsistent_statement_until_balance_fixed()
    {
        if (_client is null) return;

        var receiptId = await SeedBankReceiptAsync(3000000m, new DateOnly(2026, 1, 10), "Terima piutang");
        var recId = IdOf(await CreateRecAsync(_bcaAccountId, new DateOnly(2026, 1, 1),
            new DateOnly(2026, 1, 31), 0m, 3500000m));
        var recPath = $"/api/v1/bank/reconciliations/{recId}";

        // Baris 2jt → selisih −1jt, statement konsisten? tidak (0+2jt ≠ 3,5jt), belum match.
        var shortLine = IdOf(await AddLineAsync(recId, new DateOnly(2026, 1, 10), "Salah nominal", 0m, 2000000m));
        var blocked = await ExpectMessageAsync($"{recPath}/complete", null, HttpStatusCode.BadRequest);
        Assert.Contains("1 baris statement belum di-match.", blocked);
        Assert.Contains("1 transaksi internal belum di-match.", blocked);
        Assert.Contains("Selisih rekonsiliasi harus nol", blocked);
        Assert.Contains("Saldo statement tidak konsisten", blocked);

        // Ganti dengan nominal benar + match → hanya inkonsistensi saldo akhir yang tersisa.
        await PostAndGetDataAsync($"{recPath}/statement-lines/{shortLine}", null,
            HttpStatusCode.OK, HttpMethod.Delete);
        var lineId = IdOf(await AddLineAsync(recId, new DateOnly(2026, 1, 10), "Setoran giro", 0m, 3000000m));
        _ = await MatchAsync(recId, lineId, receiptId);
        Assert.Equal("Saldo statement tidak konsisten: saldo awal + mutasi baris ≠ saldo akhir.",
            await ExpectMessageAsync($"{recPath}/complete", null, HttpStatusCode.BadRequest));

        // Perbaiki saldo akhir statement → lolos penyelesaian.
        Assert.Equal("Rekonsiliasi diperbarui.", await ExpectMessageAsync(recPath, new
        {
            bankAccountId = _bcaAccountId, periodStart = new DateOnly(2026, 1, 1),
            periodEnd = new DateOnly(2026, 1, 31), openingBalance = 0m, closingBalance = 3000000m
        }, HttpStatusCode.OK, HttpMethod.Put));
        Assert.Equal("Rekonsiliasi diselesaikan.", await CompleteAsync(recId));
    }

    [Fact]
    [Trait("Phase", "6")]
    public async Task Ledger_variance_blocks_completion_until_manual_journal_reversed()
    {
        if (_client is null) return;

        var receiptId = await SeedBankReceiptAsync(3000000m, new DateOnly(2026, 1, 10), "Terima piutang");
        var recId = IdOf(await CreateRecAsync(_bcaAccountId, new DateOnly(2026, 1, 1),
            new DateOnly(2026, 1, 31), 0m, 3000000m));
        var recPath = $"/api/v1/bank/reconciliations/{recId}";
        var lineId = IdOf(await AddLineAsync(recId, new DateOnly(2026, 1, 10), "Setoran giro", 0m, 3000000m));
        _ = await MatchAsync(recId, lineId, receiptId);

        // Bersih: GL = modul → variance nol, siap diselesaikan.
        var before = (await GetAsync(recPath)).GetProperty("summary");
        Assert.Equal(0m, DecimalOf(before, "ledgerVariance"));
        Assert.True(before.GetProperty("canComplete").GetBoolean());

        // Jurnal manual Phase 3 menyentuh COA bank di luar modul → variance 100rb memblokir.
        var manualId = await PostManualJournalAsync(100000m);
        var afterJournal = (await GetAsync(recPath)).GetProperty("summary");
        Assert.Equal(3100000m, DecimalOf(afterJournal, "glMovement"));
        Assert.Equal(3000000m, DecimalOf(afterJournal, "internalModuleMovement"));
        Assert.Equal(100000m, DecimalOf(afterJournal, "ledgerVariance"));
        var blocked = await ExpectMessageAsync($"{recPath}/complete", null, HttpStatusCode.BadRequest);
        // Angka persisnya bergantung kultur request — diverifikasi lewat ledgerVariance di atas.
        Assert.Contains("Terdapat mutasi jurnal pada rekening bank di luar modul Cash & Bank", blocked);
        Assert.Contains("Catat melalui modul Cash & Bank atau balikkan jurnalya", blocked);

        // Koreksi lewat reversal Phase 3 (jurnal original + reversal saling menghapus) → variance nol.
        _ = await PostAndGetDataAsync($"/api/v1/journals/{manualId}/reverse",
            new { journalDate = new DateOnly(2026, 1, 20) }, HttpStatusCode.Created);
        var afterReverse = (await GetAsync(recPath)).GetProperty("summary");
        Assert.Equal(0m, DecimalOf(afterReverse, "ledgerVariance"));
        Assert.Equal(3000000m, DecimalOf(afterReverse, "glMovement"));
        Assert.Equal("Rekonsiliasi diselesaikan.", await CompleteAsync(recId));
    }

    // ---------- 14.6 integritas modul ----------

    [Fact]
    [Trait("Phase", "6")]
    public async Task Reconciliation_workflow_never_mutates_journals_or_balances()
    {
        if (_client is null) return;

        var receiptId = await SeedBankReceiptAsync(3000000m, new DateOnly(2026, 1, 10), "Terima piutang");
        var paymentId = await SeedBankPaymentAsync(1000000m, new DateOnly(2026, 1, 12), "Bayar beban");

        var beforeJournals = await JournalSnapshotAsync();
        var beforeBalance = DecimalOf((await GetAsync($"/api/v1/bank/accounts/{_bcaAccountId}"))
            .GetProperty("account").GetProperty("balance"), "closingBalance");
        Assert.Equal(2000000m, beforeBalance);

        // Alur penuh: buat → baris → match → unmatch → match ulang → selesaikan.
        var recId = IdOf(await CreateRecAsync(_bcaAccountId, new DateOnly(2026, 1, 1),
            new DateOnly(2026, 1, 31), 0m, 2000000m));
        var recPath = $"/api/v1/bank/reconciliations/{recId}";
        var line1 = IdOf(await AddLineAsync(recId, new DateOnly(2026, 1, 10), "Setoran giro", 0m, 3000000m));
        var line2 = IdOf(await AddLineAsync(recId, new DateOnly(2026, 1, 12), "Tarik tunai", 1000000m, 0m));
        _ = await MatchAsync(recId, line1, receiptId);
        _ = await MatchAsync(recId, line2, paymentId);
        _ = await ExpectMessageAsync($"{recPath}/unmatch", new { statementLineId = line2 }, HttpStatusCode.OK);
        _ = await MatchAsync(recId, line2, paymentId);
        Assert.Equal("Rekonsiliasi diselesaikan.", await CompleteAsync(recId));

        var afterJournals = await JournalSnapshotAsync();
        var afterBalance = DecimalOf((await GetAsync($"/api/v1/bank/accounts/{_bcaAccountId}"))
            .GetProperty("account").GetProperty("balance"), "closingBalance");

        // Tidak ada jurnal baru/berubah, tidak ada saldo bank yang bergerak.
        Assert.Equal(beforeJournals, afterJournals);
        Assert.Equal(beforeBalance, afterBalance);

        var trial = await GetAsync("/api/v1/trial-balance?endDate=2026-01-31");
        Assert.True(trial.GetProperty("isBalanced").GetBoolean());
        Assert.Equal(0m, DecimalOf(trial, "difference"));
    }

    [Fact]
    [Trait("Phase", "6")]
    public async Task Module_balances_reconcile_with_trial_balance_and_financial_position()
    {
        if (_client is null) return;

        // Lima transaksi modul: kas masuk 5jt, bank masuk 3jt, bank keluar 1jt,
        // Kas → BCA 1,5jt, Mandiri → Kas 0,5jt (semua Posted).
        var cashReceipt = await PostAndGetDataAsync("/api/v1/cash/receipts", new
        {
            transactionDate = new DateOnly(2026, 1, 10), cashAccountId = _cashAccountId,
            counterpartAccountId = _pendapatanCoa, description = "Penerimaan jasa", amount = 5000000m
        }, HttpStatusCode.Created);
        _ = await PostAndGetDataAsync($"/api/v1/cash/transactions/{IdOf(cashReceipt)}/post");
        _ = await SeedBankReceiptAsync(3000000m, new DateOnly(2026, 1, 10), "Terima piutang");
        _ = await SeedBankPaymentAsync(1000000m, new DateOnly(2026, 1, 12), "Bayar beban");
        _ = await SeedCashToBankAsync(1500000m, new DateOnly(2026, 1, 14), "Setor ke BCA");
        var toCash = await PostAndGetDataAsync("/api/v1/bank/transfers", new
        {
            transferType = "BankToCash", sourceBankAccountId = _mandiriAccountId,
            destinationCashAccountId = _cashAccountId, transactionDate = new DateOnly(2026, 1, 16),
            description = "Tarik dari Mandiri", amount = 500000m
        }, HttpStatusCode.Created);
        _ = await PostAndGetDataAsync($"/api/v1/bank/transactions/{IdOf(toCash)}/post");

        // Neraca saldo: kas 4jt, BCA 3,5jt, Mandiri −0,5jt — seimbang.
        var trial = await GetAsync("/api/v1/trial-balance?endDate=2026-01-31");
        Assert.Equal(4000000m, SignedBalanceOf(trial, "1101"));
        Assert.Equal(3500000m, SignedBalanceOf(trial, "1102"));
        Assert.Equal(-500000m, SignedBalanceOf(trial, "1103"));
        Assert.True(trial.GetProperty("isBalanced").GetBoolean());

        // Saldo modul (GL) = saldo neraca saldo untuk kode yang sama.
        var cashBalance = DecimalOf((await GetAsync($"/api/v1/cash/accounts/{_cashAccountId}"))
            .GetProperty("account").GetProperty("balance"), "closingBalance");
        var bcaBalance = DecimalOf((await GetAsync($"/api/v1/bank/accounts/{_bcaAccountId}"))
            .GetProperty("account").GetProperty("balance"), "closingBalance");
        Assert.Equal(4000000m, cashBalance);
        Assert.Equal(SignedBalanceOf(trial, "1101"), cashBalance);
        Assert.Equal(3500000m, bcaBalance);
        Assert.Equal(SignedBalanceOf(trial, "1102"), bcaBalance);

        // Posisi keuangan & laba-rugi konsisten dengan neraca saldo yang sama.
        var position = await GetAsync("/api/v1/financial-statements/financial-position?asOfDate=2026-01-31");
        decimal SumByType(string type) =>
            trial.GetProperty("items").EnumerateArray()
                .Where(i => i.GetProperty("accountType").GetString() == type)
                .Sum(i => DecimalOf(i, "signedBalance"));
        Assert.Equal(4000000m, DecimalOf(position, "totalAsset"));
        Assert.Equal(SumByType("Asset"), DecimalOf(position, "totalAsset"));
        Assert.Equal(0m, DecimalOf(position, "difference"));
        Assert.Equal(DecimalOf(position, "totalLiability") + DecimalOf(position, "totalEquity"),
            DecimalOf(position, "totalAsset"));
        var income = await GetAsync(
            "/api/v1/financial-statements/income-statement?startDate=2026-01-01&endDate=2026-01-31");
        Assert.Equal(5000000m, DecimalOf(income, "totalRevenue"));
        Assert.Equal(1000000m, DecimalOf(income, "totalExpense"));

        // Ringkasan rekonsiliasi memakai saldo GL yang sama (tanpa angka tersimpan).
        var recId = IdOf(await CreateRecAsync(_bcaAccountId, new DateOnly(2026, 1, 1),
            new DateOnly(2026, 1, 31), 0m, 3500000m));
        var summary = (await GetAsync($"/api/v1/bank/reconciliations/{recId}")).GetProperty("summary");
        Assert.Equal(3500000m, DecimalOf(summary, "internalLedgerBalance"));
        Assert.Equal(3500000m, DecimalOf(summary, "internalModuleMovement"));
        Assert.Equal(3500000m, DecimalOf(summary, "glMovement"));
        Assert.Equal(0m, DecimalOf(summary, "ledgerVariance"));
        Assert.Equal(bcaBalance, DecimalOf(summary, "internalLedgerBalance"));
    }

    // ---------- 14.7 jejak audit ----------

    [Fact]
    [Trait("Phase", "6")]
    public async Task Reconciliation_audit_trail_records_seven_actions_without_full_account_number()
    {
        if (_client is null) return;

        var receiptId = await SeedBankReceiptAsync(3000000m, new DateOnly(2026, 1, 10), "Terima piutang");
        var recId = IdOf(await CreateRecAsync(_bcaAccountId, new DateOnly(2026, 1, 1),
            new DateOnly(2026, 1, 31), 0m, 3100000m));
        var recPath = $"/api/v1/bank/reconciliations/{recId}";

        var deletedLine = await AddLineAsync(recId, new DateOnly(2026, 1, 10), "Sementara", 0m, 3000000m);
        var deletedLineId = IdOf(deletedLine);
        await PostAndGetDataAsync($"{recPath}/statement-lines/{deletedLineId}", null,
            HttpStatusCode.OK, HttpMethod.Delete);

        // Perbarui saldo akhir 3,1jt → 3jt (audit BankReconciliationUpdated).
        Assert.Equal("Rekonsiliasi diperbarui.", await ExpectMessageAsync(recPath, new
        {
            bankAccountId = _bcaAccountId, periodStart = new DateOnly(2026, 1, 1),
            periodEnd = new DateOnly(2026, 1, 31), openingBalance = 0m, closingBalance = 3000000m
        }, HttpStatusCode.OK, HttpMethod.Put));

        var lineId = IdOf(await AddLineAsync(recId, new DateOnly(2026, 1, 10), "Setoran giro", 0m, 3000000m));
        _ = await MatchAsync(recId, lineId, receiptId);
        _ = await ExpectMessageAsync($"{recPath}/unmatch", new { statementLineId = lineId }, HttpStatusCode.OK);
        _ = await MatchAsync(recId, lineId, receiptId);
        Assert.Equal("Rekonsiliasi diselesaikan.", await CompleteAsync(recId));

        // Tujuh aksi rekonsiliasi terekam pada entitasnya masing-masing.
        var recActions = await AuditActionsAsync("BankReconciliation", recId);
        Assert.Contains("BankReconciliationCreated", recActions);
        Assert.Contains("BankReconciliationUpdated", recActions);
        Assert.Contains("BankReconciliationCompleted", recActions);

        var lineActions = await AuditActionsAsync("StatementLine", lineId);
        Assert.Contains("BankStatementLineAdded", lineActions);
        Assert.Contains("BankTransactionMatched", lineActions);
        Assert.Contains("BankTransactionUnmatched", lineActions);

        var deletedActions = await AuditActionsAsync("StatementLine", deletedLineId);
        Assert.Contains("BankStatementLineAdded", deletedActions);
        Assert.Contains("BankStatementLineDeleted", deletedActions);

        // Nomor rekening penuh tidak pernah masuk log audit.
        await using var scope = _factory!.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FinoraDbContext>();
        var leaked = await db.AuditLogs.AsNoTracking()
            .CountAsync(x => x.Description.Contains("1234567890") || x.Description.Contains("9876543210"));
        Assert.Equal(0, leaked);
    }

    // ---------- 14.7 otorisasi ----------

    [Fact]
    [Trait("Phase", "6")]
    public async Task Reconciliation_requires_authentication_and_viewer_is_read_only()
    {
        if (_client is null || _anon is null) return;

        // Anonim: 401 pada baca maupun tulis (event cookie tanpa body → asersi status).
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _anon.GetAsync("/api/v1/bank/reconciliations")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _anon.PostAsJsonAsync("/api/v1/bank/reconciliations", new { })).StatusCode);

        // Accountant (AccountingWriter): boleh membuat rekonsiliasi + baris statement.
        await LoginAsAsync(_accountantEmail);
        var recId = IdOf(await CreateRecAsync(_bcaAccountId, new DateOnly(2026, 1, 1),
            new DateOnly(2026, 1, 31), 0m, 0m));
        var recPath = $"/api/v1/bank/reconciliations/{recId}";
        var lineId = IdOf(await AddLineAsync(recId, new DateOnly(2026, 1, 10), "Dari accountant", 0m, 1000m));

        // Viewer: baca boleh, seluruh mutasi 403.
        await LoginAsAsync(_viewerEmail);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/bank/reconciliations")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync(recPath)).StatusCode);
        await ExpectStatusAsync("/api/v1/bank/reconciliations", new
        {
            bankAccountId = _bcaAccountId, periodStart = new DateOnly(2026, 2, 1),
            periodEnd = new DateOnly(2026, 2, 28), openingBalance = 0m, closingBalance = 0m
        }, HttpStatusCode.Forbidden);
        await ExpectStatusAsync(recPath, new
        {
            bankAccountId = _bcaAccountId, periodStart = new DateOnly(2026, 1, 1),
            periodEnd = new DateOnly(2026, 1, 31), openingBalance = 0m, closingBalance = 5000m
        }, HttpStatusCode.Forbidden, HttpMethod.Put);
        await ExpectStatusAsync($"{recPath}/statement-lines", new
        {
            transactionDate = new DateOnly(2026, 1, 11), description = "Viewer tidak boleh",
            referenceNumber = (string?)null, debit = 0m, credit = 1000m,
            externalReference = (string?)null
        }, HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"{recPath}/statement-lines/{lineId}", null,
            HttpStatusCode.Forbidden, HttpMethod.Delete);
        await ExpectStatusAsync($"{recPath}/match",
            new { statementLineId = lineId, transactionId = Guid.NewGuid() }, HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"{recPath}/unmatch", new { statementLineId = lineId },
            HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"{recPath}/complete", null, HttpStatusCode.Forbidden);
    }
}
