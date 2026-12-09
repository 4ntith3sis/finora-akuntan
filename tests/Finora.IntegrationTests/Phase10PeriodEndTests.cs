using System.Net;
using System.Text.Json;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Finora.IntegrationTests;

/// <summary>
/// Uji end-to-end Phase 10: alur tutup buku bulanan, validasi backend, blocker/warning,
/// deteksi hasil basi, rollback atomik, penolakan posting periode tertutup, jurnal
/// penyesuaian, tutup tahun dengan jurnal penutup, dan pembukaan kembali dengan reversal.
/// </summary>
[Collection("finora-postgres")]
public sealed class Phase10PeriodEndTests : Phase7TestBase
{
    private static readonly DateOnly JanDate = new(2026, 1, 15);

    private static JsonElement ItemOf(JsonElement validation, string areaCode) =>
        validation.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("areaCode").GetString() == areaCode);

    [Fact]
    public async Task Validation_detects_bank_subledger_problems_and_invoice_draft_warning()
    {
        var periodId = await PeriodIdAsync("Januari 2026");
        await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/start");

        await WithDbAsync(async db =>
        {
            db.BankReconciliations.Add(new BankReconciliation
            {
                Id = Guid.NewGuid(), BankAccountId = BankAccountId,
                PeriodStart = new DateOnly(2026, 1, 1), PeriodEnd = new DateOnly(2026, 1, 31),
                OpeningBalance = 1_000m, ClosingBalance = 900m, Status = ReconciliationStatus.Completed,
                CompletedAt = DateTimeOffset.UtcNow,
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        });

        var customerId = await CreateCustomerAsync("CUS-VAL", "PT Validasi", PiutangCoa);
        var receivable = await PostNewReceivableAsync(customerId, 100m, JanDate);
        var supplierId = await CreateSupplierAsync("SUP-VAL", "PT Validasi", UtangCoa);
        var payable = await PostNewPayableAsync(supplierId, 100m, JanDate);
        await WithDbAsync(async db =>
        {
            await db.Receivables.Where(x => x.Id == IdOf(receivable))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.OriginalAmount, 99m)
                    .SetProperty(x => x.OutstandingAmount, 99m));
            await db.Payables.Where(x => x.Id == IdOf(payable))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.OriginalAmount, 99m)
                    .SetProperty(x => x.OutstandingAmount, 99m));
        });

        await CreateSalesInvoiceAsync(customerId, JanDate, new object[]
        {
            new { description = "Jasa validasi", quantity = 1m, unit = (string?)null, unitPrice = 50m,
                discountAmount = 0m, revenueAccountId = PendapatanCoa }
        });

        var validation = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/validate");
        Assert.Equal("Failed", validation.GetProperty("overallStatus").GetString());
        foreach (var area in new[] { "B", "C", "D" })
        {
            var item = ItemOf(validation, area);
            Assert.Equal("Failed", item.GetProperty("status").GetString());
            Assert.True(item.GetProperty("isBlocker").GetBoolean());
        }
        var salesPurchase = ItemOf(validation, "E");
        Assert.Equal("Warning", salesPurchase.GetProperty("status").GetString());
        Assert.False(salesPurchase.GetProperty("isBlocker").GetBoolean());
        Assert.Equal("Passed", ItemOf(validation, "A").GetProperty("status").GetString());
        Assert.Equal("Passed", ItemOf(validation, "F").GetProperty("status").GetString());
        Assert.Equal("Passed", ItemOf(validation, "G").GetProperty("status").GetString());
        Assert.Equal("Passed", ItemOf(validation, "H").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Validation_detects_fixed_asset_register_gl_reconciliation_difference()
    {
        var periodId = await PeriodIdAsync("Januari 2026");
        await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/start");

        var accounts = await WithDbAsync(async db =>
        {
            Guid Add(string code, string name, AccountType type, NormalBalance normal)
            {
                var id = Guid.NewGuid();
                db.Accounts.Add(new Account
                {
                    Id = id, AccountCode = code, AccountName = name, AccountType = type,
                    NormalBalance = normal, ParentAccountId = null, IsHeader = false,
                    IsActive = true, DisplayOrder = 0
                });
                return id;
            }
            var asset = Add("1395", "Peralatan Validasi", AccountType.Asset, NormalBalance.Debit);
            var accumulated = Add("1396", "Akumulasi Validasi", AccountType.Asset, NormalBalance.Debit);
            var expense = Add("5395", "Beban Penyusutan Validasi", AccountType.Expense, NormalBalance.Debit);
            var counterpart = Add("2395", "Utang Kapitalisasi Validasi", AccountType.Liability, NormalBalance.Credit);
            await db.SaveChangesAsync();
            return new { Asset = asset, Accumulated = accumulated, Expense = expense, Counterpart = counterpart };
        });
        var category = await PostAndGetDataAsync("/api/v1/fixed-assets/categories", new
        {
            categoryCode = "VAL", categoryName = "Validasi", description = "Kategori validasi",
            assetAccountId = accounts.Asset, accumulatedDepreciationAccountId = accounts.Accumulated,
            depreciationExpenseAccountId = accounts.Expense,
            gainOnDisposalAccountId = (Guid?)null, lossOnDisposalAccountId = (Guid?)null,
            defaultUsefulLifeMonths = 12, defaultDepreciationMethod = "StraightLine"
        }, HttpStatusCode.Created);
        var asset = await PostAndGetDataAsync("/api/v1/fixed-assets", new
        {
            assetName = "Laptop Validasi", categoryId = IdOf(category), description = "Aset validasi",
            acquisitionDate = new DateOnly(2026, 1, 10), acquisitionCost = 1_200m, residualValue = 0m,
            usefulLifeMonths = 12, depreciationMethod = "StraightLine",
            assetAccountId = (Guid?)null, accumulatedDepreciationAccountId = (Guid?)null,
            depreciationExpenseAccountId = (Guid?)null, gainOnDisposalAccountId = (Guid?)null,
            lossOnDisposalAccountId = (Guid?)null, location = "Jakarta", serialNumber = "VAL-001",
            supplierReference = "VAL-REF", sourceType = "Manual", purchaseInvoiceLineId = (Guid?)null,
            capitalizationCounterpartAccountId = accounts.Counterpart
        }, HttpStatusCode.Created);
        await PostAndGetDataAsync($"/api/v1/fixed-assets/{IdOf(asset)}/capitalize", new
        {
            capitalizationDate = JanDate, counterpartAccountId = (Guid?)null
        });
        await WithDbAsync(async db =>
            await db.FixedAssets.Where(x => x.Id == IdOf(asset))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.AcquisitionCost, 1_300m)));

        var validation = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/validate");
        Assert.Equal("Failed", validation.GetProperty("overallStatus").GetString());
        var fixedAssets = ItemOf(validation, "F");
        Assert.Equal("Failed", fixedAssets.GetProperty("status").GetString());
        Assert.True(fixedAssets.GetProperty("isBlocker").GetBoolean());
        Assert.Contains("tidak cocok", fixedAssets.GetProperty("actualValue").GetString());
        Assert.Contains("1395", fixedAssets.GetProperty("reference").GetString());
    }

    [Fact]
    public async Task Monthly_workflow_closes_reopens_and_recloses_without_losing_history()
    {
        var periodId = await PeriodIdAsync("Januari 2026");

        await ExpectStatusAsync($"/api/v1/period-end/{periodId}/close", null, HttpStatusCode.Conflict);
        var started = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/start");
        Assert.Equal("InProgress", StatusOf(started));

        var validation = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/validate");
        Assert.Equal("Passed", validation.GetProperty("overallStatus").GetString());
        Assert.Equal(8, validation.GetProperty("items").GetArrayLength());
        Assert.All(validation.GetProperty("items").EnumerateArray(),
            item => Assert.Equal("Passed", item.GetProperty("status").GetString()));

        var submitted = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/submit");
        Assert.Equal("ReadyForReview", StatusOf(submitted));
        var approved = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/approve");
        Assert.Equal("ReadyToClose", StatusOf(approved));
        var closed = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/close");
        Assert.Equal("Closed", StatusOf(closed));
        Assert.True(closed.GetProperty("isActive").GetBoolean());

        var periodStatus = await WithDbAsync(async db =>
            (await db.FiscalPeriods.AsNoTracking().SingleAsync(x => x.Id == periodId)).Status);
        Assert.Equal(FiscalPeriodStatus.Closed, periodStatus);
        Assert.True(await AuditCountAsync("PeriodEndStarted") >= 1);
        Assert.True(await AuditCountAsync("PeriodEndValidated") >= 2);
        Assert.True(await AuditCountAsync("PeriodEndSubmittedForReview") >= 1);
        Assert.True(await AuditCountAsync("PeriodEndApproved") >= 1);
        Assert.True(await AuditCountAsync("PeriodClosed") >= 1);

        await ExpectStatusAsync($"/api/v1/period-end/{periodId}/start", null, HttpStatusCode.Conflict);
        await ExpectMessageAsync($"/api/v1/period-end/{periodId}/reopen", new { reason = "   " },
            HttpStatusCode.BadRequest);
        var reopened = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/reopen",
            new { reason = "Koreksi jurnal setelah audit internal." });
        Assert.Equal("Reopened", StatusOf(reopened));
        Assert.False(reopened.GetProperty("isActive").GetBoolean());
        Assert.Equal("Koreksi jurnal setelah audit internal.",
            reopened.GetProperty("reopenReason").GetString());
        Assert.True(await AuditCountAsync("PeriodReopened") >= 1);
        periodStatus = await WithDbAsync(async db =>
            (await db.FiscalPeriods.AsNoTracking().SingleAsync(x => x.Id == periodId)).Status);
        Assert.Equal(FiscalPeriodStatus.Open, periodStatus);

        await StartValidateSubmitApproveAsync(periodId);
        var reclosed = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/close");
        Assert.Equal("Closed", StatusOf(reclosed));

        var history = await GetAsync($"/api/v1/period-end/history?type=PeriodEnd");
        Assert.True(history.GetProperty("total").GetInt32() >= 2);
        var rows = history.GetProperty("items").EnumerateArray()
            .Where(x => x.GetProperty("fiscalPeriodId").GetGuid() == periodId).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, x => x.GetProperty("status").GetString() == "Reopened");
        Assert.Contains(rows, x => x.GetProperty("status").GetString() == "Closed" &&
            x.GetProperty("isActive").GetBoolean());
    }

    [Fact]
    public async Task Workflow_enforces_stage_order_roles_and_csrf()
    {
        var periodId = await PeriodIdAsync("Februari 2026");

        await ExpectStatusAsync($"/api/v1/period-end/{periodId}/validate", null, HttpStatusCode.Conflict);
        await ExpectStatusAsync($"/api/v1/period-end/{periodId}/submit", null, HttpStatusCode.Conflict);
        await ExpectStatusAsync($"/api/v1/period-end/{periodId}/approve", null, HttpStatusCode.Conflict);
        await ExpectStatusAsync($"/api/v1/period-end/{periodId}/close", null, HttpStatusCode.Conflict);

        using (var noCsrf = await SendWithoutCsrfAsync($"/api/v1/period-end/{periodId}/start"))
            Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);

        await LoginAsAsync(ViewerEmail);
        await ExpectStatusAsync("/api/v1/period-end", null, HttpStatusCode.OK, HttpMethod.Get);
        await ExpectStatusAsync($"/api/v1/period-end/{periodId}/start", null, HttpStatusCode.Forbidden);

        await LoginAsAsync(AccountantEmail);
        var started = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/start");
        Assert.Equal("InProgress", StatusOf(started));
        var filtered = await GetAsync("/api/v1/period-end?status=InProgress");
        Assert.Equal(1, filtered.GetProperty("total").GetInt32());
        Assert.All(filtered.GetProperty("items").EnumerateArray(), item =>
            Assert.Equal("InProgress", item.GetProperty("workflowStatus").GetString()));
        await ExpectStatusAsync($"/api/v1/period-end/{periodId}/approve", null, HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"/api/v1/period-end/{periodId}/close", null, HttpStatusCode.Forbidden);
        await ExpectStatusAsync($"/api/v1/period-end/{periodId}/reopen", new { reason = "Tidak berwenang." },
            HttpStatusCode.Forbidden);

        await LoginAsAsync(AdminEmail);
        await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/validate");
        await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/submit");
        await ExpectStatusAsync($"/api/v1/period-end/{periodId}/close", null, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Failed_final_validation_rolls_back_close_and_leaves_period_open()
    {
        var periodId = await PeriodIdAsync("Maret 2026");
        await StartValidateSubmitApproveAsync(periodId);

        await AddPostedJournalAsync(periodId, new DateOnly(2026, 3, 10), KasCoa, PendapatanCoa,
            1000m, corruptLines: true);
        await ExpectStatusAsync($"/api/v1/period-end/{periodId}/close", null, HttpStatusCode.Conflict);

        await WithDbAsync(async db =>
        {
            var period = await db.FiscalPeriods.AsNoTracking().SingleAsync(x => x.Id == periodId);
            var workflow = await db.PeriodEndWorkflows.AsNoTracking().SingleAsync(x => x.FiscalPeriodId == periodId);
            Assert.Equal(FiscalPeriodStatus.Open, period.Status);
            Assert.Equal(PeriodEndStatus.ReadyToClose, workflow.Status);
            Assert.False(await db.PeriodEndClosings.AnyAsync(x => x.FiscalPeriodId == periodId));
            Assert.False(await db.PeriodEndValidations.AnyAsync(x => x.FiscalPeriodId == periodId && x.IsFinal));
        });
        Assert.Equal(0, await AuditCountAsync("PeriodClosed"));
    }

    [Fact]
    public async Task Validation_flags_blockers_and_detects_stale_results_before_submission()
    {
        var periodId = await PeriodIdAsync("Februari 2026");
        await AddPostedJournalAsync(periodId, new DateOnly(2026, 2, 10), KasCoa, PendapatanCoa,
            1000m, corruptLines: true);
        await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/start");
        var failed = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/validate");
        Assert.Equal("Failed", failed.GetProperty("overallStatus").GetString());
        Assert.Contains(failed.GetProperty("items").EnumerateArray(), x =>
            x.GetProperty("areaCode").GetString() == "A" &&
            x.GetProperty("status").GetString() == "Failed" &&
            x.GetProperty("isBlocker").GetBoolean());
        await ExpectStatusAsync($"/api/v1/period-end/{periodId}/submit", null, HttpStatusCode.Conflict);

        var cleanPeriodId = await PeriodIdAsync("Januari 2026");
        await PostAndGetDataAsync($"/api/v1/period-end/{cleanPeriodId}/start");
        var passed = await PostAndGetDataAsync($"/api/v1/period-end/{cleanPeriodId}/validate");
        Assert.Equal("Passed", passed.GetProperty("overallStatus").GetString());

        await AddDraftJournalAsync(cleanPeriodId, new DateOnly(2026, 1, 10), 300m);
        var detail = await GetAsync($"/api/v1/period-end/{cleanPeriodId}");
        Assert.True(detail.GetProperty("isValidationStale").GetBoolean());
        Assert.True(detail.GetProperty("latestValidation").GetProperty("isStale").GetBoolean());
        var staleMessage = await ExpectMessageAsync($"/api/v1/period-end/{cleanPeriodId}/submit", null,
            HttpStatusCode.Conflict);
        Assert.Contains("validasi", staleMessage.ToLowerInvariant());

        var warned = await PostAndGetDataAsync($"/api/v1/period-end/{cleanPeriodId}/validate");
        Assert.Equal("Warning", warned.GetProperty("overallStatus").GetString());
        var submitted = await PostAndGetDataAsync($"/api/v1/period-end/{cleanPeriodId}/submit");
        Assert.Equal("ReadyForReview", StatusOf(submitted));
        var approved = await PostAndGetDataAsync($"/api/v1/period-end/{cleanPeriodId}/approve");
        Assert.Equal("ReadyToClose", StatusOf(approved));
        Assert.Equal("Closed",
            StatusOf(await PostAndGetDataAsync($"/api/v1/period-end/{cleanPeriodId}/close")));
    }

    [Fact]
    public async Task Concurrent_close_requests_create_exactly_one_active_closing()
    {
        var periodId = await PeriodIdAsync("Februari 2026");
        await StartValidateSubmitApproveAsync(periodId);

        var responses = await Task.WhenAll(
            SendWithCsrfAsync($"/api/v1/period-end/{periodId}/close"),
            SendWithCsrfAsync($"/api/v1/period-end/{periodId}/close"));
        try
        {
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict);
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        await WithDbAsync(async db =>
        {
            Assert.Equal(1, await db.PeriodEndClosings.CountAsync(x =>
                x.FiscalPeriodId == periodId && x.ClosingType == ClosingType.PeriodEnd && x.IsActive));
            Assert.Equal(1, await db.PeriodEndWorkflows.CountAsync(x =>
                x.FiscalPeriodId == periodId && x.Status == PeriodEndStatus.Closed));
            Assert.Equal(FiscalPeriodStatus.Closed, (await db.FiscalPeriods.AsNoTracking()
                .SingleAsync(x => x.Id == periodId)).Status);
        });
    }

    [Fact]
    public async Task Posting_waits_for_close_and_is_rejected_after_period_row_lock_release()
    {
        var periodId = await PeriodIdAsync("Februari 2026");
        await StartValidateSubmitApproveAsync(periodId);

        var lockAcquired = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLock = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lockTask = Task.Run(() => WithDbAsync(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.FiscalPeriods.FromSqlInterpolated(
                    $"SELECT * FROM \"FiscalPeriods\" WHERE \"Id\" = {periodId} FOR UPDATE")
                .AsNoTracking().ToListAsync();
            lockAcquired.SetResult(true);
            await releaseLock.Task;
            await transaction.RollbackAsync();
        }));

        try
        {
            await lockAcquired.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var closeTask = SendWithCsrfAsync($"/api/v1/period-end/{periodId}/close");
            // Biarkan close mengantre pada row lock periode sebelum posting mencoba masuk.
            await Task.Delay(400);
            var postTask = Task.Run(() => WithDbAsync(async db =>
            {
                db.JournalEntries.Add(BuildJournal(periodId, new DateOnly(2026, 2, 10),
                    KasCoa, PendapatanCoa, 700m, DateTimeOffset.UtcNow));
                await db.SaveChangesAsync();
            }));
            await Task.Delay(400);
            releaseLock.SetResult(true);
            await lockTask;

            using var closeResponse = await closeTask;
            Assert.Equal(HttpStatusCode.OK, closeResponse.StatusCode);
            await Assert.ThrowsAsync<DbUpdateException>(async () => await postTask);
        }
        finally
        {
            releaseLock.TrySetResult(true);
        }

        await WithDbAsync(async db =>
        {
            Assert.Equal(FiscalPeriodStatus.Closed, (await db.FiscalPeriods.AsNoTracking()
                .SingleAsync(x => x.Id == periodId)).Status);
            Assert.False(await db.JournalEntries.AnyAsync(x =>
                x.FiscalPeriodId == periodId && x.Status == JournalStatus.Posted &&
                x.Description == "Data uji tutup buku" && x.TotalDebit == 700m));
        });
    }

    [Fact]
    public async Task Concurrent_validation_requests_are_serialized_and_keep_a_stable_latest_snapshot()
    {
        var periodId = await PeriodIdAsync("Februari 2026");
        await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/start");

        var responses = await Task.WhenAll(
            SendWithCsrfAsync($"/api/v1/period-end/{periodId}/validate"),
            SendWithCsrfAsync($"/api/v1/period-end/{periodId}/validate"));
        try
        {
            Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            var first = await ReadDataAsync(responses[0]);
            var second = await ReadDataAsync(responses[1]);
            Assert.NotEqual(first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        var detail = await GetAsync($"/api/v1/period-end/{periodId}");
        Assert.False(detail.GetProperty("isValidationStale").GetBoolean());
        Assert.Equal("InProgress", detail.GetProperty("workflow").GetProperty("status").GetString());
        await WithDbAsync(async db =>
        {
            Assert.Equal(2, await db.PeriodEndValidations.CountAsync(x => x.FiscalPeriodId == periodId));
            var workflow = await db.PeriodEndWorkflows.AsNoTracking().SingleAsync(x => x.FiscalPeriodId == periodId);
            Assert.NotNull(workflow.LastValidationId);
            Assert.True(await db.PeriodEndValidations.AnyAsync(x => x.Id == workflow.LastValidationId));
        });
    }

    [Fact]
    public async Task Concurrent_year_end_close_requests_create_one_closing_and_one_closing_journal()
    {
        var annualId = await AnnualIdAsync(2026);
        var retainedEarningsId = await AccountIdAsync("3001");
        await AddPostedJournalAsync(annualId, JanDate, KasCoa, PendapatanCoa, 1000m);
        await CloseMonthlyPeriodsAsync(annualId);
        await PostAndGetDataAsync("/api/v1/year-end/settings",
            new { retainedEarningsAccountId = retainedEarningsId }, HttpStatusCode.OK, HttpMethod.Put);
        await PostAndGetDataAsync($"/api/v1/year-end/{annualId}/start");
        await PostAndGetDataAsync($"/api/v1/year-end/{annualId}/validate");
        await PostAndGetDataAsync($"/api/v1/year-end/{annualId}/submit");
        await PostAndGetDataAsync($"/api/v1/year-end/{annualId}/approve");

        var responses = await Task.WhenAll(
            SendWithCsrfAsync($"/api/v1/year-end/{annualId}/close"),
            SendWithCsrfAsync($"/api/v1/year-end/{annualId}/close"));
        try
        {
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.OK);
            Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict);
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        await WithDbAsync(async db =>
        {
            var closing = await db.PeriodEndClosings.AsNoTracking().SingleAsync(x =>
                x.FiscalPeriodId == annualId && x.ClosingType == ClosingType.YearEnd && x.IsActive);
            Assert.NotNull(closing.ClosingJournalId);
            Assert.Equal(1, await db.JournalEntries.CountAsync(x => x.Id == closing.ClosingJournalId));
            Assert.Equal(1, await db.PeriodEndWorkflows.CountAsync(x =>
                x.FiscalPeriodId == annualId && x.Status == PeriodEndStatus.Closed));
            Assert.Equal(FiscalPeriodStatus.Closed, (await db.FiscalPeriods.AsNoTracking()
                .SingleAsync(x => x.Id == annualId)).Status);
        });
        Assert.Equal(1, await AuditCountAsync("ClosingJournalCreated"));
    }

    [Fact]
    public async Task Reopen_and_new_transaction_race_leaves_a_consistent_open_period()
    {
        var periodId = await PeriodIdAsync("Januari 2026");
        await StartValidateSubmitApproveAsync(periodId);
        await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/close");

        var journal = await PostAndGetDataAsync("/api/v1/journals", new
        {
            journalDate = JanDate,
            description = "Transaksi setelah reopen",
            referenceNumber = (string?)null,
            fiscalPeriodId = periodId,
            lines = new object[]
            {
                new { accountId = KasCoa, description = "Kas", debit = 125m, credit = 0m },
                new { accountId = PendapatanCoa, description = "Pendapatan", debit = 0m, credit = 125m }
            }
        }, HttpStatusCode.Created);
        var journalId = IdOf(journal);

        var reopenTask = SendWithCsrfAsync($"/api/v1/period-end/{periodId}/reopen",
            new { reason = "Koreksi bersamaan dengan transaksi baru." });
        var postTask = SendWithCsrfAsync($"/api/v1/journals/{journalId}/post");
        var responses = await Task.WhenAll(reopenTask, postTask);
        var postStatus = responses[1].StatusCode;
        try
        {
            Assert.Equal(HttpStatusCode.OK, responses[0].StatusCode);
            Assert.True(postStatus is HttpStatusCode.OK or HttpStatusCode.BadRequest or
                HttpStatusCode.Conflict, $"posting status tidak terduga: {postStatus}");
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        var detail = await GetAsync($"/api/v1/period-end/{periodId}");
        Assert.Equal("Reopened", detail.GetProperty("workflow").GetProperty("status").GetString());
        var stored = await GetAsync($"/api/v1/journals/{journalId}");
        Assert.Contains(stored.GetProperty("status").GetString(), new[] { "Draft", "Posted" });
        if (postStatus == HttpStatusCode.OK)
            Assert.Equal("Posted", stored.GetProperty("status").GetString());
        else
            Assert.Equal("Draft", stored.GetProperty("status").GetString());
        Assert.Equal(FiscalPeriodStatus.Open, await WithDbAsync(async db =>
            (await db.FiscalPeriods.AsNoTracking().SingleAsync(x => x.Id == periodId)).Status));
    }

    [Fact]
    public async Task Closed_period_rejects_posted_journals_and_cash_posting()
    {
        var periodId = await PeriodIdAsync("Januari 2026");
        await StartValidateSubmitApproveAsync(periodId);
        await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/close");

        await Assert.ThrowsAsync<DbUpdateException>(() => WithDbAsync(async db =>
        {
            var entry = BuildJournal(periodId, JanDate, KasCoa, PendapatanCoa, 500m, DateTimeOffset.UtcNow);
            db.JournalEntries.Add(entry);
            await db.SaveChangesAsync();
        }));

        var receipt = await CreateCashReceiptAsync(250m, JanDate, PendapatanCoa);
        await ExpectStatusAsync($"/api/v1/cash/transactions/{IdOf(receipt)}/post", null,
            HttpStatusCode.BadRequest);

        var journal = await PostAndGetDataAsync("/api/v1/journals", new
        {
            journalDate = JanDate,
            description = "Jurnal setelah periode ditutup",
            referenceNumber = (string?)null,
            fiscalPeriodId = periodId,
            lines = new object[]
            {
                new { accountId = KasCoa, description = "Kas", debit = 200m, credit = 0m },
                new { accountId = PendapatanCoa, description = "Pendapatan", debit = 0m, credit = 200m }
            }
        }, HttpStatusCode.Created);
        using (var response = await SendWithCsrfAsync($"/api/v1/journals/{IdOf(journal)}/post"))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Adjustment_journal_uses_general_journal_draft_then_posted_lifecycle()
    {
        var periodId = await PeriodIdAsync("Januari 2026");
        await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/start");
        var journalsBefore = await JournalCountAsync();
        var missingReference = await ExpectMessageAsync($"/api/v1/period-end/{periodId}/adjustments", new
        {
            journalDate = new DateOnly(2026, 1, 31),
            description = "Penyesuaian tanpa referensi",
            referenceNumber = (string?)null,
            notes = (string?)null,
            lines = new object[]
            {
                new { accountId = BebanListrikCoa, description = "Beban listrik", debit = 150m, credit = 0m },
                new { accountId = KasCoa, description = "Kas", debit = 0m, credit = 150m }
            }
        }, HttpStatusCode.BadRequest);
        Assert.Contains("Referensi", missingReference);
        var unbalanced = await ExpectMessageAsync($"/api/v1/period-end/{periodId}/adjustments", new
        {
            journalDate = new DateOnly(2026, 1, 31),
            description = "Penyesuaian tidak seimbang",
            referenceNumber = "ADJ-UNBALANCED",
            notes = (string?)null,
            lines = new object[]
            {
                new { accountId = BebanListrikCoa, description = "Beban listrik", debit = 150m, credit = 0m },
                new { accountId = KasCoa, description = "Kas", debit = 0m, credit = 100m }
            }
        }, HttpStatusCode.BadRequest);
        Assert.Contains("harus sama", unbalanced);
        Assert.Equal(journalsBefore, await JournalCountAsync());

        var adjustment = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/adjustments", new
        {
            journalDate = new DateOnly(2026, 1, 31),
            description = "Penyesuaian beban listrik akhir periode",
            referenceNumber = "ADJ-001",
            notes = "Koreksi tagihan listrik Desember.",
            lines = new object[]
            {
                new { accountId = BebanListrikCoa, description = "Beban listrik", debit = 150m, credit = 0m },
                new { accountId = KasCoa, description = "Kas", debit = 0m, credit = 150m }
            }
        }, HttpStatusCode.Created);
        Assert.Equal("Draft", adjustment.GetProperty("status").GetString());
        var journalId = adjustment.GetProperty("journalEntryId").GetGuid();

        var posted = await PostAndGetDataAsync($"/api/v1/journals/{journalId}/post");
        Assert.Equal("Posted", posted.GetProperty("status").GetString());
        var list = await GetAsync($"/api/v1/period-end/{periodId}/adjustments");
        Assert.Contains(list.EnumerateArray(), x => x.GetProperty("journalEntryId").GetGuid() == journalId &&
            x.GetProperty("status").GetString() == "Posted");

        var validation = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/validate");
        Assert.Equal("Passed", validation.GetProperty("overallStatus").GetString());
        Assert.True(await AuditCountAsync("AdjustmentJournalCreated") >= 1);
        Assert.True(await AuditCountAsync("JournalCreated") >= 1);
    }

    [Fact]
    public async Task Year_end_closes_revenue_and_expense_into_configured_equity_and_reopen_reverses_it()
    {
        var annualId = await AnnualIdAsync(2026);
        var retainedEarningsId = await AccountIdAsync("3001");
        await AddPostedJournalAsync(annualId, JanDate, KasCoa, PendapatanCoa, 1000m);
        await AddPostedJournalAsync(annualId, JanDate, BebanCoa, KasCoa, 400m);
        await CloseMonthlyPeriodsAsync(annualId);

        var saved = await PostAndGetDataAsync("/api/v1/year-end/settings",
            new { retainedEarningsAccountId = retainedEarningsId }, HttpStatusCode.OK, HttpMethod.Put);
        Assert.True(saved.GetProperty("isConfigured").GetBoolean());

        var started = await PostAndGetDataAsync($"/api/v1/year-end/{annualId}/start");
        Assert.Equal("InProgress", StatusOf(started));
        var validation = await PostAndGetDataAsync($"/api/v1/year-end/{annualId}/validate");
        Assert.Equal("Passed", validation.GetProperty("overallStatus").GetString());
        Assert.Equal(10, validation.GetProperty("items").GetArrayLength());
        Assert.Contains(validation.GetProperty("items").EnumerateArray(), x =>
            x.GetProperty("areaCode").GetString() == "Y" &&
            x.GetProperty("status").GetString() == "Passed");
        Assert.Contains(validation.GetProperty("items").EnumerateArray(), x =>
            x.GetProperty("areaCode").GetString() == "Z" &&
            x.GetProperty("status").GetString() == "Passed");
        await PostAndGetDataAsync($"/api/v1/year-end/{annualId}/submit");
        await PostAndGetDataAsync($"/api/v1/year-end/{annualId}/approve");

        var closed = await PostAndGetDataAsync($"/api/v1/year-end/{annualId}/close");
        Assert.Equal("YearEnd", closed.GetProperty("closingType").GetString());
        Assert.Equal("Closed", StatusOf(closed));
        var closingJournal = closed.GetProperty("closingJournal");
        Assert.NotEqual(JsonValueKind.Null, closingJournal.ValueKind);
        var closingJournalId = closingJournal.GetProperty("id").GetGuid();
        var journal = await GetAsync($"/api/v1/journals/{closingJournalId}");
        Assert.Equal(1000m, journal.GetProperty("totalDebit").GetDecimal());
        Assert.Equal(1000m, journal.GetProperty("totalCredit").GetDecimal());
        var lines = journal.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(3, lines.Count);
        Assert.Contains(lines, x => x.GetProperty("accountCode").GetString() == "4001" &&
            x.GetProperty("debit").GetDecimal() == 1000m);
        Assert.Contains(lines, x => x.GetProperty("accountCode").GetString() == "5001" &&
            x.GetProperty("credit").GetDecimal() == 400m);
        Assert.Contains(lines, x => x.GetProperty("accountCode").GetString() == "3001" &&
            x.GetProperty("credit").GetDecimal() == 600m);
        Assert.True(await AuditCountAsync("ClosingJournalCreated") >= 1);
        Assert.True(await AuditCountAsync("YearEndValidated") >= 1);
        Assert.True(await AuditCountAsync("YearEndClosed") >= 1);

        var report = await GetAsync($"/api/v1/year-end/{annualId}/report");
        Assert.Equal(600m, report.GetProperty("profit").GetProperty("netProfit").GetDecimal());
        Assert.Equal("Closed", report.GetProperty("closing").GetProperty("status").GetString());

        await ExpectMessageAsync($"/api/v1/year-end/{annualId}/reopen", new { reason = "" },
            HttpStatusCode.BadRequest);
        var reopened = await PostAndGetDataAsync($"/api/v1/year-end/{annualId}/reopen",
            new { reason = "Audit menemukan jurnal terlewat." });
        Assert.Equal("Reopened", StatusOf(reopened));
        var reversal = reopened.GetProperty("reversalJournal");
        Assert.NotEqual(JsonValueKind.Null, reversal.ValueKind);
        var original = await GetAsync($"/api/v1/journals/{closingJournalId}");
        Assert.Equal("Reversed", original.GetProperty("status").GetString());
        var reversalJournal = await GetAsync($"/api/v1/journals/{reversal.GetProperty("id").GetGuid()}");
        Assert.Equal("Posted", reversalJournal.GetProperty("status").GetString());
        Assert.Equal(1000m, reversalJournal.GetProperty("totalDebit").GetDecimal());
        Assert.Equal(1000m, reversalJournal.GetProperty("totalCredit").GetDecimal());

        var reportAfterReopen = await GetAsync($"/api/v1/year-end/{annualId}/report");
        Assert.Equal(600m, reportAfterReopen.GetProperty("profit").GetProperty("netProfit").GetDecimal());
        Assert.Equal("Reopened", reportAfterReopen.GetProperty("closing").GetProperty("status").GetString());
        Assert.True(reportAfterReopen.GetProperty("history").GetArrayLength() >= 1);
        Assert.Equal(FiscalPeriodStatus.Open, await WithDbAsync(async db =>
            (await db.FiscalPeriods.AsNoTracking().SingleAsync(x => x.Id == annualId)).Status));
        Assert.True(await AuditCountAsync("PeriodReopened") >= 1);
    }

    [Fact]
    public async Task Year_end_loss_debits_configured_equity_and_reports_negative_profit()
    {
        var annualId = await AnnualIdAsync(2026);
        var retainedEarningsId = await AccountIdAsync("3001");
        await AddPostedJournalAsync(annualId, JanDate, KasCoa, PendapatanCoa, 300m);
        await AddPostedJournalAsync(annualId, JanDate, BebanCoa, KasCoa, 1_000m);
        await CloseMonthlyPeriodsAsync(annualId);
        await PostAndGetDataAsync("/api/v1/year-end/settings",
            new { retainedEarningsAccountId = retainedEarningsId }, HttpStatusCode.OK, HttpMethod.Put);
        await PostAndGetDataAsync($"/api/v1/year-end/{annualId}/start");
        await PostAndGetDataAsync($"/api/v1/year-end/{annualId}/validate");
        await PostAndGetDataAsync($"/api/v1/year-end/{annualId}/submit");
        await PostAndGetDataAsync($"/api/v1/year-end/{annualId}/approve");

        var closed = await PostAndGetDataAsync($"/api/v1/year-end/{annualId}/close");
        var closingJournal = closed.GetProperty("closingJournal");
        var journal = await GetAsync($"/api/v1/journals/{closingJournal.GetProperty("id").GetGuid()}");
        Assert.Equal(1_000m, journal.GetProperty("totalDebit").GetDecimal());
        Assert.Equal(1_000m, journal.GetProperty("totalCredit").GetDecimal());
        var lines = journal.GetProperty("lines").EnumerateArray().ToList();
        Assert.Contains(lines, x => x.GetProperty("accountCode").GetString() == "4001" &&
            x.GetProperty("debit").GetDecimal() == 300m);
        Assert.Contains(lines, x => x.GetProperty("accountCode").GetString() == "5001" &&
            x.GetProperty("credit").GetDecimal() == 1_000m);
        Assert.Contains(lines, x => x.GetProperty("accountCode").GetString() == "3001" &&
            x.GetProperty("debit").GetDecimal() == 700m);
        var report = await GetAsync($"/api/v1/year-end/{annualId}/report");
        Assert.Equal(-700m, report.GetProperty("profit").GetProperty("netProfit").GetDecimal());
    }

    // ---------- helpers ----------

    private async Task StartValidateSubmitApproveAsync(Guid periodId)
    {
        var started = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/start");
        Assert.Equal("InProgress", StatusOf(started));
        var validation = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/validate");
        Assert.NotEqual("Failed", validation.GetProperty("overallStatus").GetString());
        var submitted = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/submit");
        Assert.Equal("ReadyForReview", StatusOf(submitted));
        var approved = await PostAndGetDataAsync($"/api/v1/period-end/{periodId}/approve");
        Assert.Equal("ReadyToClose", StatusOf(approved));
    }

    private async Task<Guid> PeriodIdAsync(string name) => await WithDbAsync(async db =>
        await db.FiscalPeriods.AsNoTracking().Where(x => x.Name == name).Select(x => x.Id).SingleAsync());

    private async Task<Guid> AnnualIdAsync(int year) => await WithDbAsync(async db =>
        await db.FiscalPeriods.AsNoTracking().Where(x => x.PeriodType == FiscalPeriodType.Annual &&
            x.StartDate.Year == year).Select(x => x.Id).SingleAsync());

    private async Task<Guid> AccountIdAsync(string code) => await WithDbAsync(async db =>
        await db.Accounts.AsNoTracking().Where(x => x.AccountCode == code).Select(x => x.Id).SingleAsync());

    private async Task CloseMonthlyPeriodsAsync(Guid annualId) => await WithDbAsync(async db =>
    {
        await db.FiscalPeriods.Where(x => x.PeriodType == FiscalPeriodType.Monthly &&
                x.ParentPeriodId == annualId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Status, FiscalPeriodStatus.Closed));
    });

    private async Task<Guid> AddPostedJournalAsync(Guid periodId, DateOnly date, Guid debitAccountId,
        Guid creditAccountId, decimal amount, bool corruptLines = false) => await WithDbAsync(async db =>
    {
        var now = DateTimeOffset.UtcNow;
        var entry = BuildJournal(periodId, date, debitAccountId, creditAccountId, amount, now, corruptLines);
        db.JournalEntries.Add(entry);
        await db.SaveChangesAsync();
        return entry.Id;
    });

    private async Task<Guid> AddDraftJournalAsync(Guid periodId, DateOnly date, decimal amount) =>
        await WithDbAsync(async db =>
        {
            var entry = BuildJournal(periodId, date, KasCoa, PendapatanCoa, amount, DateTimeOffset.UtcNow);
            entry.Status = JournalStatus.Draft;
            entry.PostedAt = null;
            entry.PostedBy = null;
            db.JournalEntries.Add(entry);
            await db.SaveChangesAsync();
            return entry.Id;
        });

    private static JournalEntry BuildJournal(Guid periodId, DateOnly date, Guid debitAccountId,
        Guid creditAccountId, decimal amount, DateTimeOffset now, bool corruptLines = false)
    {
        var id = Guid.NewGuid();
        return new JournalEntry
        {
            Id = id,
            JournalNumber = $"JV-{date.Year}-{Random.Shared.Next(100000, 999999):D6}",
            JournalDate = date,
            Description = corruptLines ? "Data uji tidak seimbang" : "Data uji tutup buku",
            Status = JournalStatus.Posted,
            TotalDebit = amount,
            TotalCredit = amount,
            FiscalPeriodId = periodId,
            PostedAt = now,
            Lines =
            [
                new JournalLine
                {
                    Id = Guid.NewGuid(), JournalEntryId = id, AccountId = debitAccountId,
                    Description = "Debit", Debit = corruptLines ? amount + 500m : amount, Credit = 0m,
                    LineNumber = 1
                },
                new JournalLine
                {
                    Id = Guid.NewGuid(), JournalEntryId = id, AccountId = creditAccountId,
                    Description = "Kredit", Debit = 0m, Credit = amount, LineNumber = 2
                }
            ]
        };
    }
}
