using System.Globalization;
using System.Text.RegularExpressions;

namespace Finora.Domain;

/// <summary>
/// Pure General Journal rules: numbering format, totals, line amounts and posting
/// validation. Contains no database access so it stays unit-testable in isolation.
/// </summary>
public static partial class JournalRules
{
    [GeneratedRegex(@"^JV-(?<year>\d{4})-(?<seq>\d{6})$")]
    private static partial Regex NumberPattern();

    /// <summary>Format nomor jurnal: JV-{tahun}-{urut 6 digit}, contoh JV-2026-000001.</summary>
    public static string FormatNumber(int year, int sequence) => $"JV-{year}-{sequence:D6}";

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

    /// <summary>Menjumlahkan seluruh baris jurnal di backend (sumber kebenaran total).</summary>
    public static (decimal Debit, decimal Credit) ComputeTotals(IEnumerable<(decimal Debit, decimal Credit)> lines)
    {
        decimal debit = 0m, credit = 0m;
        foreach (var line in lines)
        {
            debit += line.Debit;
            credit += line.Credit;
        }
        return (debit, credit);
    }

    /// <summary>Nilai uang maksimal dua desimal (NUMERIC(20,2)).</summary>
    public static bool HasMaxTwoDecimals(decimal value) => decimal.Round(value, 2) == value;

    /// <summary>Validasi satu baris: tidak negatif, maksimal dua desimal, hanya satu sisi yang diisi.</summary>
    public static string? ValidateLineAmount(decimal debit, decimal credit, int lineNumber)
    {
        if (debit < 0m || credit < 0m) return $"Baris {lineNumber}: debit dan kredit tidak boleh negatif.";
        if (!HasMaxTwoDecimals(debit) || !HasMaxTwoDecimals(credit)) return $"Baris {lineNumber}: nilai uang maksimal dua desimal.";
        if (debit > 0m && credit > 0m) return $"Baris {lineNumber}: debit dan kredit tidak boleh diisi pada baris yang sama.";
        if (debit == 0m && credit == 0m) return $"Baris {lineNumber}: isi nilai debit atau kredit.";
        return null;
    }

    /// <summary>Validasi minimum saat menyimpan Draft: minimal satu baris.</summary>
    public static string? ValidateDraftLines(int lineCount) =>
        lineCount < 1 ? "Jurnal minimal memiliki satu baris." : null;

    /// <summary>Format angka Indonesia yang deterministik (tidak bergantung budaya server).</summary>
    private static readonly CultureInfo IndonesianCulture = CultureInfo.GetCultureInfo("id-ID");

    /// <summary>Validasi penuh saat posting: minimal dua baris, total positif, dan seimbang.</summary>
    public static string? ValidateForPosting(int lineCount, decimal totalDebit, decimal totalCredit)
    {
        if (lineCount < 2) return "Jurnal yang akan diposting minimal memiliki dua baris.";
        if (totalDebit <= 0m || totalCredit <= 0m) return "Total debit dan total credit harus lebih besar dari nol.";
        if (totalDebit != totalCredit)
        {
            var difference = decimal.Abs(totalDebit - totalCredit).ToString("N0", IndonesianCulture);
            return $"Total debit dan total credit harus sama. Selisih Rp{difference}.";
        }
        return null;
    }

    /// <summary>Tanggal jurnal wajib berada di rentang periode fiskal terkait.</summary>
    public static string? ValidateDateWithinPeriod(DateOnly date, DateOnly periodStart, DateOnly periodEnd) =>
        date < periodStart || date > periodEnd
            ? "Tanggal jurnal berada di luar rentang periode fiskal terkait."
            : null;
}
