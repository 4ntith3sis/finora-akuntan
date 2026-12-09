using Finora.Domain;

namespace Finora.UnitTests;

/// <summary>
/// Phase 9 — aturan murni aset tetap: validasi, nomor, amortisasi straight-line penuh bulan,
/// periode pertama setelah kapitalisasi, pembulatan periode terakhir, dan gain/loss.
/// </summary>
public sealed class FixedAssetRulesTests
{
    [Fact]
    public void Asset_number_is_deterministic_and_parsable()
    {
        Assert.Equal("FA-2026-000001", FixedAssetRules.FormatNumber(2026, 1));
        Assert.True(FixedAssetRules.TryParseNumber("FA-2026-000042", out var year, out var sequence));
        Assert.Equal(2026, year);
        Assert.Equal(42, sequence);
        Assert.False(FixedAssetRules.TryParseNumber("FA-26-1", out _, out _));
        Assert.False(FixedAssetRules.TryParseNumber(null, out _, out _));
    }

    [Theory]
    [InlineData(0, 0, 12, "Harga perolehan")]
    [InlineData(100, -1, 12, "Nilai residu")]
    [InlineData(100, 101, 12, "Nilai residu")]
    [InlineData(100, 0, 0, "Masa manfaat")]
    [InlineData(100, 0, FixedAssetRules.MaxUsefulLifeMonths + 1, "Masa manfaat")]
    public void Acquisition_rejects_invalid_values(decimal cost, decimal residual, int months, string message)
    {
        var issue = FixedAssetRules.ValidateAcquisition(cost, residual, months);
        Assert.NotNull(issue);
        Assert.Contains(message, issue);
    }

    [Fact]
    public void Acquisition_accepts_boundary_values_and_requires_two_decimals()
    {
        Assert.Null(FixedAssetRules.ValidateAcquisition(0.01m, 0m, 1));
        Assert.Null(FixedAssetRules.ValidateAcquisition(100m, 100m, FixedAssetRules.MaxUsefulLifeMonths));
        Assert.NotNull(FixedAssetRules.ValidateAcquisition(100.001m, 0m, 12));
        Assert.NotNull(FixedAssetRules.ValidateAcquisition(100m, 0.001m, 12));
    }

    [Fact]
    public void First_depreciation_period_is_the_calendar_month_after_capitalization()
    {
        Assert.Equal((2026, 2), FixedAssetRules.FirstDepreciationPeriod(new DateOnly(2026, 1, 1)));
        Assert.Equal((2026, 2), FixedAssetRules.FirstDepreciationPeriod(new DateOnly(2026, 1, 31)));
        Assert.Equal((2027, 1), FixedAssetRules.FirstDepreciationPeriod(new DateOnly(2026, 12, 31)));
    }

    [Fact]
    public void Straight_line_schedule_is_full_month_and_last_period_absorbs_rounding()
    {
        var rows = FixedAssetRules.BuildStraightLineSchedule(1_000m, 100m, 3, 2026, 2);

        Assert.Equal(3, rows.Count);
        Assert.Equal(new DateOnly(2026, 2, 28), rows[0].PeriodDate);
        Assert.Equal(300m, rows[0].DepreciationAmount);
        Assert.Equal(700m, rows[0].ClosingBookValue);
        Assert.Equal(300m, rows[1].DepreciationAmount);
        Assert.Equal(300m, rows[2].DepreciationAmount);
        Assert.Equal(100m, rows[2].ClosingBookValue);
        Assert.Equal(900m, rows.Sum(x => x.DepreciationAmount));
        Assert.Equal(rows[^1].ClosingBookValue, rows[^1].OpeningBookValue - rows[^1].DepreciationAmount);
    }

    [Fact]
    public void Rounding_example_has_last_period_adjustment()
    {
        var rows = FixedAssetRules.BuildStraightLineSchedule(100m, 0m, 3, 2026, 1);

        Assert.Equal(33.33m, rows[0].DepreciationAmount);
        Assert.Equal(33.33m, rows[1].DepreciationAmount);
        Assert.Equal(33.34m, rows[2].DepreciationAmount);
        Assert.Equal(100m, rows.Sum(x => x.DepreciationAmount));
        Assert.Equal(0m, rows[^1].ClosingBookValue);
    }

    [Fact]
    public void Zero_depreciable_amount_produces_no_schedule_rows()
    {
        Assert.Empty(FixedAssetRules.BuildStraightLineSchedule(500m, 500m, 12, 2026, 1));
        Assert.Equal(0m, FixedAssetRules.MonthlyDepreciation(500m, 500m, 12));
    }

    [Fact]
    public void Schedule_never_depreciates_below_residual_value()
    {
        var rows = FixedAssetRules.BuildStraightLineSchedule(10.01m, 0.01m, 4, 2026, 1);

        Assert.All(rows, row => Assert.True(row.ClosingBookValue >= 0.01m));
        Assert.Equal(0.01m, rows[^1].ClosingBookValue);
        Assert.Equal(10m, rows.Sum(x => x.DepreciationAmount));
    }

    [Fact]
    public void Gain_loss_and_nbv_are_deterministic()
    {
        Assert.Equal(50m, FixedAssetRules.GainLoss(150m, 100m));
        Assert.Equal(-50m, FixedAssetRules.GainLoss(50m, 100m));
        Assert.Equal(0m, FixedAssetRules.GainLoss(100m, 100m));
        Assert.Equal(800m, FixedAssetRules.NetBookValue(1_000m, 200m));
        Assert.True(FixedAssetRules.IsFullyDepreciated(1_000m, 100m, 900m));
        Assert.False(FixedAssetRules.IsFullyDepreciated(1_000m, 100m, 899.99m));
    }

    [Fact]
    public void Disposal_proceeds_validation_uses_two_decimal_money()
    {
        Assert.Null(FixedAssetRules.ValidateDisposal(0m));
        Assert.Null(FixedAssetRules.ValidateDisposal(100.25m));
        Assert.NotNull(FixedAssetRules.ValidateDisposal(-0.01m));
        Assert.NotNull(FixedAssetRules.ValidateDisposal(100.001m));
    }
}
