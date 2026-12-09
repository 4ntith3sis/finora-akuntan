using Finora.Domain.Entities;

namespace Finora.API.Contracts;

public sealed record PeriodEndReopenRequest(string Reason);
public sealed record PeriodEndAdjustmentRequest(DateOnly JournalDate, string Description, string? ReferenceNumber,
    List<JournalLineRequest> Lines, string? Notes);
public sealed record YearEndSettingRequest(Guid RetainedEarningsAccountId);

public sealed record PeriodEndPeriodDto(Guid Id, string Name, DateOnly StartDate, DateOnly EndDate,
    FiscalPeriodStatus FiscalStatus, FiscalPeriodType PeriodType, Guid? ParentPeriodId);

public sealed record PeriodEndWorkflowDto(Guid? Id, PeriodEndStatus Status, Guid? StartedBy, string? StartedByName,
    DateTimeOffset? StartedAt, Guid? SubmittedBy, string? SubmittedByName, DateTimeOffset? SubmittedAt,
    Guid? ApprovedBy, string? ApprovedByName, DateTimeOffset? ApprovedAt, Guid? ClosedBy, string? ClosedByName,
    DateTimeOffset? ClosedAt, Guid? LastValidationId, DateTimeOffset? LastValidatedAt);

public sealed record PeriodEndValidationSummaryDto(Guid Id, bool IsYearEnd, bool IsFinal,
    PeriodValidationOverallStatus OverallStatus, int PassedCount, int WarningCount, int FailedCount,
    string DataHash, Guid? RunBy, string? RunByName, DateTimeOffset RunAt, bool IsStale);

public sealed record PeriodEndChecklistItemDto(string AreaCode, string AreaName, PeriodChecklistStatus Status,
    bool IsBlocker, string ActualValue, string ExpectedValue, decimal? Difference, string Message,
    string? Reference, int SortOrder, DateTimeOffset EvaluatedAt);

public sealed record PeriodEndValidationDto(Guid Id, Guid FiscalPeriodId, bool IsYearEnd, bool IsFinal,
    PeriodValidationOverallStatus OverallStatus, int PassedCount, int WarningCount, int FailedCount,
    string DataHash, Guid? RunBy, string? RunByName, DateTimeOffset RunAt, bool IsStale,
    List<PeriodEndChecklistItemDto> Items);

public sealed record PeriodEndJournalRefDto(Guid Id, string JournalNumber, DateOnly JournalDate, string Description,
    JournalStatus Status, decimal TotalDebit, decimal TotalCredit);

public sealed record PeriodEndAdjustmentDto(Guid Id, Guid JournalEntryId, string JournalNumber, DateOnly JournalDate,
    string Description, JournalStatus Status, decimal TotalDebit, decimal TotalCredit, string? Notes,
    string? CreatedByName, DateTimeOffset CreatedAt);

public sealed record PeriodEndClosingDto(Guid Id, Guid FiscalPeriodId, string FiscalPeriodName, ClosingType ClosingType,
    ClosingRecordStatus Status, bool IsActive, Guid? FinalValidationId, PeriodValidationOverallStatus? FinalStatus,
    PeriodEndJournalRefDto? ClosingJournal, PeriodEndJournalRefDto? ReversalJournal, string? ClosedByName,
    DateTimeOffset ClosedAt, string? ReopenedByName, DateTimeOffset? ReopenedAt, string? ReopenReason, string? Notes);

public sealed record PeriodEndDashboardItemDto(PeriodEndPeriodDto Period, PeriodEndStatus WorkflowStatus,
    Guid? LastValidationId, PeriodValidationOverallStatus? LastValidationOverall, DateTimeOffset? LastValidatedAt,
    bool IsValidationStale, bool IsClosed, DateTimeOffset? ClosedAt, Guid? ActiveClosingId, ClosingType? ActiveClosingType);

public sealed record PeriodEndDashboardResponse(List<PeriodEndDashboardItemDto> Items, int Total);

public sealed record PeriodEndDetailResponse(PeriodEndPeriodDto Period, PeriodEndWorkflowDto Workflow,
    bool IsValidationStale, PeriodEndValidationDto? LatestValidation,
    List<PeriodEndValidationSummaryDto> Validations, List<PeriodEndClosingDto> Closings,
    List<PeriodEndAdjustmentDto> Adjustments);

public sealed record PeriodEndChecklistResponse(PeriodEndPeriodDto Period, PeriodEndWorkflowDto Workflow,
    PeriodEndValidationDto? LatestValidation, bool IsValidationStale);

public sealed record PeriodEndHistoryResponse(List<PeriodEndClosingDto> Items, int Total);

public sealed record PeriodEndReportResponse(PeriodEndPeriodDto Period, PeriodEndClosingDto Closing,
    PeriodEndValidationDto FinalValidation, List<PeriodEndChecklistItemDto> Checklist,
    List<PeriodEndAdjustmentDto> Adjustments, List<PeriodEndJournalRefDto> Journals);

public sealed record YearEndSettingDto(Guid? Id, Guid? RetainedEarningsAccountId, string? AccountCode,
    string? AccountName, bool IsConfigured, string? Error);

public sealed record YearEndProfitDto(decimal Revenue, decimal Expense, decimal NetProfit,
    int RevenueAccounts, int ExpenseAccounts);

public sealed record YearEndDashboardItemDto(PeriodEndPeriodDto Period, PeriodEndStatus WorkflowStatus,
    bool IsClosed, bool HasActiveClosing, ClosingRecordStatus? ClosingStatus, DateTimeOffset? ClosedAt,
    PeriodValidationOverallStatus? LastValidationOverall, bool IsValidationStale, YearEndProfitDto Profit);

public sealed record YearEndDashboardResponse(List<YearEndDashboardItemDto> Items, YearEndSettingDto Setting);

public sealed record YearEndDetailResponse(PeriodEndPeriodDto Period, PeriodEndWorkflowDto Workflow,
    YearEndSettingDto Setting, YearEndProfitDto Profit, bool IsValidationStale,
    PeriodEndValidationDto? LatestValidation, List<PeriodEndValidationSummaryDto> Validations,
    List<PeriodEndClosingDto> Closings, PeriodEndClosingDto? ActiveClosing);

public sealed record YearEndReportResponse(PeriodEndPeriodDto Period, YearEndSettingDto Setting,
    YearEndProfitDto Profit, PeriodEndClosingDto? Closing, PeriodEndValidationDto? FinalValidation,
    List<PeriodEndChecklistItemDto> Checklist, PeriodEndJournalRefDto? ClosingJournal,
    PeriodEndJournalRefDto? ReversalJournal, List<PeriodEndClosingDto> History);
