using System.Text.RegularExpressions;
using Finora.Domain.Entities;

namespace Finora.Domain;

/// <summary>
/// Aturan murni faktur penjualan &amp; pembelian (Phase 8): format nomor, perimeter baris,
/// diskon, total, alokasi diskon header, dan pemetaan status pembayaran. Tidak mengakses
/// database sehingga dapat diuji terisolasi; endpoint tetap menjadi sumber kebenaran angka.
/// </summary>
public static partial class InvoiceRules
{
    public const string SalesPrefix = "SI";
    public const string PurchasePrefix = "PI";

    [GeneratedRegex(@"^(SI|PI)-(?<year>\d{4})-(?<seq>\d{6})$")]
    private static partial Regex NumberPattern();

    /// <summary>Nomor faktur immutable: {SI|PI}-{tahun}-{urut 6 digit}.</summary>
    public static string FormatNumber(string prefix, int year, int sequence) => $"{prefix}-{year}-{sequence:D6}";

    public static bool TryParseNumber(string? number, out string prefix, out int year, out int sequence)
    {
        prefix = string.Empty;
        year = 0;
        sequence = 0;
        if (number is null) return false;
        var match = NumberPattern().Match(number);
        if (!match.Success) return false;
        prefix = match.Groups[1].Value;
        year = int.Parse(match.Groups["year"].Value);
        sequence = int.Parse(match.Groups["seq"].Value);
        return true;
    }

    /// <summary>Kuantitas wajib positif, presisi maksimal empat desimal (NUMERIC(18,4)).</summary>
    public static string? ValidateQuantity(decimal quantity, int lineNumber)
    {
        if (quantity <= 0m) return $"Baris {lineNumber}: kuantitas harus lebih besar dari nol.";
        if (decimal.Round(quantity, 4) != quantity)
            return $"Baris {lineNumber}: kuantitas maksimal empat desimal.";
        return null;
    }

    /// <summary>Harga satuan non-negatif dan maksimal dua desimal (uang).</summary>
    public static string? ValidateUnitPrice(decimal unitPrice, int lineNumber)
    {
        if (unitPrice < 0m) return $"Baris {lineNumber}: harga satuan tidak boleh negatif.";
        if (!JournalRules.HasMaxTwoDecimals(unitPrice))
            return $"Baris {lineNumber}: harga satuan maksimal dua desimal.";
        return null;
    }

    /// <summary>Diskon baris non-negatif, maksimal dua desimal, dan tidak melebihi nilai kotor baris.</summary>
    public static string? ValidateLineDiscount(decimal quantity, decimal unitPrice, decimal discountAmount,
        int lineNumber)
    {
        if (discountAmount < 0m) return $"Baris {lineNumber}: diskon tidak boleh negatif.";
        if (!JournalRules.HasMaxTwoDecimals(discountAmount))
            return $"Baris {lineNumber}: diskon maksimal dua desimal.";
        if (discountAmount > quantity * unitPrice)
            return $"Baris {lineNumber}: diskon melebihi nilai kotor baris.";
        return null;
    }

    /// <summary>Total baris = round(kuantitas × harga − diskon, 2) dengan pembulatan half-away-from-zero.</summary>
    public static decimal ComputeLineTotal(decimal quantity, decimal unitPrice, decimal discountAmount) =>
        decimal.Round(quantity * unitPrice - discountAmount, 2, MidpointRounding.AwayFromZero);

    /// <summary>Total baris harus positif agar tidak ada baris jurnal bernilai nol.</summary>
    public static string? ValidateLineTotal(decimal lineTotal, int lineNumber) =>
        lineTotal <= 0m ? $"Baris {lineNumber}: total baris harus lebih besar dari nol." : null;

    /// <summary>Validasi lengkap satu baris (kuantitas, harga, diskon, total).</summary>
    public static string? ValidateLine(decimal quantity, decimal unitPrice, decimal discountAmount, int lineNumber)
    {
        var issue = ValidateQuantity(quantity, lineNumber)
            ?? ValidateUnitPrice(unitPrice, lineNumber)
            ?? ValidateLineDiscount(quantity, unitPrice, discountAmount, lineNumber);
        if (issue is not null) return issue;
        return ValidateLineTotal(ComputeLineTotal(quantity, unitPrice, discountAmount), lineNumber);
    }

    public static decimal ComputeSubtotal(IEnumerable<decimal> lineTotals)
    {
        var subtotal = 0m;
        foreach (var lineTotal in lineTotals) subtotal += lineTotal;
        return subtotal;
    }

    /// <summary>Diskon header non-negatif, maksimal dua desimal, dan tidak melebihi subtotal.</summary>
    public static string? ValidateHeaderDiscount(decimal subtotal, decimal discountAmount)
    {
        if (subtotal <= 0m) return "Subtotal faktur harus lebih besar dari nol.";
        if (discountAmount < 0m) return "Diskon faktur tidak boleh negatif.";
        if (!JournalRules.HasMaxTwoDecimals(discountAmount))
            return "Diskon faktur maksimal dua desimal.";
        if (discountAmount > subtotal) return "Diskon faktur tidak boleh melebihi subtotal.";
        return null;
    }

    public static decimal ComputeTotalAmount(decimal subtotal, decimal discountAmount) =>
        subtotal - discountAmount;

    /// <summary>Validasi angka tersimpan: subtotal positif, diskon sah, total = subtotal − diskon, total &gt; 0.</summary>
    public static string? ValidateTotals(decimal subtotal, decimal discountAmount, decimal totalAmount)
    {
        var issue = ValidateHeaderDiscount(subtotal, discountAmount);
        if (issue is not null) return issue;
        if (totalAmount != ComputeTotalAmount(subtotal, discountAmount))
            return "Total faktur tidak konsisten dengan subtotal dan diskon.";
        if (totalAmount <= 0m) return "Total faktur harus lebih besar dari nol.";
        return null;
    }

    /// <summary>
    /// Alokasikan diskon header secara proporsional ke total baris, lalu kembalikan nilai
    /// bersih per baris. Pembulatan dilakukan per sen dengan metode sisa terbesar sehingga
    /// Σ nilai bersih tepat sama dengan TotalAmount dan tidak ada nilai negatif.
    /// </summary>
    public static decimal[] AllocateNetAmounts(IReadOnlyList<decimal> lineTotals, decimal discountAmount)
    {
        if (lineTotals.Count == 0) return [];
        var subtotal = ComputeSubtotal(lineTotals);
        if (subtotal <= 0m) throw new ArgumentOutOfRangeException(nameof(lineTotals), "Subtotal harus positif.");
        var issue = ValidateHeaderDiscount(subtotal, discountAmount);
        if (issue is not null) throw new ArgumentOutOfRangeException(nameof(discountAmount), issue);

        var shares = new decimal[lineTotals.Count];
        var fractions = new decimal[lineTotals.Count];
        for (var index = 0; index < lineTotals.Count; index++)
        {
            var raw = lineTotals[index] * discountAmount / subtotal;
            var cents = decimal.Floor(raw * 100m) / 100m;
            shares[index] = cents;
            fractions[index] = raw - cents;
        }

        var remaining = decimal.Round(discountAmount - ComputeSubtotal(shares), 2);
        var order = Enumerable.Range(0, lineTotals.Count)
            .OrderByDescending(index => fractions[index])
            .ThenBy(index => index)
            .ToArray();
        while (remaining > 0m)
        {
            var progressed = false;
            foreach (var index in order)
            {
                if (remaining <= 0m) break;
                if (shares[index] + 0.01m > lineTotals[index]) continue;
                shares[index] += 0.01m;
                remaining -= 0.01m;
                progressed = true;
            }
            if (!progressed) throw new InvalidOperationException("Alokasi diskon tidak dapat diselesaikan.");
        }

        var result = new decimal[lineTotals.Count];
        for (var index = 0; index < lineTotals.Count; index++)
        {
            result[index] = lineTotals[index] - shares[index];
            if (result[index] < 0m) throw new InvalidOperationException("Nilai bersih baris tidak boleh negatif.");
        }
        return result;
    }

    /// <summary>
    /// Status pembayaran diturunkan dari status subledger: Open → Unpaid, PartiallyPaid →
    /// PartiallyPaid, Paid → Paid. Draft/Reversed (atau AR/AP belum ada) selalu Unpaid.
    /// </summary>
    public static InvoicePaymentStatus DerivePaymentStatus(InvoiceStatus invoiceStatus,
        SubledgerStatus? subledgerStatus) =>
        invoiceStatus != InvoiceStatus.Posted || subledgerStatus is null
            ? InvoicePaymentStatus.Unpaid
            : subledgerStatus switch
            {
                SubledgerStatus.PartiallyPaid => InvoicePaymentStatus.PartiallyPaid,
                SubledgerStatus.Paid => InvoicePaymentStatus.Paid,
                _ => InvoicePaymentStatus.Unpaid
            };

    /// <summary>Hanya faktur Posted yang dihitung sebagai transaksi berjalan pada ringkasan.</summary>
    public static bool IncludedInSummary(InvoiceStatus status) => status == InvoiceStatus.Posted;
}
