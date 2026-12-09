using Finora.Domain;

namespace Finora.UnitTests;

public sealed class FiscalPeriodRulesTests
{
    [Fact]
    public void Fiscal_year_can_start_in_non_january_and_span_leap_year()
    {
        var dates = AccountingRules.GetFiscalYearDates(2023, 4);
        Assert.Equal(new DateOnly(2023, 4, 1), dates.Start);
        Assert.Equal(new DateOnly(2024, 3, 31), dates.End);
        var months = Finora.Domain.FiscalPeriodRules.GetMonthlyPeriods(dates.Start).ToArray();
        Assert.Equal(12, months.Length);
        Assert.Equal((new DateOnly(2023, 4, 1), new DateOnly(2023, 4, 30)), (months[0].Start, months[0].End));
        Assert.Equal((new DateOnly(2024, 3, 1), new DateOnly(2024, 3, 31)), (months[11].Start, months[11].End));
        // Leap year: February 2024 inside this fiscal year ends on day 29.
        var february = months.Single(x => x.Start == new DateOnly(2024, 2, 1));
        Assert.Equal(new DateOnly(2024, 2, 29), february.End);
    }

    [Fact]
    public void Range_overlap_is_inclusive_at_boundary()
    {
        Assert.True(AccountingRules.IsOverlap(new(2026, 1, 1), new(2026, 1, 31), new(2026, 1, 31), new(2026, 2, 28)));
        Assert.False(AccountingRules.IsOverlap(new(2026, 1, 1), new(2026, 1, 31), new(2026, 2, 1), new(2026, 2, 28)));
    }
}
