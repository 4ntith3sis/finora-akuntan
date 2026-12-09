using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;

namespace Finora.API.Services;

public sealed class AuditWriter(FinoraDbContext db)
{
    private static readonly HashSet<string> AllowedActions = new(StringComparer.Ordinal)
    {
        "LoginSucceeded", "LoginFailed", "Logout", "UserCreated", "UserUpdated", "UserStatusChanged", "UserRolesChanged",
        "CompanyCreated", "CompanyUpdated", "AccountCreated", "AccountUpdated", "AccountActivated", "AccountDeactivated", "CoaTemplateInitialized",
        "FiscalPeriodCreated", "FiscalPeriodUpdated", "FiscalPeriodGenerated", "FiscalPeriodOpened", "FiscalPeriodClosed",
        "JournalCreated", "JournalUpdated", "JournalDeleted", "JournalPosted", "JournalReversed",
        "FinancialNoteCreated", "FinancialNoteUpdated", "FinancialNoteDeleted",
        "CashAccountCreated", "CashAccountUpdated",
        "CashTransactionCreated", "CashTransactionUpdated", "CashTransactionDeleted",
        "CashTransactionPosted", "CashTransactionReversed",
        "BankAccountCreated", "BankAccountUpdated",
        "BankTransactionCreated", "BankTransactionUpdated", "BankTransactionDeleted",
        "BankTransactionPosted", "BankTransferPosted", "BankTransactionReversed",
        "BankReconciliationCreated", "BankReconciliationUpdated",
        "BankStatementLineAdded", "BankStatementLineDeleted",
        "BankTransactionMatched", "BankTransactionUnmatched", "BankReconciliationCompleted",
        "CustomerCreated", "CustomerUpdated", "CustomerDeactivated",
        "SupplierCreated", "SupplierUpdated", "SupplierDeactivated",
        "ReceivableCreated", "ReceivablePosted", "ReceivableReversed",
        "PayableCreated", "PayablePosted", "PayableReversed",
        "SalesInvoiceCreated", "SalesInvoiceUpdated", "SalesInvoicePosted", "SalesInvoiceReversed",
        "PurchaseInvoiceCreated", "PurchaseInvoiceUpdated", "PurchaseInvoicePosted", "PurchaseInvoiceReversed",
        "PaymentAllocated", "PaymentUnallocated",
        "ARReconciliationReviewed", "APReconciliationReviewed",
        "FixedAssetCategoryCreated", "FixedAssetCategoryUpdated", "FixedAssetCategoryActivated",
        "FixedAssetCategoryDeactivated",
        "FixedAssetCreated", "FixedAssetUpdated", "FixedAssetCapitalized", "FixedAssetReversed",
        "FixedAssetDisposed", "FixedAssetDisposalCreated",
        "FixedAssetDepreciationGenerated", "FixedAssetDepreciationPosted",
        "FixedAssetDepreciationBatchPosted",
        "PeriodEndStarted", "PeriodEndValidated", "PeriodEndSubmittedForReview", "PeriodEndApproved",
        "PeriodClosed", "AdjustmentJournalCreated", "YearEndValidated", "YearEndClosed", "PeriodReopened",
        "ClosingJournalCreated", "YearEndSettingUpdated"
    };

    /// <summary>
    /// Stages an audit record without saving, so the caller can commit the domain change and
    /// its audit entry in a single atomic <see cref="FinoraDbContext.SaveChangesAsync(CancellationToken)"/>.
    /// </summary>
    public void Add(Guid? userId, string action, string entityName, string? entityId,
        string description, HttpContext context)
    {
        if (!AllowedActions.Contains(action)) throw new ArgumentOutOfRangeException(nameof(action));
        db.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(), UserId = userId, Action = action, EntityName = entityName,
            EntityId = entityId, Description = description,
            IpAddress = context.Connection.RemoteIpAddress?.ToString(),
            UserAgent = context.Request.Headers.UserAgent.ToString()[..Math.Min(512, context.Request.Headers.UserAgent.ToString().Length)]
        });
    }

    public async Task WriteAsync(Guid? userId, string action, string entityName, string? entityId,
        string description, HttpContext context)
    {
        Add(userId, action, entityName, entityId, description, context);
        await db.SaveChangesAsync(context.RequestAborted);
    }
}
