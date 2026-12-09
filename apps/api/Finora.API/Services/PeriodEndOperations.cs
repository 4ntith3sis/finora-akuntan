using System.Data;
using Finora.API.Contracts;
using Finora.Domain;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Finora.API.Services;

public sealed class PeriodEndOperationException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

/// <summary>
/// Operasi tulis tutup buku Phase 10. Seluruh perubahan status, snapshot validasi, riwayat,
/// jurnal penutup, audit, dan status FiscalPeriod dilakukan dalam satu transaksi database
/// dengan lock baris periode. Tidak ada endpoint yang menulis langsung ke saldo akun.
/// </summary>
public sealed class PeriodEndOperations(FinoraDbContext db, PeriodEndValidationService validator,
    AuditWriter audit)
{
    public static PeriodEndPeriodDto MapPeriod(FiscalPeriod period) =>
        new(period.Id, period.Name, period.StartDate, period.EndDate, period.Status, period.PeriodType,
            period.ParentPeriodId);

    public async Task<FiscalPeriod> FindPeriodAsync(Guid id, CancellationToken ct) =>
        await db.FiscalPeriods.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct)
        ?? throw new PeriodEndOperationException(404, "Periode fiskal tidak ditemukan.");

    // ---------- workflow ----------

    public async Task<PeriodEndWorkflow> StartAsync(Guid periodId, Guid? userId, HttpContext http, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var period = await LockPeriodAsync(periodId, ct);
        if (period.Status == FiscalPeriodStatus.Closed)
            throw new PeriodEndOperationException(409, "Periode fiskal sudah ditutup.");
        var workflow = await EnsureWorkflowAsync(period, ct);
        var issue = workflow.Status is PeriodEndStatus.NotStarted or PeriodEndStatus.Reopened
            ? PeriodEndRules.ValidateTransition(workflow.Status, PeriodEndStatus.InProgress)
            : $"Tutup buku tidak dapat dimulai dari status {PeriodEndRules.StatusLabel(workflow.Status)}.";
        if (issue is not null) throw new PeriodEndOperationException(409, issue);
        if (workflow.Status == PeriodEndStatus.NotStarted)
        {
            workflow.StartedBy = userId;
            workflow.StartedAt = DateTimeOffset.UtcNow;
        }
        workflow.Status = PeriodEndStatus.InProgress;
        audit.Add(userId, "PeriodEndStarted", "FiscalPeriod", period.Id.ToString(),
            $"Tutup buku dimulai untuk {period.Name}.", http);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return workflow;
    }

    public async Task<(PeriodEndValidation Validation, PeriodEndWorkflow Workflow)> ValidateAsync(Guid periodId,
        Guid? userId, HttpContext http, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var period = await LockPeriodAsync(periodId, ct);
        var workflow = await EnsureWorkflowAsync(period, ct);
        if (workflow.Status != PeriodEndStatus.InProgress)
            throw new PeriodEndOperationException(409,
                $"Validasi hanya dapat dijalankan saat status Sedang berjalan (saat ini {PeriodEndRules.StatusLabel(workflow.Status)}).");
        var validation = await AddValidationAsync(period, period.PeriodType == FiscalPeriodType.Annual, false, userId, ct);
        workflow.LastValidationId = validation.Id;
        workflow.LastValidationHash = validation.DataHash;
        workflow.LastValidatedAt = validation.RunAt;
        audit.Add(userId, "PeriodEndValidated", "FiscalPeriod", period.Id.ToString(),
            $"Validasi tutup buku {period.Name}: {PeriodEndRules.OverallLabel(validation.OverallStatus)}.", http);
        if (period.PeriodType == FiscalPeriodType.Annual)
            audit.Add(userId, "YearEndValidated", "FiscalPeriod", period.Id.ToString(),
                $"Validasi tutup tahun {period.Name}: {PeriodEndRules.OverallLabel(validation.OverallStatus)}.", http);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (validation, workflow);
    }

    public async Task<PeriodEndWorkflow> SubmitAsync(Guid periodId, Guid? userId, HttpContext http, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var period = await LockPeriodAsync(periodId, ct);
        var workflow = await EnsureWorkflowAsync(period, ct);
        var issue = PeriodEndRules.ValidateTransition(workflow.Status, PeriodEndStatus.ReadyForReview);
        if (issue is not null) throw new PeriodEndOperationException(409, issue);
        var latest = await LatestValidAsync(period, workflow, ct);
        if (latest.OverallStatus == PeriodValidationOverallStatus.Failed)
            throw new PeriodEndOperationException(409, "Validasi masih memiliki blocker yang gagal.");
        workflow.Status = PeriodEndStatus.ReadyForReview;
        workflow.SubmittedBy = userId;
        workflow.SubmittedAt = DateTimeOffset.UtcNow;
        audit.Add(userId, "PeriodEndSubmittedForReview", "FiscalPeriod", period.Id.ToString(),
            $"Tutup buku {period.Name} diajukan untuk review.", http);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return workflow;
    }

    public async Task<PeriodEndWorkflow> ApproveAsync(Guid periodId, Guid? userId, HttpContext http, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var period = await LockPeriodAsync(periodId, ct);
        var workflow = await EnsureWorkflowAsync(period, ct);
        var issue = PeriodEndRules.ValidateTransition(workflow.Status, PeriodEndStatus.ReadyToClose);
        if (issue is not null) throw new PeriodEndOperationException(409, issue);
        var latest = await LatestValidAsync(period, workflow, ct);
        if (latest.OverallStatus == PeriodValidationOverallStatus.Failed)
            throw new PeriodEndOperationException(409, "Validasi masih memiliki blocker yang gagal.");
        workflow.Status = PeriodEndStatus.ReadyToClose;
        workflow.ApprovedBy = userId;
        workflow.ApprovedAt = DateTimeOffset.UtcNow;
        audit.Add(userId, "PeriodEndApproved", "FiscalPeriod", period.Id.ToString(),
            $"Tutup buku {period.Name} disetujui dan siap ditutup.", http);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return workflow;
    }

    public async Task<PeriodEndClosing> ClosePeriodAsync(Guid periodId, Guid? userId, HttpContext http,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var period = await LockPeriodAsync(periodId, ct);
        if (period.PeriodType != FiscalPeriodType.Monthly)
            throw new PeriodEndOperationException(409, "Gunakan endpoint tutup tahun untuk periode tahunan.");
        var workflow = await EnsureWorkflowAsync(period, ct);
        if (workflow.Status != PeriodEndStatus.ReadyToClose)
            throw new PeriodEndOperationException(409, "Periode hanya dapat ditutup dari status Siap ditutup.");
        var active = await db.PeriodEndClosings.AsNoTracking()
            .Where(x => x.FiscalPeriodId == period.Id && x.ClosingType == ClosingType.PeriodEnd && x.IsActive)
            .FirstOrDefaultAsync(ct);
        if (active is not null)
            throw new PeriodEndOperationException(409, "Periode ini sudah memiliki penutupan aktif.");

        var final = await AddValidationAsync(period, false, true, userId, ct);
        if (!PeriodEndRules.CanClose(final.OverallStatus))
            throw new PeriodEndOperationException(409,
                $"Validasi final gagal: {final.FailedCount} blocker. Perbaiki data sebelum menutup periode.");
        var now = DateTimeOffset.UtcNow;
        workflow.LastValidationId = final.Id;
        workflow.LastValidationHash = final.DataHash;
        workflow.LastValidatedAt = final.RunAt;
        workflow.Status = PeriodEndStatus.Closed;
        workflow.ClosedBy = userId;
        workflow.ClosedAt = now;
        period.Status = FiscalPeriodStatus.Closed;
        var closing = new PeriodEndClosing
        {
            Id = Guid.NewGuid(),
            FiscalPeriodId = period.Id,
            ClosingType = ClosingType.PeriodEnd,
            Status = ClosingRecordStatus.Closed,
            IsActive = true,
            FinalValidationId = final.Id,
            ClosedBy = userId,
            ClosedAt = now,
            Notes = "Penutupan periode bulanan."
        };
        db.PeriodEndClosings.Add(closing);
        audit.Add(userId, "PeriodEndValidated", "FiscalPeriod", period.Id.ToString(),
            $"Validasi final tutup buku {period.Name}: {PeriodEndRules.OverallLabel(final.OverallStatus)}.", http);
        audit.Add(userId, "PeriodClosed", "PeriodEndClosing", closing.Id.ToString(),
            $"Periode {period.Name} ditutup.", http);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return closing;
    }

    public async Task<PeriodEndClosing> CloseYearEndAsync(Guid periodId, Guid? userId, HttpContext http,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var period = await LockPeriodAsync(periodId, ct);
        if (period.PeriodType != FiscalPeriodType.Annual)
            throw new PeriodEndOperationException(409, "Periode ini bukan tahun fiskal tahunan.");
        await LockMonthlyPeriodsAsync(period, ct);
        var workflow = await EnsureWorkflowAsync(period, ct);
        if (workflow.Status != PeriodEndStatus.ReadyToClose)
            throw new PeriodEndOperationException(409, "Tahun fiskal hanya dapat ditutup dari status Siap ditutup.");
        var active = await db.PeriodEndClosings.AsNoTracking()
            .Where(x => x.FiscalPeriodId == period.Id && x.ClosingType == ClosingType.YearEnd && x.IsActive)
            .FirstOrDefaultAsync(ct);
        if (active is not null)
            throw new PeriodEndOperationException(409, "Tahun fiskal ini sudah memiliki penutupan aktif.");

        var final = await AddValidationAsync(period, true, true, userId, ct);
        if (!PeriodEndRules.CanClose(final.OverallStatus))
            throw new PeriodEndOperationException(409,
                $"Validasi final tutup tahun gagal: {final.FailedCount} blocker. Perbaiki data terlebih dahulu.");
        var setting = await db.YearEndClosingSettings.Include(x => x.RetainedEarningsAccount)
            .FirstOrDefaultAsync(ct);
        var accountError = setting is null ? "Akun penutup belum dikonfigurasi." :
            PeriodEndRules.ValidateClosingAccount(setting.RetainedEarningsAccount);
        if (accountError is not null) throw new PeriodEndOperationException(409, accountError);
        var profit = await validator.ComputeProfitAsync(period, ct);
        var now = DateTimeOffset.UtcNow;
        JournalEntry? closingJournal = null;
        if (profit.Lines.Count > 0)
        {
            var lines = new List<(Guid AccountId, decimal Debit, decimal Credit, string? Description)>();
            foreach (var line in profit.Lines)
            {
                var amount = Math.Abs(line.SignedBalance);
                if (line.AccountType == AccountType.Revenue)
                    lines.Add((line.AccountId, line.SignedBalance > 0m ? amount : 0m,
                        line.SignedBalance < 0m ? amount : 0m, $"Penutupan {line.AccountCode} — {line.AccountName}"));
                else
                    lines.Add((line.AccountId, line.SignedBalance < 0m ? amount : 0m,
                        line.SignedBalance > 0m ? amount : 0m, $"Penutupan {line.AccountCode} — {line.AccountName}"));
            }
            if (profit.NetProfit > 0m)
                lines.Add((setting!.RetainedEarningsAccountId, 0m, profit.NetProfit,
                    $"Laba tahun berjalan ke {setting.RetainedEarningsAccount!.AccountCode}"));
            else if (profit.NetProfit < 0m)
                lines.Add((setting!.RetainedEarningsAccountId, Math.Abs(profit.NetProfit), 0m,
                    $"Rugi tahun berjalan ke {setting.RetainedEarningsAccount!.AccountCode}"));
            if (lines.Count >= 2 && lines.Sum(x => x.Debit) > 0m && lines.Sum(x => x.Debit) == lines.Sum(x => x.Credit))
            {
                var number = JournalRules.FormatNumber(period.EndDate.Year,
                    await CashBankPosting.AllocateJournalNumberAsync(db, period.EndDate.Year, now, ct));
                closingJournal = CashBankPosting.BuildPostedJournal(number, period.EndDate,
                    $"Jurnal penutup tahun fiskal {period.Name}", $"YEAR-END-{period.EndDate.Year}", period.Id,
                    userId, now, lines);
                db.JournalEntries.Add(closingJournal);
                audit.Add(userId, "ClosingJournalCreated", "JournalEntry", closingJournal.Id.ToString(),
                    $"Jurnal penutup {closingJournal.JournalNumber} dibuat untuk {period.Name}.", http);
            }
        }

        workflow.LastValidationId = final.Id;
        workflow.LastValidationHash = final.DataHash;
        workflow.LastValidatedAt = final.RunAt;
        workflow.Status = PeriodEndStatus.Closed;
        workflow.ClosedBy = userId;
        workflow.ClosedAt = now;
        var closing = new PeriodEndClosing
        {
            Id = Guid.NewGuid(),
            FiscalPeriodId = period.Id,
            ClosingType = ClosingType.YearEnd,
            Status = ClosingRecordStatus.Closed,
            IsActive = true,
            FinalValidationId = final.Id,
            ClosingJournalId = closingJournal?.Id,
            ClosedBy = userId,
            ClosedAt = now,
            Notes = "Penutupan tahun fiskal."
        };
        db.PeriodEndClosings.Add(closing);
        audit.Add(userId, "YearEndValidated", "FiscalPeriod", period.Id.ToString(),
            $"Validasi final tutup tahun {period.Name}: {PeriodEndRules.OverallLabel(final.OverallStatus)}.", http);
        audit.Add(userId, "YearEndClosed", "PeriodEndClosing", closing.Id.ToString(),
            $"Tahun fiskal {period.Name} ditutup.", http);
        audit.Add(userId, "PeriodClosed", "FiscalPeriod", period.Id.ToString(),
            $"FiscalPeriod tahunan {period.Name} ditutup.", http);
        // Jurnal penutup harus tersimpan saat periode masih Open agar trigger database
        // tidak menolaknya. Penutupan FiscalPeriod dilakukan pada save kedua di dalam
        // transaksi yang sama sehingga operasi tetap atomik.
        await db.SaveChangesAsync(ct);
        period.Status = FiscalPeriodStatus.Closed;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return closing;
    }

    public async Task<PeriodEndClosing> ReopenPeriodAsync(Guid periodId, string reason, Guid? userId,
        HttpContext http, CancellationToken ct)
    {
        var reasonError = PeriodEndRules.ValidateReopenReason(reason);
        if (reasonError is not null) throw new PeriodEndOperationException(400, reasonError);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var period = await LockPeriodAsync(periodId, ct);
        var workflow = await EnsureWorkflowAsync(period, ct);
        if (workflow.Status != PeriodEndStatus.Closed)
            throw new PeriodEndOperationException(409, "Hanya periode berstatus Ditutup yang dapat dibuka kembali.");
        var closing = await db.PeriodEndClosings
            .FirstOrDefaultAsync(x => x.FiscalPeriodId == period.Id && x.ClosingType == ClosingType.PeriodEnd &&
                x.IsActive, ct)
            ?? throw new PeriodEndOperationException(409, "Riwayat penutupan aktif tidak ditemukan.");
        var now = DateTimeOffset.UtcNow;
        closing.Status = ClosingRecordStatus.Reopened;
        closing.IsActive = false;
        closing.ReopenedBy = userId;
        closing.ReopenedAt = now;
        closing.ReopenReason = reason.Trim();
        period.Status = FiscalPeriodStatus.Open;
        workflow.Status = PeriodEndStatus.Reopened;
        audit.Add(userId, "PeriodReopened", "PeriodEndClosing", closing.Id.ToString(),
            $"Periode {period.Name} dibuka kembali. Alasan: {reason.Trim()}", http);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return closing;
    }

    public async Task<PeriodEndClosing> ReopenYearEndAsync(Guid periodId, string reason, Guid? userId,
        HttpContext http, CancellationToken ct)
    {
        var reasonError = PeriodEndRules.ValidateReopenReason(reason);
        if (reasonError is not null) throw new PeriodEndOperationException(400, reasonError);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var period = await LockPeriodAsync(periodId, ct);
        if (period.PeriodType != FiscalPeriodType.Annual)
            throw new PeriodEndOperationException(409, "Periode ini bukan tahun fiskal tahunan.");
        var workflow = await EnsureWorkflowAsync(period, ct);
        if (workflow.Status != PeriodEndStatus.Closed)
            throw new PeriodEndOperationException(409, "Hanya tahun fiskal berstatus Ditutup yang dapat dibuka kembali.");
        var closing = await db.PeriodEndClosings
            .Include(x => x.ClosingJournal!).ThenInclude(x => x.Lines)
            .FirstOrDefaultAsync(x => x.FiscalPeriodId == period.Id && x.ClosingType == ClosingType.YearEnd &&
                x.IsActive, ct)
            ?? throw new PeriodEndOperationException(409, "Riwayat penutupan tahunan aktif tidak ditemukan.");
        var now = DateTimeOffset.UtcNow;
        period.Status = FiscalPeriodStatus.Open;
        // Simpan status Open lebih dulu di dalam transaksi agar trigger jurnal Posted melihat periode terbuka.
        await db.SaveChangesAsync(ct);

        JournalEntry? reversal = null;
        if (closing.ClosingJournal is { Status: JournalStatus.Posted } original)
        {
            var number = JournalRules.FormatNumber(period.EndDate.Year,
                await CashBankPosting.AllocateJournalNumberAsync(db, period.EndDate.Year, now, ct));
            reversal = CashBankPosting.BuildReversalJournal(number, original, period.EndDate, period.Id, userId, now);
            db.JournalEntries.Add(reversal);
            original.Status = JournalStatus.Reversed;
            original.ReversedBy = userId;
            original.ReversedAt = now;
            audit.Add(userId, "JournalReversed", "JournalEntry", original.Id.ToString(),
                $"Jurnal penutup {original.JournalNumber} dibalik oleh {reversal.JournalNumber}.", http);
        }

        closing.Status = ClosingRecordStatus.Reopened;
        closing.IsActive = false;
        closing.ReopenedBy = userId;
        closing.ReopenedAt = now;
        closing.ReopenReason = reason.Trim();
        closing.ReversalJournalId = reversal?.Id;
        workflow.Status = PeriodEndStatus.Reopened;
        audit.Add(userId, "PeriodReopened", "PeriodEndClosing", closing.Id.ToString(),
            $"Tahun fiskal {period.Name} dibuka kembali. Alasan: {reason.Trim()}", http);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return closing;
    }

    // ---------- adjustment ----------

    public async Task<PeriodEndAdjustment> CreateAdjustmentAsync(Guid periodId, PeriodEndAdjustmentRequest request,
        Guid? userId, HttpContext http, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Description) || request.Description.Trim().Length < 3)
            throw new PeriodEndOperationException(400, "Deskripsi jurnal penyesuaian wajib diisi minimal 3 karakter.");
        if (request.Description.Trim().Length > 500)
            throw new PeriodEndOperationException(400, "Deskripsi jurnal penyesuaian maksimal 500 karakter.");
        if (string.IsNullOrWhiteSpace(request.ReferenceNumber))
            throw new PeriodEndOperationException(400, "Referensi jurnal penyesuaian wajib diisi.");
        if (request.ReferenceNumber.Trim().Length > 100)
            throw new PeriodEndOperationException(400, "Referensi jurnal penyesuaian maksimal 100 karakter.");
        if (request.Lines is null || request.Lines.Count < 2)
            throw new PeriodEndOperationException(400, "Jurnal penyesuaian minimal memiliki dua baris.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var period = await LockPeriodAsync(periodId, ct);
        if (period.Status == FiscalPeriodStatus.Closed)
            throw new PeriodEndOperationException(409, "Periode sudah ditutup; jurnal penyesuaian tidak dapat dibuat.");
        var dateError = JournalRules.ValidateDateWithinPeriod(request.JournalDate, period.StartDate, period.EndDate);
        if (dateError is not null) throw new PeriodEndOperationException(400, dateError);
        var accounts = await db.Accounts.AsNoTracking()
            .Where(x => request.Lines.Select(l => l.AccountId).Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var lineEntities = new List<JournalLine>();
        var totalDebit = 0m;
        var totalCredit = 0m;
        for (var i = 0; i < request.Lines.Count; i++)
        {
            var line = request.Lines[i];
            var amountError = JournalRules.ValidateLineAmount(line.Debit, line.Credit, i + 1);
            if (amountError is not null) throw new PeriodEndOperationException(400, amountError);
            if (!accounts.TryGetValue(line.AccountId, out var account))
                throw new PeriodEndOperationException(400, $"Baris {i + 1}: akun tidak ditemukan.");
            if (!account.IsActive || account.IsHeader)
                throw new PeriodEndOperationException(400, $"Baris {i + 1}: akun harus aktif dan bukan header.");
            totalDebit += line.Debit;
            totalCredit += line.Credit;
            lineEntities.Add(new JournalLine
            {
                Id = Guid.NewGuid(), AccountId = line.AccountId,
                Description = string.IsNullOrWhiteSpace(line.Description) ? null : line.Description.Trim(),
                Debit = line.Debit, Credit = line.Credit, LineNumber = i + 1
            });
        }
        var balanceError = JournalRules.ValidateForPosting(request.Lines.Count, totalDebit, totalCredit);
        if (balanceError is not null) throw new PeriodEndOperationException(400, balanceError);
        var now = DateTimeOffset.UtcNow;
        var number = JournalRules.FormatNumber(request.JournalDate.Year,
            await CashBankPosting.AllocateJournalNumberAsync(db, request.JournalDate.Year, now, ct));
        var journal = new JournalEntry
        {
            Id = Guid.NewGuid(),
            JournalNumber = number,
            JournalDate = request.JournalDate,
            Description = request.Description.Trim(),
            ReferenceNumber = request.ReferenceNumber.Trim(),
            Status = JournalStatus.Draft,
            TotalDebit = totalDebit,
            TotalCredit = totalCredit,
            FiscalPeriodId = period.Id,
            CreatedBy = userId,
            Lines = lineEntities
        };
        db.JournalEntries.Add(journal);
        var adjustment = new PeriodEndAdjustment
        {
            Id = Guid.NewGuid(), FiscalPeriodId = period.Id, JournalEntryId = journal.Id,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(), CreatedBy = userId
        };
        db.PeriodEndAdjustments.Add(adjustment);
        audit.Add(userId, "JournalCreated", "JournalEntry", journal.Id.ToString(),
            $"Jurnal penyesuaian {journal.JournalNumber} dibuat sebagai Draft.", http);
        audit.Add(userId, "AdjustmentJournalCreated", "PeriodEndAdjustment", adjustment.Id.ToString(),
            $"Penyesuaian {journal.JournalNumber} ditambahkan ke tutup buku {period.Name}.", http);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return adjustment;
    }

    // ---------- mapping ----------

    public async Task<PeriodEndWorkflowDto> MapWorkflowAsync(PeriodEndWorkflow? workflow, CancellationToken ct)
    {
        if (workflow is null)
            return new PeriodEndWorkflowDto(null, PeriodEndStatus.NotStarted, null, null, null, null, null, null,
                null, null, null, null, null, null, null, null);
        var names = await CashBankPosting.LoadUserNamesAsync(db,
            new[] { workflow.StartedBy, workflow.SubmittedBy, workflow.ApprovedBy, workflow.ClosedBy }, ct);
        return new PeriodEndWorkflowDto(workflow.Id, workflow.Status, workflow.StartedBy,
            CashBankPosting.NameOf(names, workflow.StartedBy), workflow.StartedAt, workflow.SubmittedBy,
            CashBankPosting.NameOf(names, workflow.SubmittedBy), workflow.SubmittedAt, workflow.ApprovedBy,
            CashBankPosting.NameOf(names, workflow.ApprovedBy), workflow.ApprovedAt, workflow.ClosedBy,
            CashBankPosting.NameOf(names, workflow.ClosedBy), workflow.ClosedAt, workflow.LastValidationId,
            workflow.LastValidatedAt);
    }

    public async Task<PeriodEndValidationDto> MapValidationAsync(PeriodEndValidation validation,
        bool isStale, CancellationToken ct)
    {
        var names = await CashBankPosting.LoadUserNamesAsync(db, new[] { validation.RunBy }, ct);
        var items = validation.Items.Count > 0
            ? validation.Items.ToList()
            : await db.PeriodEndChecklistResults.AsNoTracking()
                .Where(x => x.ValidationId == validation.Id).ToListAsync(ct);
        return new PeriodEndValidationDto(validation.Id, validation.FiscalPeriodId, validation.IsYearEnd,
            validation.IsFinal, validation.OverallStatus, validation.PassedCount, validation.WarningCount,
            validation.FailedCount, validation.DataHash, validation.RunBy,
            CashBankPosting.NameOf(names, validation.RunBy), validation.RunAt, isStale,
            items.OrderBy(x => x.SortOrder).Select(x => new PeriodEndChecklistItemDto(x.AreaCode, x.AreaName,
                x.Status, x.IsBlocker, x.ActualValue, x.ExpectedValue, x.Difference, x.Message, x.Reference,
                x.SortOrder, x.EvaluatedAt)).ToList());
    }

    public async Task<PeriodEndValidationSummaryDto> MapValidationSummaryAsync(PeriodEndValidation validation,
        bool isStale, CancellationToken ct)
    {
        var names = await CashBankPosting.LoadUserNamesAsync(db, new[] { validation.RunBy }, ct);
        return new PeriodEndValidationSummaryDto(validation.Id, validation.IsYearEnd, validation.IsFinal,
            validation.OverallStatus, validation.PassedCount, validation.WarningCount, validation.FailedCount,
            validation.DataHash, validation.RunBy, CashBankPosting.NameOf(names, validation.RunBy), validation.RunAt,
            isStale);
    }

    public async Task<PeriodEndClosingDto> MapClosingAsync(PeriodEndClosing closing, CancellationToken ct)
    {
        PeriodEndValidation? final = closing.FinalValidationId is Guid finalId
            ? await db.PeriodEndValidations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == finalId, ct)
            : null;
        var closingJournal = closing.ClosingJournal ?? (closing.ClosingJournalId is Guid cj
            ? await db.JournalEntries.AsNoTracking().FirstOrDefaultAsync(x => x.Id == cj, ct) : null);
        var reversalJournal = closing.ReversalJournal ?? (closing.ReversalJournalId is Guid rj
            ? await db.JournalEntries.AsNoTracking().FirstOrDefaultAsync(x => x.Id == rj, ct) : null);
        var names = await CashBankPosting.LoadUserNamesAsync(db,
            new[] { closing.ClosedBy, closing.ReopenedBy }, ct);
        var periodName = closing.FiscalPeriod?.Name ?? await db.FiscalPeriods.AsNoTracking()
            .Where(x => x.Id == closing.FiscalPeriodId).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? string.Empty;
        return new PeriodEndClosingDto(closing.Id, closing.FiscalPeriodId, periodName, closing.ClosingType,
            closing.Status, closing.IsActive, closing.FinalValidationId, final?.OverallStatus,
            ToJournalRef(closingJournal), ToJournalRef(reversalJournal),
            CashBankPosting.NameOf(names, closing.ClosedBy), closing.ClosedAt,
            CashBankPosting.NameOf(names, closing.ReopenedBy), closing.ReopenedAt, closing.ReopenReason,
            closing.Notes);
    }

    public async Task<PeriodEndAdjustmentDto> MapAdjustmentAsync(PeriodEndAdjustment adjustment, CancellationToken ct)
    {
        var journal = adjustment.JournalEntry ?? await db.JournalEntries.AsNoTracking()
            .FirstAsync(x => x.Id == adjustment.JournalEntryId, ct);
        var names = await CashBankPosting.LoadUserNamesAsync(db, new[] { adjustment.CreatedBy }, ct);
        return new PeriodEndAdjustmentDto(adjustment.Id, journal.Id, journal.JournalNumber, journal.JournalDate,
            journal.Description, journal.Status, journal.TotalDebit, journal.TotalCredit, adjustment.Notes,
            CashBankPosting.NameOf(names, adjustment.CreatedBy), adjustment.CreatedAt);
    }

    public static PeriodEndJournalRefDto? ToJournalRef(JournalEntry? journal) => journal is null
        ? null
        : new PeriodEndJournalRefDto(journal.Id, journal.JournalNumber, journal.JournalDate, journal.Description,
            journal.Status, journal.TotalDebit, journal.TotalCredit);

    public async Task<bool> IsStaleAsync(PeriodEndValidation validation, FiscalPeriod period, bool isYearEnd,
        CancellationToken ct)
    {
        var current = await validator.ComputeAsync(period, isYearEnd, ct);
        return !string.Equals(current.DataHash, validation.DataHash, StringComparison.Ordinal);
    }

    public async Task<YearEndSettingDto> GetYearEndSettingAsync(CancellationToken ct)
    {
        var setting = await db.YearEndClosingSettings.AsNoTracking()
            .Include(x => x.RetainedEarningsAccount).FirstOrDefaultAsync(ct);
        if (setting is null)
            return new YearEndSettingDto(null, null, null, null, false, "Akun penutup belum dikonfigurasi.");
        var error = PeriodEndRules.ValidateClosingAccount(setting.RetainedEarningsAccount);
        return new YearEndSettingDto(setting.Id, setting.RetainedEarningsAccountId,
            setting.RetainedEarningsAccount?.AccountCode, setting.RetainedEarningsAccount?.AccountName,
            error is null, error);
    }

    public async Task<YearEndSettingDto> SaveYearEndSettingAsync(Guid accountId, Guid? userId, HttpContext http,
        CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == accountId, ct);
        var error = PeriodEndRules.ValidateClosingAccount(account);
        if (error is not null) throw new PeriodEndOperationException(400, error);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var setting = await db.YearEndClosingSettings.FirstOrDefaultAsync(ct);
        if (setting is null)
        {
            setting = new YearEndClosingSetting
            {
                Id = PeriodEndRules.DefaultYearEndSettingId,
                RetainedEarningsAccountId = accountId,
                CreatedBy = userId,
                UpdatedBy = userId
            };
            db.YearEndClosingSettings.Add(setting);
        }
        else
        {
            setting.RetainedEarningsAccountId = accountId;
            setting.UpdatedBy = userId;
        }
        audit.Add(userId, "YearEndSettingUpdated", "YearEndClosingSetting", setting.Id.ToString(),
            $"Akun penutup tahunan diatur ke {account!.AccountCode} — {account.AccountName}.", http);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return await GetYearEndSettingAsync(ct);
    }

    // ---------- internal ----------

    private async Task<FiscalPeriod> LockPeriodAsync(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({"period-end:" + id}))", ct);
        return await db.FiscalPeriods.FromSqlInterpolated(
                $"SELECT * FROM \"FiscalPeriods\" WHERE \"Id\" = {id} FOR UPDATE")
            .SingleOrDefaultAsync(ct) ?? throw new PeriodEndOperationException(404, "Periode fiskal tidak ditemukan.");
    }

    private async Task LockMonthlyPeriodsAsync(FiscalPeriod annual, CancellationToken ct)
    {
        var ids = await db.FiscalPeriods.AsNoTracking()
            .Where(x => x.PeriodType == FiscalPeriodType.Monthly &&
                x.StartDate >= annual.StartDate && x.EndDate <= annual.EndDate)
            .OrderBy(x => x.StartDate).Select(x => x.Id).ToListAsync(ct);
        foreach (var id in ids)
        {
            await db.FiscalPeriods.FromSqlInterpolated(
                    $"SELECT * FROM \"FiscalPeriods\" WHERE \"Id\" = {id} FOR UPDATE")
                .AsNoTracking().ToListAsync(ct);
        }
    }

    private async Task<PeriodEndWorkflow> EnsureWorkflowAsync(FiscalPeriod period, CancellationToken ct)
    {
        var workflow = await db.PeriodEndWorkflows.FirstOrDefaultAsync(x => x.FiscalPeriodId == period.Id, ct);
        if (workflow is not null) return workflow;
        workflow = new PeriodEndWorkflow { Id = Guid.NewGuid(), FiscalPeriodId = period.Id };
        db.PeriodEndWorkflows.Add(workflow);
        return workflow;
    }

    private async Task<PeriodEndValidation> AddValidationAsync(FiscalPeriod period, bool isYearEnd, bool isFinal,
        Guid? userId, CancellationToken ct)
    {
        var run = await validator.ComputeAsync(period, isYearEnd, ct);
        var now = DateTimeOffset.UtcNow;
        var validation = new PeriodEndValidation
        {
            Id = Guid.NewGuid(),
            FiscalPeriodId = period.Id,
            IsYearEnd = isYearEnd,
            IsFinal = isFinal,
            OverallStatus = run.OverallStatus,
            PassedCount = run.Items.Count(x => x.Status == PeriodChecklistStatus.Passed),
            WarningCount = run.Items.Count(x => x.Status == PeriodChecklistStatus.Warning),
            FailedCount = run.Items.Count(x => x.Status == PeriodChecklistStatus.Failed),
            DataHash = run.DataHash,
            RunBy = userId,
            RunAt = now
        };
        foreach (var item in run.Items)
        {
            validation.Items.Add(new PeriodEndChecklistResult
            {
                Id = Guid.NewGuid(),
                ValidationId = validation.Id,
                AreaCode = item.AreaCode,
                AreaName = item.AreaName,
                Status = item.Status,
                IsBlocker = item.IsBlocker,
                ActualValue = item.ActualValue,
                ExpectedValue = item.ExpectedValue,
                Difference = item.Difference,
                Message = item.Message,
                Reference = item.Reference,
                SortOrder = item.SortOrder,
                EvaluatedAt = now
            });
        }
        db.PeriodEndValidations.Add(validation);
        return validation;
    }

    private async Task<PeriodEndValidation> LatestValidAsync(FiscalPeriod period, PeriodEndWorkflow workflow,
        CancellationToken ct)
    {
        if (workflow.LastValidationId is not Guid id)
            throw new PeriodEndOperationException(409, "Jalankan validasi sebelum melanjutkan.");
        var validation = await db.PeriodEndValidations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new PeriodEndOperationException(409, "Snapshot validasi terakhir tidak ditemukan.");
        if (await IsStaleAsync(validation, period, period.PeriodType == FiscalPeriodType.Annual, ct))
            throw new PeriodEndOperationException(409,
                "Data berubah setelah validasi terakhir. Jalankan ulang validasi sebelum melanjutkan.");
        return validation;
    }
}
