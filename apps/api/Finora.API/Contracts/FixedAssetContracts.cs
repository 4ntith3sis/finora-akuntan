using Finora.Domain.Entities;

namespace Finora.API.Contracts;

// ============================================================================
// Fixed Asset Management (Phase 9) — kontrak DTO. Entity tidak diekspos; semua
// nilai buku, akumulasi, gain/loss, dan total dihitung backend.
// ============================================================================

public sealed record FixedAssetAccountRefDto(Guid Id, string AccountCode, string AccountName);

public sealed record FixedAssetCategoryRequest(string CategoryCode, string CategoryName, string? Description,
    Guid AssetAccountId, Guid AccumulatedDepreciationAccountId, Guid DepreciationExpenseAccountId,
    Guid? GainOnDisposalAccountId, Guid? LossOnDisposalAccountId, int DefaultUsefulLifeMonths,
    DepreciationMethod DefaultDepreciationMethod);

public sealed record FixedAssetCategoryStatusRequest(bool IsActive);

public sealed record FixedAssetCategoryDto(Guid Id, string CategoryCode, string CategoryName, string? Description,
    FixedAssetAccountRefDto AssetAccount, FixedAssetAccountRefDto AccumulatedDepreciationAccount,
    FixedAssetAccountRefDto DepreciationExpenseAccount, FixedAssetAccountRefDto? GainOnDisposalAccount,
    FixedAssetAccountRefDto? LossOnDisposalAccount, int DefaultUsefulLifeMonths,
    DepreciationMethod DefaultDepreciationMethod, bool IsActive, int AssetCount,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record FixedAssetCreateRequest(string AssetName, Guid CategoryId, string? Description,
    DateOnly AcquisitionDate, decimal AcquisitionCost, decimal ResidualValue, int UsefulLifeMonths,
    DepreciationMethod DepreciationMethod, Guid? AssetAccountId, Guid? AccumulatedDepreciationAccountId,
    Guid? DepreciationExpenseAccountId, Guid? GainOnDisposalAccountId, Guid? LossOnDisposalAccountId,
    string? Location, string? SerialNumber, string? SupplierReference, FixedAssetSourceType SourceType,
    Guid? PurchaseInvoiceLineId, Guid? CapitalizationCounterpartAccountId);

public sealed record FixedAssetUpdateRequest(string AssetName, Guid CategoryId, string? Description,
    DateOnly AcquisitionDate, decimal AcquisitionCost, decimal ResidualValue, int UsefulLifeMonths,
    DepreciationMethod DepreciationMethod, Guid? AssetAccountId, Guid? AccumulatedDepreciationAccountId,
    Guid? DepreciationExpenseAccountId, Guid? GainOnDisposalAccountId, Guid? LossOnDisposalAccountId,
    string? Location, string? SerialNumber, string? SupplierReference,
    Guid? CapitalizationCounterpartAccountId);

public sealed record FixedAssetCapitalizeRequest(DateOnly? CapitalizationDate, Guid? CounterpartAccountId);

public sealed record FixedAssetReverseRequest(DateOnly? ReversalDate);

public sealed record FixedAssetDisposalRequest(DateOnly DisposalDate, AssetDisposalType DisposalType,
    decimal Proceeds, Guid? ProceedsAccountId, Guid? GainOnDisposalAccountId, Guid? LossOnDisposalAccountId,
    string? Reason);

public sealed record DepreciationBatchPostRequest(int Year, int Month, List<Guid>? ScheduleIds);

public sealed record FixedAssetListItemDto(Guid Id, string AssetCode, string AssetName, Guid CategoryId,
    string CategoryCode, string CategoryName, DateOnly AcquisitionDate, DateOnly? CapitalizationDate,
    decimal AcquisitionCost, decimal AccumulatedDepreciation, decimal NetBookValue, decimal ResidualValue,
    int UsefulLifeMonths, DepreciationMethod DepreciationMethod, FixedAssetStatus Status,
    FixedAssetSourceType SourceType, Guid? PurchaseInvoiceId, string? PurchaseInvoiceNumber,
    Guid? PurchaseInvoiceLineId, Guid? CapitalizationJournalId, string? CapitalizationJournalNumber,
    string? Location, string? SerialNumber, string? SupplierReference, DateOnly? DisposalDate,
    DateTimeOffset CreatedAt);

public sealed record FixedAssetScheduleDto(Guid Id, Guid AssetId, string AssetCode, string AssetName,
    Guid CategoryId, string CategoryCode, string CategoryName, int PeriodYear, int PeriodMonth,
    DateOnly PeriodDate, decimal OpeningBookValue, decimal DepreciationAmount,
    decimal AccumulatedDepreciation, decimal ClosingBookValue, DepreciationScheduleStatus Status,
    Guid? JournalEntryId, string? JournalNumber, string? PostedByName, DateTimeOffset? PostedAt);

public sealed record FixedAssetDisposalDto(Guid Id, Guid AssetId, string AssetCode, string AssetName,
    Guid CategoryId, string CategoryCode, string CategoryName, DateOnly DisposalDate,
    AssetDisposalType DisposalType, decimal Proceeds, decimal AccumulatedDepreciation, decimal NetBookValue,
    decimal GainLoss, FixedAssetAccountRefDto? ProceedsAccount, FixedAssetAccountRefDto? GainOnDisposalAccount,
    FixedAssetAccountRefDto? LossOnDisposalAccount, Guid JournalEntryId, string JournalNumber,
    string? Reason, string? DisposedByName, DateTimeOffset? DisposedAt, DateTimeOffset CreatedAt);

public sealed record FixedAssetDetailDto(Guid Id, string AssetCode, string AssetName, Guid CategoryId,
    string CategoryCode, string CategoryName, string? Description, DateOnly AcquisitionDate,
    DateOnly? CapitalizationDate, decimal AcquisitionCost, decimal ResidualValue, int UsefulLifeMonths,
    DepreciationMethod DepreciationMethod, FixedAssetStatus Status, FixedAssetSourceType SourceType,
    FixedAssetAccountRefDto AssetAccount, FixedAssetAccountRefDto AccumulatedDepreciationAccount,
    FixedAssetAccountRefDto DepreciationExpenseAccount, FixedAssetAccountRefDto? GainOnDisposalAccount,
    FixedAssetAccountRefDto? LossOnDisposalAccount, string? Location, string? SerialNumber,
    string? SupplierReference, Guid? PurchaseInvoiceId, string? PurchaseInvoiceNumber,
    Guid? PurchaseInvoiceLineId, int? PurchaseInvoiceLineNumber, decimal? PurchaseInvoiceLineNetAmount,
    Guid? CapitalizationCounterpartAccountId, string? CapitalizationCounterpartAccountCode,
    string? CapitalizationCounterpartAccountName, Guid? CapitalizationJournalId,
    string? CapitalizationJournalNumber, Guid? ReversalJournalId, string? ReversalJournalNumber,
    decimal AccumulatedDepreciation, decimal NetBookValue, int PostedDepreciationCount,
    int UnpostedDepreciationCount, List<FixedAssetScheduleDto> Schedules, FixedAssetDisposalDto? Disposal,
    string? CreatedByName, DateTimeOffset CreatedAt, string? CapitalizedByName, DateTimeOffset? CapitalizedAt,
    string? ReversedByName, DateTimeOffset? ReversedAt);

public sealed record FixedAssetListDto(List<FixedAssetListItemDto> Items, int Total, int Page, int PageSize,
    decimal TotalAcquisitionCost, decimal TotalAccumulatedDepreciation, decimal TotalNetBookValue);

public sealed record FixedAssetScheduleListDto(int? Year, int? Month, Guid? AssetId, Guid? CategoryId,
    string? Status, List<FixedAssetScheduleDto> Items, decimal TotalDepreciation, int PostedCount,
    int UnpostedCount);

public sealed record DepreciationPostResultDto(Guid ScheduleId, Guid AssetId, string AssetCode,
    string AssetName, int PeriodYear, int PeriodMonth, decimal DepreciationAmount, Guid JournalEntryId,
    string JournalNumber, FixedAssetStatus AssetStatus, DateTimeOffset PostedAt);

public sealed record DepreciationBatchPostResultDto(int Year, int Month, List<DepreciationPostResultDto> Posted,
    decimal TotalAmount);

public sealed record FixedAssetDisposalListDto(List<FixedAssetDisposalDto> Items, int Total, int Page,
    int PageSize, decimal TotalProceeds, decimal TotalGainLoss);

public sealed record FixedAssetDashboardDto(int TotalAssets, int DraftCount, int ActiveCount,
    int FullyDepreciatedCount, int DisposedCount, int ReversedCount, decimal TotalAcquisitionCost,
    decimal TotalAccumulatedDepreciation, decimal TotalNetBookValue, int CurrentYear, int CurrentMonth,
    decimal CurrentMonthDepreciation, int PendingDepreciationCount, int PendingDepreciationThisMonthCount,
    List<FixedAssetCategorySummaryDto> ByCategory, List<FixedAssetListItemDto> RecentAssets);

public sealed record FixedAssetCategorySummaryDto(Guid CategoryId, string CategoryCode, string CategoryName,
    int AssetCount, decimal AcquisitionCost, decimal AccumulatedDepreciation, decimal NetBookValue);

public sealed record FixedAssetPurchaseLineDto(Guid InvoiceId, string InvoiceNumber, string SupplierName,
    DateOnly InvoiceDate, Guid LineId, int LineNumber, string Description, decimal LineTotal,
    decimal AllocatedNetAmount, decimal CapitalizedAmount, decimal RemainingAmount, Guid AccountId,
    string AccountCode, string AccountName);

public sealed record FixedAssetPurchaseLineListDto(List<FixedAssetPurchaseLineDto> Items, int Total, int Page,
    int PageSize);

public sealed record FixedAssetRegisterRowDto(Guid AssetId, string AssetCode, string AssetName,
    Guid CategoryId, string CategoryCode, string CategoryName, DateOnly AcquisitionDate,
    DateOnly? CapitalizationDate, decimal AcquisitionCost, decimal AccumulatedDepreciation,
    decimal NetBookValue, decimal ResidualValue, int UsefulLifeMonths, FixedAssetStatus Status,
    FixedAssetSourceType SourceType, string? Location);

public sealed record FixedAssetRegisterTotalsDto(int AssetCount, decimal AcquisitionCost,
    decimal AccumulatedDepreciation, decimal NetBookValue);

public sealed record FixedAssetRegisterReportDto(DateOnly AsOfDate, Guid? CategoryId, FixedAssetStatus? Status,
    List<FixedAssetRegisterRowDto> Items, FixedAssetRegisterTotalsDto Totals);

public sealed record DepreciationReportRowDto(Guid ScheduleId, Guid AssetId, string AssetCode,
    string AssetName, Guid CategoryId, string CategoryCode, string CategoryName, int PeriodYear,
    int PeriodMonth, DateOnly PeriodDate, decimal OpeningBookValue, decimal DepreciationAmount,
    decimal AccumulatedDepreciation, decimal ClosingBookValue, DepreciationScheduleStatus Status,
    Guid? JournalEntryId, string? JournalNumber);

public sealed record DepreciationReportTotalsDto(int ScheduleCount, int PostedCount, int UnpostedCount,
    decimal ScheduledDepreciation, decimal PostedDepreciation);

public sealed record DepreciationReportDto(DateOnly StartDate, DateOnly EndDate, Guid? CategoryId,
    Guid? AssetId, List<DepreciationReportRowDto> Items, DepreciationReportTotalsDto Totals);

public sealed record AssetMovementRowDto(Guid CategoryId, string CategoryCode, string CategoryName,
    decimal OpeningCost, decimal Additions, decimal Disposals, decimal ClosingCost,
    decimal OpeningAccumulatedDepreciation, decimal Depreciation, decimal DepreciationRemoved,
    decimal ClosingAccumulatedDepreciation, decimal NetBookValue);

public sealed record AssetMovementTotalsDto(decimal OpeningCost, decimal Additions, decimal Disposals,
    decimal ClosingCost, decimal OpeningAccumulatedDepreciation, decimal Depreciation,
    decimal DepreciationRemoved, decimal ClosingAccumulatedDepreciation, decimal NetBookValue);

public sealed record AssetMovementReportDto(DateOnly StartDate, DateOnly EndDate, Guid? CategoryId,
    List<AssetMovementRowDto> Items, AssetMovementTotalsDto Totals);

public sealed record AssetDisposalReportDto(DateOnly StartDate, DateOnly EndDate, Guid? CategoryId,
    List<FixedAssetDisposalDto> Items, int Count, decimal TotalProceeds, decimal TotalGainLoss);
