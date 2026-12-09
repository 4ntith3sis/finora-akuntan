using Finora.Domain;
using Finora.Domain.Entities;

namespace Finora.UnitTests;

/// <summary>
/// Aturan saldo murni General Ledger &amp; Trial Balance (Phase 4): saldo normal-signed,
/// saldo berjalan, penempatan kolom TB (termasuk saldo abnormal), dan validasi rentang.
/// </summary>
public sealed class LedgerRulesTests
{
    [Fact]
    public void Signed_balance_uses_debit_normal_for_asset_and_expense()
    {
        // Kas (Debit-normal): Debit 15.000.000 − Kredit 5.000.000 = 10.000.000.
        Assert.Equal(10000000m, LedgerRules.SignedBalance(NormalBalance.Debit, 15000000m, 5000000m));
        Assert.Equal(0m, LedgerRules.SignedBalance(NormalBalance.Debit, 7500000.25m, 7500000.25m));
    }

    [Fact]
    public void Signed_balance_uses_credit_normal_for_liability_equity_revenue()
    {
        // Utang (Credit-normal): Kredit 8.000.000 − Debit 2.000.000 = 6.000.000.
        Assert.Equal(6000000m, LedgerRules.SignedBalance(NormalBalance.Credit, 2000000m, 8000000m));
        Assert.Equal(0m, LedgerRules.SignedBalance(NormalBalance.Credit, 1234.56m, 1234.56m));
    }

    [Fact]
    public void Abnormal_balance_is_negative_signed_not_hidden()
    {
        // Akun Debit-normal yang bersaldo abnormal (kredit > debit) menghasilkan signed negatif.
        Assert.Equal(-2000000m, LedgerRules.SignedBalance(NormalBalance.Debit, 3000000m, 5000000m));
        // Akun Credit-normal yang bersaldo abnormal (debit > kredit) juga negatif.
        Assert.Equal(-1500.75m, LedgerRules.SignedBalance(NormalBalance.Credit, 4000.75m, 2500m));
    }

    [Fact]
    public void Closing_balance_is_opening_plus_signed_movement()
    {
        // Saldo awal 10.000.000 + mutasi debit 5.000.000 − kredit 3.000.000 = 12.000.000 (contoh §5.3).
        Assert.Equal(12000000m,
            LedgerRules.ClosingBalance(10000000m, NormalBalance.Debit, 5000000m, 3000000m));
        // Credit-normal: saldo awal 6.000.000 + (kredit 2.000.000 − debit 500.000) = 7.500.000.
        Assert.Equal(7500000m,
            LedgerRules.ClosingBalance(6000000m, NormalBalance.Credit, 500000m, 2000000m));
        // Tanpa saldo awal, saldo akhir = mutasi signed penuh.
        Assert.Equal(10000000m, LedgerRules.ClosingBalance(0m, NormalBalance.Debit, 15000000m, 5000000m));
    }

    [Fact]
    public void Running_balance_steps_follow_normal_balance_direction()
    {
        // Debit-normal: +Debit −Kredit.
        Assert.Equal(15000000m, LedgerRules.NextRunningBalance(10000000m, 5000000m, 0m, NormalBalance.Debit));
        Assert.Equal(12000000m, LedgerRules.NextRunningBalance(15000000m, 0m, 3000000m, NormalBalance.Debit));
        // Credit-normal: +Kredit −Debit.
        Assert.Equal(8500000m, LedgerRules.NextRunningBalance(6000000m, 500000m, 3000000m, NormalBalance.Credit));
        Assert.Equal(6500000m, LedgerRules.NextRunningBalance(8500000m, 2000000m, 0m, NormalBalance.Credit));
    }

    [Fact]
    public void Presentation_columns_put_normal_side_first_and_abnormal_on_opposite_side()
    {
        // Saldo normal positif Debit-normal → kolom Debit.
        var debitNormal = LedgerRules.PresentationColumns(NormalBalance.Debit, 10000000m);
        Assert.Equal(10000000m, debitNormal.Debit);
        Assert.Equal(0m, debitNormal.Credit);

        // Saldo normal positif Credit-normal → kolom Credit.
        var creditNormal = LedgerRules.PresentationColumns(NormalBalance.Credit, 6000000m);
        Assert.Equal(0m, creditNormal.Debit);
        Assert.Equal(6000000m, creditNormal.Credit);

        // Saldo abnormal Debit-normal (negatif) → kolom Credit dengan nilai absolut, tidak disembunyikan.
        var abnormalDebit = LedgerRules.PresentationColumns(NormalBalance.Debit, -2000000m);
        Assert.Equal(0m, abnormalDebit.Debit);
        Assert.Equal(2000000m, abnormalDebit.Credit);

        // Saldo abnormal Credit-normal (negatif) → kolom Debit dengan nilai absolut.
        var abnormalCredit = LedgerRules.PresentationColumns(NormalBalance.Credit, -1500m);
        Assert.Equal(1500m, abnormalCredit.Debit);
        Assert.Equal(0m, abnormalCredit.Credit);

        // Nol → kedua kolom nol pada kedua sisi normal.
        Assert.Equal((0m, 0m), LedgerRules.PresentationColumns(NormalBalance.Debit, 0m));
        Assert.Equal((0m, 0m), LedgerRules.PresentationColumns(NormalBalance.Credit, 0m));
    }

    [Fact]
    public void Presentation_of_zero_and_tiny_values_keeps_decimal_precision()
    {
        Assert.Equal((0m, 0m), LedgerRules.PresentationColumns(NormalBalance.Debit, 0m));
        Assert.Equal((0.01m, 0m), LedgerRules.PresentationColumns(NormalBalance.Debit, 0.01m));
        Assert.Equal((0m, 0.01m), LedgerRules.PresentationColumns(NormalBalance.Debit, -0.01m));
        Assert.Equal(12345678901234567.89m,
            LedgerRules.SignedBalance(NormalBalance.Debit, 12345678901234567.89m, 0m));
    }

    [Fact]
    public void Range_validation_rejects_start_after_end_only()
    {
        var start = new DateOnly(2026, 2, 1);
        var end = new DateOnly(2026, 1, 31);
        Assert.NotNull(LedgerRules.ValidateRange(start, end));
        Assert.Contains("Tanggal awal", LedgerRules.ValidateRange(start, end));
        Assert.Null(LedgerRules.ValidateRange(end, start));
        Assert.Null(LedgerRules.ValidateRange(start, start));
        Assert.Null(LedgerRules.ValidateRange(null, end));
        Assert.Null(LedgerRules.ValidateRange(start, null));
        Assert.Null(LedgerRules.ValidateRange(null, null));
    }

    [Fact]
    public void Range_label_is_informative_for_every_bounds_combination()
    {
        var start = new DateOnly(2026, 1, 1);
        var end = new DateOnly(2026, 1, 31);
        Assert.Equal("2026-01-01 s/d 2026-01-31", LedgerRules.FormatRangeLabel(start, end));
        Assert.Equal("Hingga 2026-01-31", LedgerRules.FormatRangeLabel(null, end));
        Assert.Equal("Sejak 2026-01-01", LedgerRules.FormatRangeLabel(start, null));
        Assert.Equal("Semua tanggal", LedgerRules.FormatRangeLabel(null, null));
    }
}
