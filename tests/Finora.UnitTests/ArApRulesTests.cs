using Finora.Domain;
using Finora.Domain.Entities;

namespace Finora.UnitTests;

/// <summary>
/// Phase 7 — aturan murni AR/AP (§15.1): format &amp; parsing nomor subledger, validasi
/// nominal/jatuh tempo/syarat bayar/kode-nama pihak, matematika alokasi &amp; outstanding,
/// turunan status &amp; Overdue, filter saldo, serta batas lima kategori aging.
/// </summary>
public sealed class ArApRulesTests
{
    // ---------- nomor subledger ----------

    [Fact]
    public void FormatNumber_MenghasilkanNomorUrutEnamDigit()
    {
        Assert.Equal("AR-2026-000001", ArApRules.FormatNumber(ArApRules.ReceivablePrefix, 2026, 1));
        Assert.Equal("AP-2026-000123", ArApRules.FormatNumber(ArApRules.PayablePrefix, 2026, 123));
    }

    [Theory]
    [InlineData("AR-2026-000001", "AR", 2026, 1)]
    [InlineData("AP-2025-999999", "AP", 2025, 999999)]
    public void TryParseNumber_MenerimaNomorValid(string number, string prefix, int year, int sequence)
    {
        Assert.True(ArApRules.TryParseNumber(number, out var parsedPrefix, out var parsedYear, out var parsedSequence));
        Assert.Equal(prefix, parsedPrefix);
        Assert.Equal(year, parsedYear);
        Assert.Equal(sequence, parsedSequence);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("AR-2026-0001")]
    [InlineData("XX-2026-000001")]
    [InlineData("AR-26-000001")]
    [InlineData("AR-2026-000001x")]
    public void TryParseNumber_MenolakNomorTidakValid(string? number)
    {
        Assert.False(ArApRules.TryParseNumber(number, out _, out _, out _));
    }

    // ---------- nominal ----------

    [Theory]
    [InlineData(0, "Nominal harus lebih besar dari nol.")]
    [InlineData(-5000, "Nominal harus lebih besar dari nol.")]
    [InlineData(1000.123, "Nominal uang maksimal dua desimal.")]
    public void ValidateAmount_MenolakNominalTidakValid(decimal amount, string expected)
    {
        Assert.Equal(expected, ArApRules.ValidateAmount(amount));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(9999.99)]
    public void ValidateAmount_MenerimaNominalValid(decimal amount)
    {
        Assert.Null(ArApRules.ValidateAmount(amount));
    }

    // ---------- tanggal jatuh tempo & syarat bayar ----------

    [Fact]
    public void ValidateDueDate_MenolakJatuhTempoSebelumTransaksi()
    {
        var issue = ArApRules.ValidateDueDate(new DateOnly(2026, 1, 15), new DateOnly(2026, 1, 14));
        Assert.Equal("Tanggal jatuh tempo tidak boleh sebelum tanggal transaksi.", issue);
    }

    [Fact]
    public void ValidateDueDate_MenerimaJatuhTempoSamaAtauSetelah()
    {
        var date = new DateOnly(2026, 1, 15);
        Assert.Null(ArApRules.ValidateDueDate(date, date));
        Assert.Null(ArApRules.ValidateDueDate(date, date.AddDays(30)));
    }

    [Fact]
    public void ComputeDueDate_MenambahkanSyaratBayar()
    {
        Assert.Equal(new DateOnly(2026, 2, 14),
            ArApRules.ComputeDueDate(new DateOnly(2026, 1, 15), 30));
        Assert.Equal(new DateOnly(2026, 1, 15),
            ArApRules.ComputeDueDate(new DateOnly(2026, 1, 15), 0));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3651)]
    public void ValidatePaymentTerms_MenolakDiLuasBatas(int days)
    {
        Assert.Equal("Syarat bayar harus antara 0 dan 3650 hari.", ArApRules.ValidatePaymentTerms(days));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(3650)]
    public void ValidatePaymentTerms_MenerimaDiDalamBatas(int days)
    {
        Assert.Null(ArApRules.ValidatePaymentTerms(days));
    }

    // ---------- kode & nama pihak ----------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("A")]
    [InlineData("1bad code!")]
    [InlineData("kode dengan spasi")]
    public void ValidatePartyCode_MenolakKodeTidakValid(string? code)
    {
        Assert.NotNull(ArApRules.ValidatePartyCode(code, "pelanggan"));
    }

    [Theory]
    [InlineData("CUST-001")]
    [InlineData("SUPP_01")]
    [InlineData("C/01")]
    [InlineData("ABC123")]
    public void ValidatePartyCode_MenerimaKodeValid(string code)
    {
        Assert.Null(ArApRules.ValidatePartyCode(code, "pelanggan"));
    }

    [Fact]
    public void ValidatePartyCode_MenolakLebihDari32Karakter()
    {
        Assert.NotNull(ArApRules.ValidatePartyCode(new string('C', 33), "pelanggan"));
        Assert.Null(ArApRules.ValidatePartyCode(new string('C', 32), "pelanggan"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidatePartyName_MenolakNamaKosong(string? name)
    {
        Assert.Equal("Nama pemasok wajib diisi.", ArApRules.ValidatePartyName(name, "pemasok"));
    }

    [Fact]
    public void ValidatePartyName_MenolakLebihDari200Karakter()
    {
        Assert.Equal("Nama pelanggan maksimal 200 karakter.",
            ArApRules.ValidatePartyName(new string('N', 201), "pelanggan"));
        Assert.Null(ArApRules.ValidatePartyName(new string('N', 200), "pelanggan"));
    }

    // ---------- matematika alokasi & outstanding ----------

    [Fact]
    public void ComputeOutstanding_MengurangkanTotalAlokasi()
    {
        Assert.Equal(60_000m, ArApRules.ComputeOutstanding(100_000m, 40_000m));
    }

    [Fact]
    public void ValidateOutstanding_MenolakTotalAlokasiMelebihiNominal()
    {
        Assert.Equal("Total alokasi melebihi nominal transaksi.",
            ArApRules.ValidateOutstanding(100_000m, 100_001m));
        Assert.Null(ArApRules.ValidateOutstanding(100_000m, 100_000m));
    }

    [Fact]
    public void ValidateAllocation_MenolakMelebihiPembayaranTersedia()
    {
        var issue = ArApRules.ValidateAllocation(60_000m, paymentAvailable: 50_000m, outstanding: 100_000m);
        Assert.Equal("Alokasi melebihi nominal pembayaran yang tersedia.", issue);
    }

    [Fact]
    public void ValidateAllocation_MenolakMelebihiOutstanding()
    {
        var issue = ArApRules.ValidateAllocation(60_000m, paymentAvailable: 100_000m, outstanding: 50_000m);
        Assert.Equal("Alokasi melebihi sisa outstanding transaksi.", issue);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1000.555)]
    public void ValidateAllocation_MenolakNominalTidakValid(decimal amount)
    {
        Assert.NotNull(ArApRules.ValidateAllocation(amount, 10_000m, 10_000m));
    }

    [Fact]
    public void ValidateAllocation_MenerimaNominalDalamBatas()
    {
        Assert.Null(ArApRules.ValidateAllocation(50_000m, 50_000m, 50_000m));
    }

    // ---------- turunan status ----------

    [Fact]
    public void StatusAfterAllocation_MenentukanStatusDariSisa()
    {
        Assert.Equal(SubledgerStatus.Open, ArApRules.StatusAfterAllocation(100m, 100m));
        Assert.Equal(SubledgerStatus.PartiallyPaid, ArApRules.StatusAfterAllocation(100m, 40m));
        Assert.Equal(SubledgerStatus.Paid, ArApRules.StatusAfterAllocation(100m, 0m));
    }

    // ---------- Overdue (turunan, tidak disimpan) ----------

    [Fact]
    public void IsOverdue_HanyaUntukTransaksiBerjalanYangLewatJatuhTempo()
    {
        var due = new DateOnly(2026, 3, 1);
        var past = new DateOnly(2026, 3, 2);
        var today = due;

        Assert.True(ArApRules.IsOverdue(SubledgerStatus.Open, due, past));
        Assert.True(ArApRules.IsOverdue(SubledgerStatus.PartiallyPaid, due, past));
        Assert.False(ArApRules.IsOverdue(SubledgerStatus.Open, due, today), "Jatuh tempo tepat pada tanggal laporan belum overdue.");
        Assert.False(ArApRules.IsOverdue(SubledgerStatus.Open, past, due), "Belum jatuh tempo tidak overdue.");
        Assert.False(ArApRules.IsOverdue(SubledgerStatus.Paid, due, past));
        Assert.False(ArApRules.IsOverdue(SubledgerStatus.Draft, due, past));
        Assert.False(ArApRules.IsOverdue(SubledgerStatus.Reversed, due, past));
    }

    // ---------- filter saldo & aging ----------

    [Theory]
    [InlineData(SubledgerStatus.Open, true)]
    [InlineData(SubledgerStatus.PartiallyPaid, true)]
    [InlineData(SubledgerStatus.Paid, true)]
    [InlineData(SubledgerStatus.Draft, false)]
    [InlineData(SubledgerStatus.Reversed, false)]
    public void IncludedInSubledger_MengikutiStatus(SubledgerStatus status, bool expected)
    {
        Assert.Equal(expected, ArApRules.IncludedInSubledger(status));
    }

    [Fact]
    public void IncludedInAging_HanyaBerjalanDenganSisaTagihan()
    {
        Assert.True(ArApRules.IncludedInAging(SubledgerStatus.Open, 10_000m));
        Assert.True(ArApRules.IncludedInAging(SubledgerStatus.PartiallyPaid, 1m));
        Assert.False(ArApRules.IncludedInAging(SubledgerStatus.Open, 0m));
        Assert.False(ArApRules.IncludedInAging(SubledgerStatus.Paid, 0m));
        Assert.False(ArApRules.IncludedInAging(SubledgerStatus.Draft, 10_000m));
        Assert.False(ArApRules.IncludedInAging(SubledgerStatus.Reversed, 10_000m));
    }

    // ---------- kategori aging (§10.1) ----------

    [Theory]
    [InlineData(0, ArApRules.AgingBucket.NotDue)]
    [InlineData(1, ArApRules.AgingBucket.Days1To30)]
    [InlineData(30, ArApRules.AgingBucket.Days1To30)]
    [InlineData(31, ArApRules.AgingBucket.Days31To60)]
    [InlineData(60, ArApRules.AgingBucket.Days31To60)]
    [InlineData(61, ArApRules.AgingBucket.Days61To90)]
    [InlineData(90, ArApRules.AgingBucket.Days61To90)]
    [InlineData(91, ArApRules.AgingBucket.Over90)]
    [InlineData(400, ArApRules.AgingBucket.Over90)]
    public void BucketFor_MengklasifikasikanHariTerlambat(int overdueDays, ArApRules.AgingBucket expected)
    {
        var reportDate = new DateOnly(2026, 3, 31);
        Assert.Equal(expected, ArApRules.BucketFor(reportDate.AddDays(-overdueDays), reportDate));
    }

    [Fact]
    public void BucketFor_JatuhTempoSetelahTanggalLaporan_BelumJatuhTempo()
    {
        var reportDate = new DateOnly(2026, 3, 31);
        Assert.Equal(ArApRules.AgingBucket.NotDue, ArApRules.BucketFor(reportDate.AddDays(15), reportDate));
    }
}
