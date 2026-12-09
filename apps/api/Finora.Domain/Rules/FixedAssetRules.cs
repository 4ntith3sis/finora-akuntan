using System.Text.RegularExpressions;

namespace Finora.Domain;

/// <summary>
/// Aturan murni Fixed Asset Management (Phase 9): validasi nominal, nomor aset, jadwal
/// straight-line deterministik, pembulatan periode terakhir, nilai buku minimum, dan
/// perhitungan gain/loss. Tidak mengakses database agar dapat diuji terpisah.
///
/// Kebijakan penyusutan:
/// - Straight-line, full-month.
/// - Penyusutan pertama dimulai pada bulan kalender SETELAH tanggal kapitalisasi.
/// - Tidak ada penyusutan pada bulan kapitalisasi; tidak ada prorata harian.
/// - Pembulatan bulanan half-away-from-zero dua desimal; periode terakhir menyerap sisa.
/// - Total penyusutan tidak pernah melebihi acquisition cost - residual value.
/// </summary>
public static partial class FixedAssetRules
{
    public const string AssetPrefix = "FA";
    public const int MaxUsefulLifeMonths = 1200;

    [GeneratedRegex(@"^FA-(?<year>\d{4})-(?<seq>\d{6})$")]
    private static partial Regex NumberPattern();

    /// <summary>Nomor aset immutable: FA-{tahun}-{urut 6 digit}.</summary>
    public static string FormatNumber(int year, int sequence) => $"{AssetPrefix}-{year}-{sequence:D6}";

    public static bool TryParseNumber(string? number, out int year, out int sequence)
    {
        year = 0;
        sequence = 0;
        if (number is null) return false;
        var match = NumberPattern().Match(number);
        if (!match.Success) return false;
        year = int.Parse(match.Groups["year"].Value);
        sequence = int.Parse(match.Groups["seq"].Value);
        return true;
    }

    public static bool HasMaxTwoDecimals(decimal value) => decimal.Round(value, 2) == value;

    /// <summary>Validasi acquisition cost, residual value, dan useful life sebelum register disimpan.</summary>
    public static string? ValidateAcquisition(decimal acquisitionCost, decimal residualValue, int usefulLifeMonths)
    {
        if (acquisitionCost <= 0m) return "Harga perolehan harus lebih besar dari nol.";
        if (!HasMaxTwoDecimals(acquisitionCost))
            return "Harga perolehan maksimal dua desimal.";
        if (residualValue < 0m) return "Nilai residu tidak boleh negatif.";
        if (!HasMaxTwoDecimals(residualValue))
            return "Nilai residu maksimal dua desimal.";
        if (residualValue > acquisitionCost)
            return "Nilai residu tidak boleh melebihi harga perolehan.";
        if (usefulLifeMonths <= 0)
            return "Masa manfaat harus lebih besar dari nol bulan.";
        if (usefulLifeMonths > MaxUsefulLifeMonths)
            return $"Masa manfaat maksimal {MaxUsefulLifeMonths} bulan.";
        return null;
    }

    public static string? ValidateDisposal(decimal proceeds)
    {
        if (proceeds < 0m) return "Nilai pelepasan tidak boleh negatif.";
        return HasMaxTwoDecimals(proceeds) ? null : "Nilai pelepasan maksimal dua desimal.";
    }

    /// <summary>Depreciable amount = acquisition cost - residual value.</summary>
    public static decimal DepreciableAmount(decimal acquisitionCost, decimal residualValue) =>
        acquisitionCost - residualValue;

    /// <summary>
    /// Penyusutan bulanan straight-line dua desimal. Nilai nol bila residual value sama
    /// dengan harga perolehan.
    /// </summary>
    public static decimal MonthlyDepreciation(decimal acquisitionCost, decimal residualValue, int usefulLifeMonths)
    {
        if (usefulLifeMonths <= 0)
            throw new ArgumentOutOfRangeException(nameof(usefulLifeMonths), "Masa manfaat harus positif.");
        var depreciable = DepreciableAmount(acquisitionCost, residualValue);
        if (depreciable < 0m)
            throw new ArgumentOutOfRangeException(nameof(residualValue), "Nilai residu melebihi harga perolehan.");
        if (depreciable == 0m) return 0m;
        return decimal.Round(depreciable / usefulLifeMonths, 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>Bulan pertama penyusutan: bulan kalender setelah tanggal kapitalisasi.</summary>
    public static (int Year, int Month) FirstDepreciationPeriod(DateOnly capitalizationDate)
    {
        var next = new DateOnly(capitalizationDate.Year, capitalizationDate.Month, 1).AddMonths(1);
        return (next.Year, next.Month);
    }

    public static DateOnly PeriodEndDate(int year, int month)
    {
        if (year is < 1900 or > 9998) throw new ArgumentOutOfRangeException(nameof(year));
        if (month is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(month));
        return new DateOnly(year, month, DateTime.DaysInMonth(year, month));
    }

    /// <summary>
    /// Jadwal straight-line deterministik. Baris mengikuti urutan bulan; periode terakhir
    /// selalu menyerap sisa pembulatan sehingga accumulated tepat sama dengan depreciable
    /// amount dan closing book value tepat sama dengan residual value.
    /// </summary>
    public static IReadOnlyList<StraightLineScheduleRow> BuildStraightLineSchedule(
        decimal acquisitionCost, decimal residualValue, int usefulLifeMonths, int startYear, int startMonth)
    {
        var validation = ValidateAcquisition(acquisitionCost, residualValue, usefulLifeMonths);
        if (validation is not null) throw new ArgumentException(validation);
        if (startMonth is < 1 or > 12) throw new ArgumentOutOfRangeException(nameof(startMonth));

        var depreciable = DepreciableAmount(acquisitionCost, residualValue);
        if (depreciable == 0m) return [];

        var monthly = MonthlyDepreciation(acquisitionCost, residualValue, usefulLifeMonths);
        var rows = new List<StraightLineScheduleRow>(usefulLifeMonths);
        var opening = acquisitionCost;
        var accumulated = 0m;

        for (var index = 0; index < usefulLifeMonths; index++)
        {
            var period = new DateOnly(startYear, startMonth, 1).AddMonths(index);
            var remaining = depreciable - accumulated;
            var amount = index == usefulLifeMonths - 1
                ? remaining
                : decimal.Min(monthly, remaining);
            if (amount < 0m) amount = 0m;

            accumulated += amount;
            var closing = acquisitionCost - accumulated;
            rows.Add(new StraightLineScheduleRow(period.Year, period.Month, PeriodEndDate(period.Year, period.Month),
                opening, amount, accumulated, closing));
            opening = closing;
        }

        return rows;
    }

    /// <summary>Gain/loss signed: positif = gain, negatif = loss.</summary>
    public static decimal GainLoss(decimal proceeds, decimal netBookValue) => proceeds - netBookValue;

    public static decimal NetBookValue(decimal acquisitionCost, decimal accumulatedDepreciation) =>
        acquisitionCost - accumulatedDepreciation;

    public static bool IsFullyDepreciated(decimal acquisitionCost, decimal residualValue,
        decimal accumulatedDepreciation) =>
        accumulatedDepreciation >= DepreciableAmount(acquisitionCost, residualValue);
}

/// <summary>Satu baris jadwal straight-line yang dihasilkan aturan domain.</summary>
public sealed record StraightLineScheduleRow(int Year, int Month, DateOnly PeriodDate, decimal OpeningBookValue,
    decimal DepreciationAmount, decimal AccumulatedDepreciation, decimal ClosingBookValue);
