using Finora.Domain.Entities;

namespace Finora.API.Contracts;

public sealed record JournalLineRequest(Guid AccountId, string? Description, decimal Debit, decimal Credit);

public sealed record JournalRequest(DateOnly JournalDate, string Description, string? ReferenceNumber,
    Guid FiscalPeriodId, List<JournalLineRequest> Lines);

public sealed record JournalReverseRequest(DateOnly JournalDate);

public sealed record JournalLineDto(int LineNumber, Guid AccountId, string AccountCode, string AccountName,
    string? Description, decimal Debit, decimal Credit);

public sealed record JournalSummaryDto(Guid Id, string JournalNumber, DateOnly JournalDate, string Description,
    string? ReferenceNumber, JournalStatus Status, decimal TotalDebit, decimal TotalCredit, Guid FiscalPeriodId,
    string FiscalPeriodName, string? CreatedByName, DateTimeOffset CreatedAt);

public sealed record JournalPeriodDto(Guid Id, string Name, DateOnly StartDate, DateOnly EndDate, FiscalPeriodStatus Status);

public sealed record JournalReferenceDto(Guid Id, string JournalNumber);

public sealed record JournalDetailDto(Guid Id, string JournalNumber, DateOnly JournalDate, string Description,
    string? ReferenceNumber, JournalStatus Status, decimal TotalDebit, decimal TotalCredit, JournalPeriodDto FiscalPeriod,
    List<JournalLineDto> Lines, string? CreatedByName, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    string? PostedByName, DateTimeOffset? PostedAt, string? ReversedByName, DateTimeOffset? ReversedAt,
    JournalReferenceDto? ReversalOf, JournalReferenceDto? ReversedByJournal);

public sealed record JournalAuditDto(Guid Id, string Action, string EntityName, string? EntityId, string Description,
    string? UserName, DateTimeOffset CreatedAt);

public sealed record JournalNextNumberDto(string JournalNumber, int Year);
