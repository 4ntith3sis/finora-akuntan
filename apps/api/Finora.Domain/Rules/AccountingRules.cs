using Finora.Domain.Entities;

namespace Finora.Domain;

public static class AccountingRules
{
    public static readonly Guid SingletonCompanyId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    public static bool IsValidCompanyCurrency(string? currencyCode) => currencyCode == "IDR";
    public static bool IsValidTimeZone(string? timeZone) => timeZone == "Asia/Jakarta";
    public static bool IsValidFiscalYearStartMonth(int month) => month is >= 1 and <= 12;
    public static bool IsValidDateRange(DateOnly start, DateOnly end) => start <= end;
    public static bool IsOverlap(DateOnly startA, DateOnly endA, DateOnly startB, DateOnly endB) => startA <= endB && startB <= endA;

    public static (DateOnly Start, DateOnly End) GetFiscalYearDates(int calendarStartYear, int fiscalYearStartMonth)
    {
        if (!IsValidFiscalYearStartMonth(fiscalYearStartMonth)) throw new ArgumentOutOfRangeException(nameof(fiscalYearStartMonth));
        var start = new DateOnly(calendarStartYear, fiscalYearStartMonth, 1);
        return (start, start.AddYears(1).AddDays(-1));
    }

    public static NormalBalance ExpectedNormalBalance(AccountType type) => type switch
    {
        AccountType.Asset or AccountType.Expense => NormalBalance.Debit,
        AccountType.Liability or AccountType.Equity or AccountType.Revenue => NormalBalance.Credit,
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    public static bool IsValidNormalBalance(AccountType type, NormalBalance balance) => ExpectedNormalBalance(type) == balance;
    public static bool IsValidHierarchy(AccountType parent, AccountType child) => parent == child;
}
