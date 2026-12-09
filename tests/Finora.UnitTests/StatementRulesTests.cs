using Finora.Domain;

namespace Finora.UnitTests;

/// <summary>
/// Aturan murni Financial Statements (Phase 5): laba/rugi, persamaan akuntansi,
/// dan status seimbang — tanpa akses database sehingga terisolasi penuh.
/// </summary>
public sealed class StatementRulesTests
{
    [Fact]
    public void Profit_is_revenue_minus_expense()
    {
        // Pendapatan 15.000.000 − Beban 9.000.000 = laba 6.000.000 (contoh §7.3).
        Assert.Equal(6000000m, StatementRules.Profit(15000000m, 9000000m));
        // Keduanya nol (belum ada transaksi) = nol.
        Assert.Equal(0m, StatementRules.Profit(0m, 0m));
        // Desimal presisi penuh tanpa pembulatan.
        Assert.Equal(1234.5678m, StatementRules.Profit(9999.9999m, 8765.4321m));
    }

    [Fact]
    public void Loss_is_negative_profit_without_absolute_value()
    {
        // Beban melebihi pendapatan → hasil negatif (rugi), tidak boleh diabsolutkan (§7.3).
        var loss = StatementRules.Profit(2000000m, 5000000m);
        Assert.Equal(-3000000m, loss);
        Assert.False(StatementRules.IsProfit(loss));
    }

    [Fact]
    public void Zero_profit_counts_as_not_loss()
    {
        Assert.True(StatementRules.IsProfit(0m));
        Assert.True(StatementRules.IsProfit(1500000m));
        Assert.False(StatementRules.IsProfit(-0.01m));
    }

    [Fact]
    public void Equation_difference_is_asset_minus_liability_and_equity()
    {
        // Aset 13.000.000 = Liabilitas 2.000.000 + Ekuitas 11.000.000 → selisih 0 (§6.4).
        Assert.Equal(0m, StatementRules.EquationDifference(13000000m, 2000000m, 11000000m));
        // Data rusak: aset 14.500.500 vs 14.500.000 → selisih 500 (tetap ditampilkan).
        Assert.Equal(500m, StatementRules.EquationDifference(14500500m, 14000000m, 500000m));
        // Aset kurang dari kewajiban+ekuitas → selisih negatif (juga bukan nol).
        Assert.Equal(-750m, StatementRules.EquationDifference(9250m, 5000m, 5000m));
    }

    [Fact]
    public void Balanced_only_when_difference_is_exactly_zero()
    {
        Assert.True(StatementRules.IsBalanced(0m));
        Assert.False(StatementRules.IsBalanced(0.01m));
        Assert.False(StatementRules.IsBalanced(-0.01m));
    }
}
