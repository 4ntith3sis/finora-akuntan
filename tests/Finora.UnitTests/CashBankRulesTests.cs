using Finora.Domain;
using Finora.Domain.Entities;

namespace Finora.UnitTests;

/// <summary>
/// Aturan murni modul Cash &amp; Bank (Phase 6 §14.1): format nomor transaksi, validasi
/// nominal, sisi transfer, aturan match rekonsiliasi, masking nomor rekening, dan selisih.
/// </summary>
public sealed class CashBankRulesTests
{
    // ---------- Nomor transaksi ----------

    [Fact]
    public void Number_format_uses_prefix_year_and_six_digits()
    {
        Assert.Equal("CR-2026-000001", CashBankRules.FormatNumber(CashBankRules.CashReceiptPrefix, 2026, 1));
        Assert.Equal("CP-2026-000123", CashBankRules.FormatNumber(CashBankRules.CashPaymentPrefix, 2026, 123));
        Assert.Equal("BR-2026-000042", CashBankRules.FormatNumber(CashBankRules.BankReceiptPrefix, 2026, 42));
        Assert.Equal("BP-2026-000007", CashBankRules.FormatNumber(CashBankRules.BankPaymentPrefix, 2026, 7));
        Assert.Equal("TR-2026-000009", CashBankRules.FormatNumber(CashBankRules.TransferPrefix, 2026, 9));
        Assert.Equal("TR-1999-999999", CashBankRules.FormatNumber(CashBankRules.TransferPrefix, 1999, 999999));
    }

    [Fact]
    public void Number_parse_accepts_only_exact_format()
    {
        Assert.True(CashBankRules.TryParseNumber("CR-2026-000042", out var prefix, out var year, out var seq));
        Assert.Equal("CR", prefix);
        Assert.Equal(2026, year);
        Assert.Equal(42, seq);

        Assert.True(CashBankRules.TryParseNumber("TR-2026-000001", out prefix, out _, out _));
        Assert.Equal("TR", prefix);

        Assert.False(CashBankRules.TryParseNumber("CR-2026-42", out _, out _, out _));
        Assert.False(CashBankRules.TryParseNumber("CR-2026-0000001", out _, out _, out _));
        Assert.False(CashBankRules.TryParseNumber("JV-2026-000001", out _, out _, out _));
        Assert.False(CashBankRules.TryParseNumber("cr-2026-000001", out _, out _, out _));
        Assert.False(CashBankRules.TryParseNumber("CR-2026-000001-extra", out _, out _, out _));
        Assert.False(CashBankRules.TryParseNumber(null, out _, out _, out _));
    }

    [Fact]
    public void Known_prefix_covers_all_five_transaction_kinds()
    {
        Assert.True(CashBankRules.IsKnownPrefix("CR"));
        Assert.True(CashBankRules.IsKnownPrefix("CP"));
        Assert.True(CashBankRules.IsKnownPrefix("BR"));
        Assert.True(CashBankRules.IsKnownPrefix("BP"));
        Assert.True(CashBankRules.IsKnownPrefix("TR"));
        Assert.False(CashBankRules.IsKnownPrefix("JV"));
        Assert.False(CashBankRules.IsKnownPrefix("XX"));
        Assert.False(CashBankRules.IsKnownPrefix(""));
    }

    [Fact]
    public void Prefix_for_cash_and_bank_types_is_stable()
    {
        Assert.Equal("CR", CashBankRules.PrefixFor(CashTransactionType.Receipt));
        Assert.Equal("CP", CashBankRules.PrefixFor(CashTransactionType.Payment));
        Assert.Equal("BR", CashBankRules.PrefixFor(BankTransactionType.Receipt));
        Assert.Equal("BP", CashBankRules.PrefixFor(BankTransactionType.Payment));
        Assert.Equal("TR", CashBankRules.PrefixFor(BankTransactionType.Transfer));
    }

    // ---------- Validasi nominal ----------

    [Theory]
    [InlineData(1)]
    [InlineData(0.01)]
    [InlineData(1500000.55)]
    [InlineData(99999999999999.99)]
    public void Amount_accepts_positive_with_max_two_decimals(decimal amount)
    {
        Assert.Null(CashBankRules.ValidateAmount(amount));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-0.01)]
    public void Amount_rejects_zero_and_negative(decimal amount)
    {
        Assert.Equal("Nominal harus lebih besar dari nol.", CashBankRules.ValidateAmount(amount));
    }

    [Theory]
    [InlineData(1.001)]
    [InlineData(10.123)]
    [InlineData(0.005)]
    public void Amount_rejects_more_than_two_decimals(decimal amount)
    {
        Assert.Equal("Nominal uang maksimal dua desimal.", CashBankRules.ValidateAmount(amount));
    }

    // ---------- Sisi transfer ----------

    [Fact]
    public void Distinct_accounts_reject_transfer_to_self()
    {
        var id = Guid.NewGuid();
        Assert.Equal("Akun sumber dan tujuan harus berbeda.",
            CashBankRules.ValidateDistinctAccounts(id, id));
        Assert.Null(CashBankRules.ValidateDistinctAccounts(id, Guid.NewGuid()));
    }

    // ---------- Match rekonsiliasi ----------

    [Fact]
    public void Match_requires_exact_amount_and_direction()
    {
        Assert.Null(CashBankRules.ValidateMatch(150000m, 150000m));
        Assert.Null(CashBankRules.ValidateMatch(-75000m, -75000m));
        Assert.Null(CashBankRules.ValidateMatch(0m, 0m));

        // Nominal sama, arah berlawanan → tolak.
        Assert.Equal("Nominal atau arah transaksi tidak sesuai dengan baris statement.",
            CashBankRules.ValidateMatch(150000m, -150000m));
        Assert.Equal("Nominal atau arah transaksi tidak sesuai dengan baris statement.",
            CashBankRules.ValidateMatch(-150000m, 150000m));
        // Nominal beda → tolak.
        Assert.Equal("Nominal atau arah transaksi tidak sesuai dengan baris statement.",
            CashBankRules.ValidateMatch(150000m, 150001m));
        // Nol vs non-nol → tolak.
        Assert.Equal("Nominal atau arah transaksi tidak sesuai dengan baris statement.",
            CashBankRules.ValidateMatch(0m, 1m));
    }

    // ---------- Nomor rekening & masking ----------

    [Fact]
    public void Account_number_accepts_8_to_34_digits()
    {
        Assert.Null(CashBankRules.ValidateAccountNumber("12345678"));
        Assert.Null(CashBankRules.ValidateAccountNumber("0001234567890123456789012345678901"));
        Assert.Null(CashBankRules.ValidateAccountNumber("  12345678  "));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Account_number_is_required(string? value)
    {
        Assert.Equal("Nomor rekening wajib diisi.", CashBankRules.ValidateAccountNumber(value));
    }

    [Theory]
    [InlineData("1234567")]
    [InlineData("12345678901234567890123456789012345")]
    public void Account_number_rejects_wrong_length(string value)
    {
        Assert.Equal("Nomor rekening harus terdiri dari 8 sampai 34 digit.",
            CashBankRules.ValidateAccountNumber(value));
    }

    [Theory]
    [InlineData("1234abcd")]
    [InlineData("1234 5678")]
    [InlineData("1234-5678")]
    [InlineData("12345678A")]
    public void Account_number_rejects_non_digits(string value)
    {
        Assert.Equal("Nomor rekening hanya boleh berisi angka.", CashBankRules.ValidateAccountNumber(value));
    }

    [Fact]
    public void Masking_shows_only_last_four_digits()
    {
        Assert.Equal("****7890", CashBankRules.MaskAccountNumber("1234567890"));
        Assert.Equal("****5678", CashBankRules.MaskAccountNumber("00012345678"));
        // Nomor pendek ikut ter-mask penuh — tidak ada celah nomor tampil utuh.
        Assert.Equal("****", CashBankRules.MaskAccountNumber("1234"));
        Assert.Equal("**", CashBankRules.MaskAccountNumber("12"));
        Assert.Equal(string.Empty, CashBankRules.MaskAccountNumber(null));
        Assert.Equal(string.Empty, CashBankRules.MaskAccountNumber("  "));
    }

    // ---------- Selisih & konsistensi statement ----------

    [Fact]
    public void Difference_is_statement_minus_internal_movement()
    {
        Assert.Equal(0m, CashBankRules.ComputeDifference(500000m, 500000m));
        Assert.Equal(150000m, CashBankRules.ComputeDifference(650000m, 500000m));
        Assert.Equal(-150000m, CashBankRules.ComputeDifference(500000m, 650000m));
        Assert.Equal(-1000000m, CashBankRules.ComputeDifference(-400000m, 600000m));
    }

    [Fact]
    public void Statement_is_consistent_when_opening_plus_movement_equals_closing()
    {
        Assert.True(CashBankRules.IsStatementConsistent(1000000m, 250000m, 1250000m));
        Assert.True(CashBankRules.IsStatementConsistent(1000000m, -1000000m, 0m));
        Assert.False(CashBankRules.IsStatementConsistent(1000000m, 250000m, 1250001m));
        Assert.False(CashBankRules.IsStatementConsistent(0m, -1m, 0m));
    }
}
