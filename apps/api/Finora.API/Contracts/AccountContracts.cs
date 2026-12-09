using Finora.Domain.Entities;

namespace Finora.API.Contracts;

public sealed record AccountRequest(string AccountCode, string AccountName, string? Description, AccountType AccountType,
    NormalBalance NormalBalance, Guid? ParentAccountId, bool IsHeader, int DisplayOrder);

public sealed record AccountTreeNode(Guid Id, string AccountCode, string AccountName, string? Description, string AccountType, string NormalBalance,
    Guid? ParentAccountId, bool IsHeader, bool IsSystemAccount, bool IsActive, int DisplayOrder, List<AccountTreeNode> Children);

public sealed record FiscalPeriodRequest(string Name, DateOnly StartDate, DateOnly EndDate, Finora.Domain.Entities.FiscalPeriodType PeriodType, bool IsCurrent);
public sealed record FiscalPeriodStatusRequest(Finora.Domain.Entities.FiscalPeriodStatus Status);
public sealed record GeneratePeriodsRequest(int CalendarStartYear);
