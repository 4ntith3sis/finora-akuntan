using Finora.Domain;

namespace Finora.UnitTests;

public sealed class JournalRulesTests
{
    [Fact]
    public void Number_format_is_jv_year_six_digits()
    {
        Assert.Equal("JV-2026-000001", JournalRules.FormatNumber(2026, 1));
        Assert.Equal("JV-2026-000123", JournalRules.FormatNumber(2026, 123));
        Assert.Equal("JV-1999-999999", JournalRules.FormatNumber(1999, 999999));
    }

    [Fact]
    public void Number_parse_accepts_only_exact_format()
    {
        Assert.True(JournalRules.TryParseNumber("JV-2026-000042", out var year, out var sequence));
        Assert.Equal(2026, year);
        Assert.Equal(42, sequence);
        Assert.False(JournalRules.TryParseNumber("JV-2026-42", out _, out _));
        Assert.False(JournalRules.TryParseNumber("JV-2026-0000001", out _, out _));
        Assert.False(JournalRules.TryParseNumber("LB-2026-000001", out _, out _));
        Assert.False(JournalRules.TryParseNumber("jv-2026-000001", out _, out _));
        Assert.False(JournalRules.TryParseNumber(null, out _, out _));
        Assert.False(JournalRules.TryParseNumber("", out _, out _));
    }

    [Fact]
    public void Totals_are_summed_with_decimal_precision()
    {
        var (debit, credit) = JournalRules.ComputeTotals([(10000000.50m, 0m), (0m, 7500000.25m), (2500000.25m, 0m)]);
        Assert.Equal(12500000.75m, debit);
        Assert.Equal(7500000.25m, credit);
        var empty = JournalRules.ComputeTotals([]);
        Assert.Equal(0m, empty.Debit);
        Assert.Equal(0m, empty.Credit);
    }

    [Fact]
    public void Line_amount_requires_exactly_one_positive_side()
    {
        Assert.Null(JournalRules.ValidateLineAmount(1000m, 0m, 1));
        Assert.Null(JournalRules.ValidateLineAmount(0m, 1000m, 2));
        Assert.NotNull(JournalRules.ValidateLineAmount(1000m, 1000m, 1));
        Assert.NotNull(JournalRules.ValidateLineAmount(0m, 0m, 1));
        Assert.NotNull(JournalRules.ValidateLineAmount(-1m, 0m, 1));
        Assert.NotNull(JournalRules.ValidateLineAmount(0m, -1m, 1));
    }

    [Fact]
    public void Line_amount_rejects_more_than_two_decimals()
    {
        Assert.Null(JournalRules.ValidateLineAmount(1000.50m, 0m, 1));
        Assert.NotNull(JournalRules.ValidateLineAmount(1000.505m, 0m, 1));
        Assert.NotNull(JournalRules.ValidateLineAmount(0m, 0.001m, 1));
        Assert.True(JournalRules.HasMaxTwoDecimals(12345678901234567.89m));
        Assert.False(JournalRules.HasMaxTwoDecimals(0.001m));
    }

    [Fact]
    public void Draft_requires_at_least_one_line()
    {
        Assert.NotNull(JournalRules.ValidateDraftLines(0));
        Assert.Null(JournalRules.ValidateDraftLines(1));
        Assert.Null(JournalRules.ValidateDraftLines(10));
    }

    [Fact]
    public void Posting_requires_two_lines_positive_and_balanced_totals()
    {
        Assert.NotNull(JournalRules.ValidateForPosting(1, 1000m, 1000m));
        Assert.NotNull(JournalRules.ValidateForPosting(2, 0m, 0m));
        Assert.NotNull(JournalRules.ValidateForPosting(2, 1000m, 0m));
        Assert.NotNull(JournalRules.ValidateForPosting(2, 10000000m, 8000000m));
        Assert.Null(JournalRules.ValidateForPosting(2, 10000000m, 10000000m));
        Assert.Null(JournalRules.ValidateForPosting(5, 750000.25m, 750000.25m));
    }

    [Fact]
    public void Posting_rejection_message_states_the_difference()
    {
        var issue = JournalRules.ValidateForPosting(2, 10000000m, 8000000m);
        Assert.NotNull(issue);
        Assert.Contains("2.000.000", issue);
    }

    [Fact]
    public void Journal_date_must_live_inside_the_fiscal_period()
    {
        var start = new DateOnly(2026, 1, 1);
        var end = new DateOnly(2026, 1, 31);
        Assert.Null(JournalRules.ValidateDateWithinPeriod(new DateOnly(2026, 1, 15), start, end));
        Assert.Null(JournalRules.ValidateDateWithinPeriod(start, start, end));
        Assert.Null(JournalRules.ValidateDateWithinPeriod(end, start, end));
        Assert.NotNull(JournalRules.ValidateDateWithinPeriod(new DateOnly(2025, 12, 31), start, end));
        Assert.NotNull(JournalRules.ValidateDateWithinPeriod(new DateOnly(2026, 2, 1), start, end));
    }
}
