using Finora.Domain;
using Finora.Domain.Entities;

namespace Finora.UnitTests;

/// <summary>
/// Phase 8 — aturan murni faktur (§15.8): format nomor, validasi kuantitas/harga/diskon,
/// pembulatan total baris, diskon header, alokasi proporsional yang tepat sen, serta
/// pemetaan status pembayaran dari subledger.
/// </summary>
public sealed class InvoiceRulesTests
{
    // ---------- nomor faktur ----------

    [Fact]
    public void FormatNumber_MenghasilkanNomorUrutEnamDigit()
    {
        Assert.Equal("SI-2026-000001", InvoiceRules.FormatNumber(InvoiceRules.SalesPrefix, 2026, 1));
        Assert.Equal("PI-2026-000123", InvoiceRules.FormatNumber(InvoiceRules.PurchasePrefix, 2026, 123));
    }

    [Theory]
    [InlineData("SI-2026-000001", "SI", 2026, 1)]
    [InlineData("PI-2025-999999", "PI", 2025, 999999)]
    public void TryParseNumber_MenerimaNomorValid(string number, string prefix, int year, int sequence)
    {
        Assert.True(InvoiceRules.TryParseNumber(number, out var parsedPrefix, out var parsedYear,
            out var parsedSequence));
        Assert.Equal(prefix, parsedPrefix);
        Assert.Equal(year, parsedYear);
        Assert.Equal(sequence, parsedSequence);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("SI-2026-1")]
    [InlineData("XX-2026-000001")]
    [InlineData("SI-26-000001")]
    [InlineData("SI-2026-0000001")]
    public void TryParseNumber_MenolakNomorTidakValid(string? number)
    {
        Assert.False(InvoiceRules.TryParseNumber(number, out _, out _, out _));
    }

    // ---------- baris ----------

    [Theory]
    [InlineData(1)]
    [InlineData(0.0001)]
    [InlineData(2.5)]
    public void ValidateQuantity_MenerimaKuantitasPositifEmpatDesimal(double quantity)
    {
        Assert.Null(InvoiceRules.ValidateQuantity((decimal)quantity, 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ValidateQuantity_MenolakNolDanNegatif(int quantity)
    {
        Assert.NotNull(InvoiceRules.ValidateQuantity(quantity, 3));
    }

    [Fact]
    public void ValidateQuantity_MenolakLebihDariEmpatDesimal()
    {
        Assert.NotNull(InvoiceRules.ValidateQuantity(1.00001m, 2));
    }

    [Fact]
    public void ValidateUnitPrice_MenolakNegatifDanTigaDesimal()
    {
        Assert.NotNull(InvoiceRules.ValidateUnitPrice(-0.01m, 1));
        Assert.NotNull(InvoiceRules.ValidateUnitPrice(1_000.123m, 1));
        Assert.Null(InvoiceRules.ValidateUnitPrice(0m, 1));
        Assert.Null(InvoiceRules.ValidateUnitPrice(1_000.99m, 1));
    }

    [Fact]
    public void ValidateLineDiscount_MenolakNegatifTigaDesimalDanMelebihiNilaiKotor()
    {
        Assert.NotNull(InvoiceRules.ValidateLineDiscount(2m, 100m, -1m, 1));
        Assert.NotNull(InvoiceRules.ValidateLineDiscount(2m, 100m, 10.001m, 1));
        Assert.NotNull(InvoiceRules.ValidateLineDiscount(2m, 100m, 200.01m, 1));
        Assert.Null(InvoiceRules.ValidateLineDiscount(2m, 100m, 200m, 1));
    }

    [Theory]
    [InlineData(2, 100, 0, 200)]
    [InlineData(3, 33.33, 10, 89.99)]
    [InlineData(1.5, 99.99, 0, 149.99)] // 149.985 → 149.99 (away from zero)
    [InlineData(1, 0.005, 0, 0.01)]
    public void ComputeLineTotal_MembulatkanDuaDesimal(double quantity, double unitPrice, double discount,
        double expected)
    {
        Assert.Equal((decimal)expected,
            InvoiceRules.ComputeLineTotal((decimal)quantity, (decimal)unitPrice, (decimal)discount));
    }

    [Fact]
    public void ValidateLine_MenolakBarisBernilaiNolAtauNegatif()
    {
        Assert.NotNull(InvoiceRules.ValidateLine(1m, 100m, 100m, 1)); // total 0
        Assert.NotNull(InvoiceRules.ValidateLine(0m, 100m, 0m, 1));
        Assert.Null(InvoiceRules.ValidateLine(1m, 100m, 1m, 1));
    }

    // ---------- total & diskon header ----------

    [Fact]
    public void ValidateHeaderDiscount_MenolakNilaiTidakSah()
    {
        Assert.NotNull(InvoiceRules.ValidateHeaderDiscount(100m, -1m));
        Assert.NotNull(InvoiceRules.ValidateHeaderDiscount(100m, 100.01m));
        Assert.NotNull(InvoiceRules.ValidateHeaderDiscount(100m, 1.001m));
        Assert.NotNull(InvoiceRules.ValidateHeaderDiscount(0m, 0m));
        Assert.Null(InvoiceRules.ValidateHeaderDiscount(100m, 100m));
    }

    [Fact]
    public void ValidateTotals_MemastikanKonsistensiRumus()
    {
        Assert.Null(InvoiceRules.ValidateTotals(100m, 10m, 90m));
        Assert.NotNull(InvoiceRules.ValidateTotals(100m, 10m, 91m));
        Assert.NotNull(InvoiceRules.ValidateTotals(100m, 100m, 0m));
        Assert.Equal(90m, InvoiceRules.ComputeTotalAmount(100m, 10m));
    }

    [Fact]
    public void ComputeSubtotal_MenjumlahkanSemuaBaris()
    {
        Assert.Equal(300.33m, InvoiceRules.ComputeSubtotal([100.11m, 200.22m]));
        Assert.Equal(0m, InvoiceRules.ComputeSubtotal([]));
    }

    [Fact]
    public void AllocateNetAmounts_TanpaDiskon_MengembalikanTotalBaris()
    {
        var result = InvoiceRules.AllocateNetAmounts([100m, 200m, 50m], 0m);
        Assert.Equal([100m, 200m, 50m], result);
    }

    [Fact]
    public void AllocateNetAmounts_MembagiProporsionalDanTepatSen()
    {
        var result = InvoiceRules.AllocateNetAmounts([100m, 100m, 100m], 10m);
        Assert.Equal(290m, result.Sum());
        Assert.Equal([96.66m, 96.67m, 96.67m], result);
        Assert.All(result, value => Assert.True(value >= 0m));
    }

    [Fact]
    public void AllocateNetAmounts_MenanganiPembulatanKecilTanpaSisa()
    {
        var lineTotals = new[] { 0.01m, 0.01m, 0.01m };
        var result = InvoiceRules.AllocateNetAmounts(lineTotals, 0.02m);
        Assert.Equal(0.01m, result.Sum());
        Assert.Equal(lineTotals.Sum() - 0.02m, result.Sum());
        Assert.All(result, value => Assert.True(value >= 0m));
    }

    [Fact]
    public void AllocateNetAmounts_DiskonPenuh_MenghasilkanSemuaNol()
    {
        var result = InvoiceRules.AllocateNetAmounts([100m, 50m], 150m);
        Assert.Equal([0m, 0m], result);
    }

    [Fact]
    public void AllocateNetAmounts_MenolakDiskonTidakSah()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            InvoiceRules.AllocateNetAmounts([100m], -1m));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            InvoiceRules.AllocateNetAmounts([100m], 101m));
        Assert.Empty(InvoiceRules.AllocateNetAmounts([], 0m));
    }

    // ---------- status ----------

    [Theory]
    [InlineData(InvoiceStatus.Draft, null, InvoicePaymentStatus.Unpaid)]
    [InlineData(InvoiceStatus.Posted, SubledgerStatus.Open, InvoicePaymentStatus.Unpaid)]
    [InlineData(InvoiceStatus.Posted, SubledgerStatus.PartiallyPaid, InvoicePaymentStatus.PartiallyPaid)]
    [InlineData(InvoiceStatus.Posted, SubledgerStatus.Paid, InvoicePaymentStatus.Paid)]
    [InlineData(InvoiceStatus.Posted, SubledgerStatus.Reversed, InvoicePaymentStatus.Unpaid)]
    [InlineData(InvoiceStatus.Reversed, SubledgerStatus.Reversed, InvoicePaymentStatus.Unpaid)]
    public void DerivePaymentStatus_MemetakanSubledger(InvoiceStatus invoiceStatus,
        SubledgerStatus? subledgerStatus, InvoicePaymentStatus expected)
    {
        Assert.Equal(expected, InvoiceRules.DerivePaymentStatus(invoiceStatus, subledgerStatus));
    }

    [Fact]
    public void IncludedInSummary_HanyaPosted()
    {
        Assert.True(InvoiceRules.IncludedInSummary(InvoiceStatus.Posted));
        Assert.False(InvoiceRules.IncludedInSummary(InvoiceStatus.Draft));
        Assert.False(InvoiceRules.IncludedInSummary(InvoiceStatus.Reversed));
    }
}
