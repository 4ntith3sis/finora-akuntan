using System.Net;
using System.Text.Json;
using Finora.Domain;
using Finora.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Finora.IntegrationTests;

/// <summary>
/// Phase 9 §15.9 — Fixed Asset Management: kategori, register Draft, kapitalisasi manual
/// dan faktur pembelian, jadwal straight-line, posting tunggal/batch, reversal, disposal,
/// laporan, otorisasi, CSRF, audit, dan guard anti-duplikasi/anti-penyusutan setelah disposal.
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase9FixedAssetTests : Phase7TestBase
{
    private sealed record AssetAccounts(Guid Asset, Guid Accumulated, Guid Expense, Guid Gain, Guid Loss,
        Guid Counterpart, Guid Proceeds)
    {
        public const string AssetCode = "1290";
        public const string AccumulatedCode = "1291";
        public const string ExpenseCode = "5190";
        public const string GainCode = "4190";
        public const string LossCode = "5290";
        public const string CounterpartCode = "2190";
        public const string ProceedsCode = "1190";
    }

    private const string AssetPattern = @"^FA-2026-\d{6}$";

    private static object ManualAssetPayload(Guid categoryId, Guid counterpartId, decimal cost = 1_200m,
        decimal residual = 0m, int life = 12, DateOnly? acquisitionDate = null) => new
    {
        assetName = "Laptop Operasional",
        categoryId,
        description = "Aset uji Phase 9",
        acquisitionDate = acquisitionDate ?? new DateOnly(2026, 1, 10),
        acquisitionCost = cost,
        residualValue = residual,
        usefulLifeMonths = life,
        depreciationMethod = "StraightLine",
        assetAccountId = (Guid?)null,
        accumulatedDepreciationAccountId = (Guid?)null,
        depreciationExpenseAccountId = (Guid?)null,
        gainOnDisposalAccountId = (Guid?)null,
        lossOnDisposalAccountId = (Guid?)null,
        location = "Jakarta",
        serialNumber = "SN-001",
        supplierReference = "REF-001",
        sourceType = "Manual",
        purchaseInvoiceLineId = (Guid?)null,
        capitalizationCounterpartAccountId = counterpartId
    };

    private async Task<AssetAccounts> CreateAccountsAsync()
    {
        return await WithDbAsync(async db =>
        {
            Guid Add(string code, string name, AccountType type)
            {
                var id = Guid.NewGuid();
                db.Accounts.Add(new Account
                {
                    Id = id,
                    AccountCode = code,
                    AccountName = name,
                    AccountType = type,
                    NormalBalance = AccountingRules.ExpectedNormalBalance(type),
                    ParentAccountId = null,
                    IsHeader = false,
                    IsActive = true,
                    DisplayOrder = 0
                });
                return id;
            }

            var result = new AssetAccounts(
                Add(AssetAccounts.AssetCode, "Peralatan Uji Phase 9", AccountType.Asset),
                Add(AssetAccounts.AccumulatedCode, "Akumulasi Penyusutan Uji Phase 9", AccountType.Asset),
                Add(AssetAccounts.ExpenseCode, "Beban Penyusutan Uji Phase 9", AccountType.Expense),
                Add(AssetAccounts.GainCode, "Gain Pelepasan Uji Phase 9", AccountType.Revenue),
                Add(AssetAccounts.LossCode, "Loss Pelepasan Uji Phase 9", AccountType.Expense),
                Add(AssetAccounts.CounterpartCode, "Utang Kapitalisasi Uji Phase 9", AccountType.Liability),
                Add(AssetAccounts.ProceedsCode, "Kas Proceeds Uji Phase 9", AccountType.Asset));
            await db.SaveChangesAsync();
            return result;
        });
    }

    private async Task<Guid> CreateCategoryAsync(AssetAccounts accounts, string code = "ELK",
        int life = 12, bool withGainLoss = true)
    {
        var data = await PostAndGetDataAsync("/api/v1/fixed-assets/categories", new
        {
            categoryCode = code,
            categoryName = "Elektronik",
            description = "Kategori uji",
            assetAccountId = accounts.Asset,
            accumulatedDepreciationAccountId = accounts.Accumulated,
            depreciationExpenseAccountId = accounts.Expense,
            gainOnDisposalAccountId = withGainLoss ? accounts.Gain : (Guid?)null,
            lossOnDisposalAccountId = withGainLoss ? accounts.Loss : (Guid?)null,
            defaultUsefulLifeMonths = life,
            defaultDepreciationMethod = "StraightLine"
        }, HttpStatusCode.Created);
        return IdOf(data);
    }

    private async Task<JsonElement> CreateManualAssetAsync(AssetAccounts accounts, Guid categoryId,
        decimal cost = 1_200m, decimal residual = 0m, int life = 12, DateOnly? acquisitionDate = null) =>
        await PostAndGetDataAsync("/api/v1/fixed-assets",
            ManualAssetPayload(categoryId, accounts.Counterpart, cost, residual, life, acquisitionDate),
            HttpStatusCode.Created);

    private async Task<JsonElement> CapitalizeAsync(Guid id, DateOnly? date = null) =>
        await PostAndGetDataAsync($"/api/v1/fixed-assets/{id}/capitalize", new
        {
            capitalizationDate = date ?? new DateOnly(2026, 1, 15),
            counterpartAccountId = (Guid?)null
        });

    private async Task<JsonElement> PostScheduleAsync(Guid scheduleId) =>
        await PostAndGetDataAsync($"/api/v1/fixed-assets/depreciation/{scheduleId}/post");

    private static Dictionary<string, decimal> Debits(JsonElement journal) =>
        journal.GetProperty("lines").EnumerateArray()
            .Where(x => DecimalOf(x, "debit") > 0m)
            .ToDictionary(x => x.GetProperty("accountCode").GetString()!, x => DecimalOf(x, "debit"));

    private static Dictionary<string, decimal> Credits(JsonElement journal) =>
        journal.GetProperty("lines").EnumerateArray()
            .Where(x => DecimalOf(x, "credit") > 0m)
            .ToDictionary(x => x.GetProperty("accountCode").GetString()!, x => DecimalOf(x, "credit"));

    private static Guid ScheduleId(JsonElement asset) =>
        Guid.Parse(asset.GetProperty("schedules")[0].GetProperty("id").GetString()!);

    [Fact]
    public async Task Category_CrudStatusValidationDanOtorisasi()
    {
        var accounts = await CreateAccountsAsync();
        var created = await PostAndGetDataAsync("/api/v1/fixed-assets/categories", new
        {
            categoryCode = "elk",
            categoryName = "Elektronik",
            description = "Kategori uji",
            assetAccountId = accounts.Asset,
            accumulatedDepreciationAccountId = accounts.Accumulated,
            depreciationExpenseAccountId = accounts.Expense,
            gainOnDisposalAccountId = accounts.Gain,
            lossOnDisposalAccountId = accounts.Loss,
            defaultUsefulLifeMonths = 24,
            defaultDepreciationMethod = "StraightLine"
        }, HttpStatusCode.Created);
        var id = IdOf(created);
        Assert.Equal("ELK", created.GetProperty("categoryCode").GetString());
        Assert.True(created.GetProperty("isActive").GetBoolean());
        Assert.Equal(AssetAccounts.AssetCode,
            created.GetProperty("assetAccount").GetProperty("accountCode").GetString());
        Assert.Equal(0, created.GetProperty("assetCount").GetInt32());

        var duplicate = await ExpectMessageAsync("/api/v1/fixed-assets/categories", new
        {
            categoryCode = "ELK",
            categoryName = "Duplikat",
            description = (string?)null,
            assetAccountId = accounts.Asset,
            accumulatedDepreciationAccountId = accounts.Accumulated,
            depreciationExpenseAccountId = accounts.Expense,
            gainOnDisposalAccountId = accounts.Gain,
            lossOnDisposalAccountId = accounts.Loss,
            defaultUsefulLifeMonths = 24,
            defaultDepreciationMethod = "StraightLine"
        }, HttpStatusCode.Conflict);
        Assert.Contains("sudah digunakan", duplicate);

        var invalid = await ExpectMessageAsync("/api/v1/fixed-assets/categories", new
        {
            categoryCode = "BAD",
            categoryName = "Salah Akun",
            description = (string?)null,
            assetAccountId = accounts.Expense,
            accumulatedDepreciationAccountId = accounts.Accumulated,
            depreciationExpenseAccountId = accounts.Expense,
            gainOnDisposalAccountId = (Guid?)null,
            lossOnDisposalAccountId = (Guid?)null,
            defaultUsefulLifeMonths = 24,
            defaultDepreciationMethod = "StraightLine"
        }, HttpStatusCode.BadRequest);
        Assert.Contains("Akun aset", invalid);

        var deactivated = await PostAndGetDataAsync($"/api/v1/fixed-assets/categories/{id}/status",
            new { isActive = false }, HttpStatusCode.OK, new HttpMethod("PATCH"));
        Assert.False(deactivated.GetProperty("isActive").GetBoolean());
        var blocked = await ExpectMessageAsync("/api/v1/fixed-assets",
            ManualAssetPayload(id, accounts.Counterpart), HttpStatusCode.BadRequest);
        Assert.Contains("nonaktif", blocked);

        await LoginAsAsync(ViewerEmail);
        await ExpectStatusAsync("/api/v1/fixed-assets/categories", new
        {
            categoryCode = "VIEW",
            categoryName = "Viewer",
            description = (string?)null,
            assetAccountId = accounts.Asset,
            accumulatedDepreciationAccountId = accounts.Accumulated,
            depreciationExpenseAccountId = accounts.Expense,
            gainOnDisposalAccountId = (Guid?)null,
            lossOnDisposalAccountId = (Guid?)null,
            defaultUsefulLifeMonths = 12,
            defaultDepreciationMethod = "StraightLine"
        }, HttpStatusCode.Forbidden);
        await LoginAsAsync(AdminEmail);
    }

    [Fact]
    public async Task Manual_CreateCapitalize_MembuatJurnalTunggalDanJadwalMulaiBulanBerikutnya()
    {
        var accounts = await CreateAccountsAsync();
        var categoryId = await CreateCategoryAsync(accounts);
        var journalsBefore = await JournalCountAsync();
        var created = await CreateManualAssetAsync(accounts, categoryId, cost: 1_200m, life: 12);
        var id = IdOf(created);
        Assert.Matches(AssetPattern, created.GetProperty("assetCode").GetString());
        Assert.Equal("Draft", created.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, created.GetProperty("capitalizationJournalId").ValueKind);

        var capitalized = await CapitalizeAsync(id, new DateOnly(2026, 1, 15));
        Assert.Equal("Active", capitalized.GetProperty("status").GetString());
        Assert.Equal(AssetAccounts.CounterpartCode,
            capitalized.GetProperty("capitalizationCounterpartAccountCode").GetString());
        Assert.Equal(12, capitalized.GetProperty("schedules").GetArrayLength());
        Assert.Equal(0, capitalized.GetProperty("postedDepreciationCount").GetInt32());
        Assert.Equal(new DateOnly(2026, 2, 28),
            DateOnly.FromDateTime(capitalized.GetProperty("schedules")[0].GetProperty("periodDate")
                .GetDateTime()));
        Assert.Equal(100m, DecimalOf(capitalized.GetProperty("schedules")[0], "depreciationAmount"));
        Assert.Equal(journalsBefore + 1, await JournalCountAsync());

        var journalId = Guid.Parse(capitalized.GetProperty("capitalizationJournalId").GetString()!);
        var journal = await GetAsync($"/api/v1/journals/{journalId}");
        Assert.Equal(1_200m, DecimalOf(journal, "totalDebit"));
        var debits = Debits(journal);
        var credits = Credits(journal);
        Assert.Equal(1_200m, debits[AssetAccounts.AssetCode]);
        Assert.Equal(1_200m, credits[AssetAccounts.CounterpartCode]);

        var doubleCap = await ExpectMessageAsync($"/api/v1/fixed-assets/{id}/capitalize", new
        {
            capitalizationDate = new DateOnly(2026, 1, 16),
            counterpartAccountId = accounts.Counterpart
        }, HttpStatusCode.Conflict);
        Assert.Contains("Draft", doubleCap);
        Assert.Equal(journalsBefore + 1, await JournalCountAsync());

        var scheduleId = ScheduleId(capitalized);
        var posted = await PostScheduleAsync(scheduleId);
        Assert.Equal("Active", posted.GetProperty("assetStatus").GetString());
        Assert.Equal(100m, DecimalOf(posted, "depreciationAmount"));
        var depreciationJournal = await GetAsync(
            $"/api/v1/journals/{posted.GetProperty("journalEntryId").GetString()}");
        Assert.Equal(100m, Debits(depreciationJournal)[AssetAccounts.ExpenseCode]);
        Assert.Equal(100m, Credits(depreciationJournal)[AssetAccounts.AccumulatedCode]);
        Assert.Equal(100m, DecimalOf(await GetAsync($"/api/v1/fixed-assets/{id}"),
            "accumulatedDepreciation"));
        Assert.Equal(1_100m, DecimalOf(await GetAsync($"/api/v1/fixed-assets/{id}"), "netBookValue"));

        var doublePost = await ExpectMessageAsync(
            $"/api/v1/fixed-assets/depreciation/{scheduleId}/post", null, HttpStatusCode.Conflict);
        Assert.Contains("sudah pernah diposting", doublePost);
        Assert.Equal(journalsBefore + 2, await JournalCountAsync());
    }

    [Fact]
    public async Task Capitalize_MenolakPeriodeTertutupDanAkunLawanTidakValid()
    {
        var accounts = await CreateAccountsAsync();
        var categoryId = await CreateCategoryAsync(accounts);
        var created = await CreateManualAssetAsync(accounts, categoryId,
            acquisitionDate: new DateOnly(2025, 10, 1));
        var id = IdOf(created);
        var closed = await ExpectMessageAsync($"/api/v1/fixed-assets/{id}/capitalize", new
        {
            capitalizationDate = new DateOnly(2025, 10, 15),
            counterpartAccountId = accounts.Counterpart
        }, HttpStatusCode.BadRequest);
        Assert.Contains("Open", closed);

        var wrongAccount = await ExpectMessageAsync($"/api/v1/fixed-assets/{id}/capitalize", new
        {
            capitalizationDate = new DateOnly(2026, 1, 15),
            counterpartAccountId = accounts.Asset
        }, HttpStatusCode.BadRequest);
        Assert.Contains("tidak boleh sama", wrongAccount);

        var header = await HeaderAccountIdAsync();
        var headerResult = await ExpectMessageAsync($"/api/v1/fixed-assets/{id}/capitalize", new
        {
            capitalizationDate = new DateOnly(2026, 1, 15),
            counterpartAccountId = header
        }, HttpStatusCode.BadRequest);
        Assert.Contains("header", headerResult);
    }

    [Fact]
    public async Task PurchaseInvoice_Source_MemakaiJurnalYangSamaDanTidakMembuatJurnalKedua()
    {
        var accounts = await CreateAccountsAsync();
        var categoryId = await CreateCategoryAsync(accounts);
        var supplierId = await CreateSupplierAsync("SUP-FA01", "PT Aset Pembelian", UtangCoa);
        var invoice = await CreatePurchaseInvoiceAsync(supplierId, new DateOnly(2026, 1, 10),
            [new { description = "Server", quantity = 1m, unit = (string?)null, unitPrice = 500m,
                discountAmount = 0m, accountId = accounts.Asset }],
            supplierInvoiceReference: "FA/INV/001");
        var invoiceId = IdOf(invoice);
        var postedInvoice = await PostPurchaseInvoiceAsync(invoiceId);
        var invoiceJournalId = Guid.Parse(postedInvoice.GetProperty("journalId").GetString()!);
        Assert.Equal(1, await JournalCountAsync());

        var purchaseLines = await GetAsync(
            $"/api/v1/fixed-assets/purchase-lines?search={postedInvoice.GetProperty("invoiceNumber").GetString()}");
        var line = ItemsOf(purchaseLines).Single();
        Assert.Equal(500m, DecimalOf(line, "allocatedNetAmount"));
        Assert.Equal(500m, DecimalOf(line, "remainingAmount"));
        var lineId = Guid.Parse(line.GetProperty("lineId").GetString()!);

        var created = await PostAndGetDataAsync("/api/v1/fixed-assets", new
        {
            assetName = "Server",
            categoryId,
            description = "Aset dari faktur",
            acquisitionDate = new DateOnly(2026, 1, 10),
            acquisitionCost = 500m,
            residualValue = 0m,
            usefulLifeMonths = 12,
            depreciationMethod = "StraightLine",
            assetAccountId = accounts.Asset,
            accumulatedDepreciationAccountId = (Guid?)null,
            depreciationExpenseAccountId = (Guid?)null,
            gainOnDisposalAccountId = (Guid?)null,
            lossOnDisposalAccountId = (Guid?)null,
            location = (string?)null,
            serialNumber = (string?)null,
            supplierReference = (string?)null,
            sourceType = "PurchaseInvoice",
            purchaseInvoiceLineId = lineId,
            capitalizationCounterpartAccountId = (Guid?)null
        }, HttpStatusCode.Created);
        var assetId = IdOf(created);
        Assert.Equal("PurchaseInvoice", created.GetProperty("sourceType").GetString());
        Assert.Equal(invoiceId, Guid.Parse(created.GetProperty("purchaseInvoiceId").GetString()!));

        var capitalized = await CapitalizeAsync(assetId, new DateOnly(2026, 1, 15));
        Assert.Equal(invoiceJournalId,
            Guid.Parse(capitalized.GetProperty("capitalizationJournalId").GetString()!));
        Assert.Equal(1, await JournalCountAsync()); // hanya jurnal faktur pembelian
        Assert.Equal(500m, DecimalOf(capitalized, "purchaseInvoiceLineNetAmount"));
        Assert.Equal(postedInvoice.GetProperty("invoiceNumber").GetString(),
            capitalized.GetProperty("purchaseInvoiceNumber").GetString());

        var reverseBlocked = await ExpectMessageAsync(
            $"/api/v1/purchases/invoices/{invoiceId}/reverse", new { reversalDate = (DateOnly?)null },
            HttpStatusCode.Conflict);
        Assert.Contains("dikapitalisasi", reverseBlocked);

        var second = await ExpectMessageAsync("/api/v1/fixed-assets", new
        {
            assetName = "Server kedua",
            categoryId,
            description = (string?)null,
            acquisitionDate = new DateOnly(2026, 1, 10),
            acquisitionCost = 1m,
            residualValue = 0m,
            usefulLifeMonths = 12,
            depreciationMethod = "StraightLine",
            assetAccountId = accounts.Asset,
            accumulatedDepreciationAccountId = (Guid?)null,
            depreciationExpenseAccountId = (Guid?)null,
            gainOnDisposalAccountId = (Guid?)null,
            lossOnDisposalAccountId = (Guid?)null,
            location = (string?)null,
            serialNumber = (string?)null,
            supplierReference = (string?)null,
            sourceType = "PurchaseInvoice",
            purchaseInvoiceLineId = lineId,
            capitalizationCounterpartAccountId = (Guid?)null
        }, HttpStatusCode.BadRequest);
        Assert.Contains("melebihi sisa", second);
    }

    [Fact]
    public async Task BatchPosting_MenyusutkanSampaiFullyDepreciatedDanMenolakDuplikasi()
    {
        var accounts = await CreateAccountsAsync();
        var categoryId = await CreateCategoryAsync(accounts);
        var created = await CreateManualAssetAsync(accounts, categoryId, cost: 1_000m, residual: 100m, life: 2);
        var id = IdOf(created);
        await CapitalizeAsync(id, new DateOnly(2026, 1, 15));

        var february = await PostAndGetDataAsync("/api/v1/fixed-assets/depreciation/post", new
        {
            year = 2026,
            month = 2,
            scheduleIds = (List<Guid>?)null
        });
        Assert.Equal(1, february.GetProperty("posted").GetArrayLength());
        Assert.Equal(450m, DecimalOf(february, "totalAmount"));
        var afterFebruary = await GetAsync($"/api/v1/fixed-assets/{id}");
        Assert.Equal("Active", afterFebruary.GetProperty("status").GetString());
        Assert.Equal(450m, DecimalOf(afterFebruary, "accumulatedDepreciation"));

        var march = await PostAndGetDataAsync("/api/v1/fixed-assets/depreciation/post", new
        {
            year = 2026,
            month = 3,
            scheduleIds = (List<Guid>?)null
        });
        Assert.Equal(1, march.GetProperty("posted").GetArrayLength());
        Assert.Equal("FullyDepreciated",
            march.GetProperty("posted")[0].GetProperty("assetStatus").GetString());
        var fully = await GetAsync($"/api/v1/fixed-assets/{id}");
        Assert.Equal("FullyDepreciated", fully.GetProperty("status").GetString());
        Assert.Equal(900m, DecimalOf(fully, "accumulatedDepreciation"));
        Assert.Equal(100m, DecimalOf(fully, "netBookValue"));

        var duplicate = await ExpectMessageAsync("/api/v1/fixed-assets/depreciation/post", new
        {
            year = 2026,
            month = 3,
            scheduleIds = (List<Guid>?)null
        }, HttpStatusCode.BadRequest);
        Assert.Contains("Tidak ada jadwal", duplicate);
        Assert.Equal(3, await JournalCountAsync());
    }

    [Fact]
    public async Task Disposal_Gain_MembuatJurnalSeimbangDanMenghentikanAset()
    {
        var accounts = await CreateAccountsAsync();
        var categoryId = await CreateCategoryAsync(accounts);
        var created = await CreateManualAssetAsync(accounts, categoryId, cost: 1_000m, residual: 100m, life: 2);
        var id = IdOf(created);
        await CapitalizeAsync(id, new DateOnly(2026, 1, 15));
        await PostAndGetDataAsync("/api/v1/fixed-assets/depreciation/post",
            new { year = 2026, month = 2, scheduleIds = (List<Guid>?)null });
        await PostAndGetDataAsync("/api/v1/fixed-assets/depreciation/post",
            new { year = 2026, month = 3, scheduleIds = (List<Guid>?)null });

        var disposal = await PostAndGetDataAsync($"/api/v1/fixed-assets/{id}/dispose", new
        {
            disposalDate = new DateOnly(2026, 3, 31),
            disposalType = "Sale",
            proceeds = 150m,
            proceedsAccountId = accounts.Proceeds,
            gainOnDisposalAccountId = (Guid?)null,
            lossOnDisposalAccountId = (Guid?)null,
            reason = "Dijual"
        }, HttpStatusCode.Created);
        Assert.Equal(150m, DecimalOf(disposal, "proceeds"));
        Assert.Equal(900m, DecimalOf(disposal, "accumulatedDepreciation"));
        Assert.Equal(100m, DecimalOf(disposal, "netBookValue"));
        Assert.Equal(50m, DecimalOf(disposal, "gainLoss"));
        Assert.Equal("Sale", disposal.GetProperty("disposalType").GetString());
        Assert.Equal(AssetAccounts.ProceedsCode,
            disposal.GetProperty("proceedsAccount").GetProperty("accountCode").GetString());

        var journal = await GetAsync(
            $"/api/v1/journals/{disposal.GetProperty("journalEntryId").GetString()}");
        Assert.Equal(1_050m, DecimalOf(journal, "totalDebit"));
        Assert.Equal(1_050m, DecimalOf(journal, "totalCredit"));
        Assert.Equal(150m, Debits(journal)[AssetAccounts.ProceedsCode]);
        Assert.Equal(900m, Debits(journal)[AssetAccounts.AccumulatedCode]);
        Assert.Equal(1_000m, Credits(journal)[AssetAccounts.AssetCode]);
        Assert.Equal(50m, Credits(journal)[AssetAccounts.GainCode]);

        var detail = await GetAsync($"/api/v1/fixed-assets/{id}");
        Assert.Equal("Disposed", detail.GetProperty("status").GetString());
        Assert.Equal("Sale", detail.GetProperty("disposal").GetProperty("disposalType").GetString());
        Assert.Equal(0, detail.GetProperty("unpostedDepreciationCount").GetInt32());
        var second = await ExpectMessageAsync($"/api/v1/fixed-assets/{id}/dispose", new
        {
            disposalDate = new DateOnly(2026, 3, 31),
            disposalType = "Sale",
            proceeds = 0m,
            proceedsAccountId = (Guid?)null,
            gainOnDisposalAccountId = (Guid?)null,
            lossOnDisposalAccountId = (Guid?)null,
            reason = (string?)null
        }, HttpStatusCode.Conflict);
        Assert.Contains("tidak dapat dilepas", second);
    }

    [Fact]
    public async Task Disposal_WriteOff_LossDanGuardPenyusutanBelumDiposting()
    {
        var accounts = await CreateAccountsAsync();
        var categoryId = await CreateCategoryAsync(accounts);
        var created = await CreateManualAssetAsync(accounts, categoryId, cost: 600m, life: 12);
        var id = IdOf(created);
        await CapitalizeAsync(id, new DateOnly(2026, 1, 15));

        var beforeCapitalization = await ExpectMessageAsync($"/api/v1/fixed-assets/{id}/dispose", new
        {
            disposalDate = new DateOnly(2026, 1, 10),
            disposalType = "WriteOff",
            proceeds = 0m,
            proceedsAccountId = (Guid?)null,
            gainOnDisposalAccountId = (Guid?)null,
            lossOnDisposalAccountId = (Guid?)null,
            reason = "Rusak"
        }, HttpStatusCode.BadRequest);
        Assert.Contains("sebelum tanggal kapitalisasi", beforeCapitalization);

        var guard = await ExpectMessageAsync($"/api/v1/fixed-assets/{id}/dispose", new
        {
            disposalDate = new DateOnly(2026, 3, 10),
            disposalType = "WriteOff",
            proceeds = 0m,
            proceedsAccountId = (Guid?)null,
            gainOnDisposalAccountId = (Guid?)null,
            lossOnDisposalAccountId = (Guid?)null,
            reason = "Rusak"
        }, HttpStatusCode.Conflict);
        Assert.Contains("belum diposting", guard);

        var february = await PostAndGetDataAsync("/api/v1/fixed-assets/depreciation/post",
            new { year = 2026, month = 2, scheduleIds = (List<Guid>?)null });
        Assert.Equal(1, february.GetProperty("posted").GetArrayLength());
        var disposal = await PostAndGetDataAsync($"/api/v1/fixed-assets/{id}/dispose", new
        {
            disposalDate = new DateOnly(2026, 3, 10),
            disposalType = "WriteOff",
            proceeds = 0m,
            proceedsAccountId = (Guid?)null,
            gainOnDisposalAccountId = (Guid?)null,
            lossOnDisposalAccountId = (Guid?)null,
            reason = "Rusak"
        }, HttpStatusCode.Created);
        Assert.Equal(-550m, DecimalOf(disposal, "gainLoss"));
        var journal = await GetAsync(
            $"/api/v1/journals/{disposal.GetProperty("journalEntryId").GetString()}");
        Assert.Equal(550m, Debits(journal)[AssetAccounts.LossCode]);
        Assert.Equal(50m, Debits(journal)[AssetAccounts.AccumulatedCode]);
        Assert.Equal(600m, Credits(journal)[AssetAccounts.AssetCode]);
    }

    [Fact]
    public async Task Reversal_KapitalisasiManual_MenukarJurnalDanMenghapusJadwal()
    {
        var accounts = await CreateAccountsAsync();
        var categoryId = await CreateCategoryAsync(accounts);
        var created = await CreateManualAssetAsync(accounts, categoryId);
        var id = IdOf(created);
        var capitalized = await CapitalizeAsync(id, new DateOnly(2026, 1, 15));
        var originalJournalId = Guid.Parse(capitalized.GetProperty("capitalizationJournalId").GetString()!);

        var reversed = await PostAndGetDataAsync($"/api/v1/fixed-assets/{id}/reverse", new
        {
            reversalDate = new DateOnly(2026, 2, 5)
        });
        Assert.Equal("Reversed", reversed.GetProperty("status").GetString());
        Assert.Equal(0, reversed.GetProperty("schedules").GetArrayLength());
        Assert.Equal(0, reversed.GetProperty("unpostedDepreciationCount").GetInt32());
        var reversalJournalId = Guid.Parse(reversed.GetProperty("reversalJournalId").GetString()!);
        var reversalJournal = await GetAsync($"/api/v1/journals/{reversalJournalId}");
        AssertJournalSides(reversalJournal, AssetAccounts.CounterpartCode, AssetAccounts.AssetCode, 1_200m);
        var original = await GetAsync($"/api/v1/journals/{originalJournalId}");
        Assert.Equal("Reversed", original.GetProperty("status").GetString());
        var dashboard = await GetAsync("/api/v1/fixed-assets/dashboard");
        Assert.Equal(1, dashboard.GetProperty("reversedCount").GetInt32());

        var again = await ExpectMessageAsync($"/api/v1/fixed-assets/{id}/reverse", new
        {
            reversalDate = new DateOnly(2026, 2, 6)
        }, HttpStatusCode.Conflict);
        Assert.Contains("aktif", again);
    }

    [Fact]
    public async Task Reports_RegisterDepreciationMovementsDanDisposalsKonsisten()
    {
        var accounts = await CreateAccountsAsync();
        var categoryId = await CreateCategoryAsync(accounts);
        var created = await CreateManualAssetAsync(accounts, categoryId, cost: 1_000m, residual: 100m, life: 2);
        var id = IdOf(created);
        await CapitalizeAsync(id, new DateOnly(2026, 1, 15));
        await PostAndGetDataAsync("/api/v1/fixed-assets/depreciation/post",
            new { year = 2026, month = 2, scheduleIds = (List<Guid>?)null });
        await PostAndGetDataAsync($"/api/v1/fixed-assets/{id}/dispose", new
        {
            disposalDate = new DateOnly(2026, 3, 31),
            disposalType = "Sale",
            proceeds = 100m,
            proceedsAccountId = accounts.Proceeds,
            gainOnDisposalAccountId = (Guid?)null,
            lossOnDisposalAccountId = (Guid?)null,
            reason = "Dijual rugi"
        }, HttpStatusCode.Created);

        var register = await GetAsync(
            "/api/v1/reports/fixed-assets?asOfDate=2026-03-31");
        Assert.Equal(1, register.GetProperty("items").GetArrayLength());
        Assert.Equal(1_000m, DecimalOf(register.GetProperty("totals"), "acquisitionCost"));
        Assert.Equal(450m, DecimalOf(register.GetProperty("totals"), "accumulatedDepreciation"));
        Assert.Equal(550m, DecimalOf(register.GetProperty("totals"), "netBookValue"));

        var afterDisposal = await GetAsync(
            "/api/v1/reports/fixed-assets?asOfDate=2026-04-30");
        Assert.Equal(0, afterDisposal.GetProperty("items").GetArrayLength());

        var depreciation = await GetAsync(
            "/api/v1/reports/depreciation?startDate=2026-01-01&endDate=2026-03-31");
        Assert.Equal(1, depreciation.GetProperty("items").GetArrayLength());
        Assert.Equal(450m, DecimalOf(depreciation.GetProperty("totals"), "postedDepreciation"));

        var movements = await GetAsync(
            "/api/v1/reports/asset-movements?startDate=2026-01-01&endDate=2026-03-31");
        var movement = movements.GetProperty("items")[0];
        Assert.Equal(1_000m, DecimalOf(movement, "additions"));
        Assert.Equal(1_000m, DecimalOf(movement, "disposals"));
        Assert.Equal(0m, DecimalOf(movement, "closingCost"));
        Assert.Equal(450m, DecimalOf(movement, "depreciation"));
        Assert.Equal(450m, DecimalOf(movement, "depreciationRemoved"));
        Assert.Equal(0m, DecimalOf(movement, "closingAccumulatedDepreciation"));
        Assert.Equal(0m, DecimalOf(movement, "netBookValue"));

        var disposals = await GetAsync(
            "/api/v1/reports/asset-disposals?startDate=2026-01-01&endDate=2026-03-31");
        Assert.Equal(1, disposals.GetProperty("count").GetInt32());
        Assert.Equal(100m, DecimalOf(disposals, "totalProceeds"));
        Assert.Equal(-450m, DecimalOf(disposals, "totalGainLoss"));

        var dashboard = await GetAsync("/api/v1/fixed-assets/dashboard");
        Assert.Equal(1, dashboard.GetProperty("disposedCount").GetInt32());
        Assert.Equal(1_000m, DecimalOf(dashboard, "totalAcquisitionCost"));
        Assert.Equal(550m, DecimalOf(dashboard, "totalNetBookValue"));
    }

    [Fact]
    public async Task AuthorizationDanCsrf_MutasiDilindungi()
    {
        using var anonList = await SendAnonAsync("/api/v1/fixed-assets", method: HttpMethod.Get);
        Assert.Equal(HttpStatusCode.Unauthorized, anonList.StatusCode);
        using var anonCreate = await SendAnonAsync("/api/v1/fixed-assets", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, anonCreate.StatusCode);

        var accounts = await CreateAccountsAsync();
        var categoryId = await CreateCategoryAsync(accounts);
        await LoginAsAsync(ViewerEmail);
        using var viewerList = await SendWithCsrfAsync("/api/v1/fixed-assets", method: HttpMethod.Get);
        Assert.Equal(HttpStatusCode.OK, viewerList.StatusCode);
        await ExpectStatusAsync("/api/v1/fixed-assets",
            ManualAssetPayload(categoryId, accounts.Counterpart), HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"/api/v1/fixed-assets/{Guid.NewGuid()}/capitalize", new { },
            HttpStatusCode.Forbidden);
        await ExpectStatusAsync("/api/v1/fixed-assets/depreciation/post",
            new { year = 2026, month = 2, scheduleIds = (List<Guid>?)null }, HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"/api/v1/fixed-assets/{Guid.NewGuid()}/dispose", new { },
            HttpStatusCode.Forbidden);

        await LoginAsAsync(AdminEmail);
        var csrf = await SendWithoutCsrfAsync("/api/v1/fixed-assets",
            ManualAssetPayload(categoryId, accounts.Counterpart));
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        using var csrfBody = JsonDocument.Parse(await csrf.Content.ReadAsStringAsync());
        Assert.Equal("CSRF_INVALID",
            csrfBody.RootElement.GetProperty("errors").GetProperty("code").GetString());

        await LoginAsAsync(AccountantEmail);
        var byAccountant = await PostAndGetDataAsync("/api/v1/fixed-assets",
            ManualAssetPayload(categoryId, accounts.Counterpart), HttpStatusCode.Created);
        Assert.Equal("Draft", byAccountant.GetProperty("status").GetString());
        await LoginAsAsync(AdminEmail);
    }
}
