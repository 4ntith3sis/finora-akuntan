using System.Text.RegularExpressions;
using Finora.Domain.Entities;

namespace Finora.Domain;

/// <summary>
/// Aturan murni modul Accounts Receivable &amp; Accounts Payable (Phase 7): format nomor
/// subledger, validasi nominal &amp; tanggal jatuh tempo, kode pihak, turunan status dan
/// Overdue, kalkulasi aging, serta matematika outstanding/alokasi. Tidak mengakses
/// database sehingga unit-testable secara terisolasi.
/// </summary>
public static partial class ArApRules
{
    public const string ReceivablePrefix = "AR";
    public const string PayablePrefix = "AP";

    [GeneratedRegex(@"^(AR|AP)-(?<year>\d{4})-(?<seq>\d{6})$")]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9\-_/]{1,31}$")]
    private static partial Regex PartyCodePattern();

    /// <summary>Format nomor subledger: {AR|AP}-{tahun}-{urut 6 digit}, contoh AR-2026-000001.</summary>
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

    /// <summary>Nominal tagihan wajib lebih besar dari nol dan maksimal dua desimal (NUMERIC(20,2)).</summary>
    public static string? ValidateAmount(decimal amount)
    {
        if (amount <= 0m) return "Nominal harus lebih besar dari nol.";
        if (!JournalRules.HasMaxTwoDecimals(amount)) return "Nominal uang maksimal dua desimal.";
        return null;
    }

    /// <summary>Tanggal jatuh tempo tidak boleh sebelum tanggal transaksi (§6.4 "Due Date tidak invalid").</summary>
    public static string? ValidateDueDate(DateOnly transactionDate, DateOnly dueDate) =>
        dueDate < transactionDate
            ? "Tanggal jatuh tempo tidak boleh sebelum tanggal transaksi."
            : null;

    /// <summary>Default jatuh tempo = tanggal transaksi + syarat bayar pelanggan/pemasok (hari ≥ 0).</summary>
    public static DateOnly ComputeDueDate(DateOnly transactionDate, int paymentTermsDays) =>
        transactionDate.AddDays(paymentTermsDays);

    /// <summary>Syarat bayar pelanggan/pemasok: 0 sampai 3650 hari (10 tahun).</summary>
    public static string? ValidatePaymentTerms(int paymentTermsDays) =>
        paymentTermsDays is < 0 or > 3650 ? "Syarat bayar harus antara 0 dan 3650 hari." : null;

    /// <summary>Kode pelanggan/pemasok: wajib, 2–32 karakter, huruf/angka dengan dash/underscore/slash.</summary>
    public static string? ValidatePartyCode(string? code, string label)
    {
        if (string.IsNullOrWhiteSpace(code)) return $"Kode {label} wajib diisi.";
        var trimmed = code.Trim();
        if (trimmed.Length > 32) return $"Kode {label} maksimal 32 karakter.";
        if (!PartyCodePattern().IsMatch(trimmed))
            return $"Kode {label} hanya boleh berisi huruf, angka, dash, underscore, atau slash.";
        return null;
    }

    /// <summary>Nama pihak wajib diisi dan maksimal 200 karakter.</summary>
    public static string? ValidatePartyName(string? name, string label)
    {
        if (string.IsNullOrWhiteSpace(name)) return $"Nama {label} wajib diisi.";
        if (name.Trim().Length > 200) return $"Nama {label} maksimal 200 karakter.";
        return null;
    }

    /// <summary>
    /// Validasi alokasi pembayaran (§8.4): nominal valid, tidak melebihi nominal pembayaran
    /// yang tersedia, dan tidak melebihi outstanding transaksi yang dialokasikan.
    /// </summary>
    public static string? ValidateAllocation(decimal amount, decimal paymentAvailable, decimal outstanding)
    {
        var amountIssue = ValidateAmount(amount);
        if (amountIssue is not null) return amountIssue;
        if (amount > paymentAvailable) return "Alokasi melebihi nominal pembayaran yang tersedia.";
        if (amount > outstanding) return "Alokasi melebihi sisa outstanding transaksi.";
        return null;
    }

    /// <summary>Outstanding tersimpan = OriginalAmount − Σ alokasi (harus ≥ 0).</summary>
    public static decimal ComputeOutstanding(decimal originalAmount, decimal allocatedTotal) =>
        originalAmount - allocatedTotal;

    /// <summary>Angka ulang outstanding wajib ≥ 0 — pelanggaran berarti data tidak konsisten.</summary>
    public static string? ValidateOutstanding(decimal originalAmount, decimal allocatedTotal) =>
        allocatedTotal > originalAmount
            ? "Total alokasi melebihi nominal transaksi."
            : null;

    /// <summary>Status hasil alokasi: 0 → Paid, sebagian → PartiallyPaid, belum tersentuh → Open.</summary>
    public static SubledgerStatus StatusAfterAllocation(decimal originalAmount, decimal outstandingAmount)
    {
        if (outstandingAmount <= 0m) return SubledgerStatus.Paid;
        return outstandingAmount < originalAmount ? SubledgerStatus.PartiallyPaid : SubledgerStatus.Open;
    }

    /// <summary>
    /// Overdue DITURUNKAN (§6.5): hanya transaksi berjalan (Open/PartiallyPaid) yang jatuh
    /// tempo sebelum tanggal laporan dan masih memiliki outstanding. Tidak pernah disimpan.
    /// </summary>
    public static bool IsOverdue(SubledgerStatus status, DateOnly dueDate, DateOnly reportDate) =>
        status is SubledgerStatus.Open or SubledgerStatus.PartiallyPaid && dueDate < reportDate;

    /// <summary>Status yang memengaruhi saldo subledger: bukan Draft dan bukan Reversed.</summary>
    public static bool IncludedInSubledger(SubledgerStatus status) =>
        status is not SubledgerStatus.Draft and not SubledgerStatus.Reversed;

    /// <summary>Baris masuk aging (§10.2): berjalan dengan outstanding > 0 (Paid/Draft/Reversed gugur).</summary>
    public static bool IncludedInAging(SubledgerStatus status, decimal outstandingAmount) =>
        status is SubledgerStatus.Open or SubledgerStatus.PartiallyPaid && outstandingAmount > 0m;

    /// <summary>Kategori aging (§10.1): Not Due · 1–30 · 31–60 · 61–90 · &gt; 90 hari.</summary>
    public enum AgingBucket { NotDue, Days1To30, Days31To60, Days61To90, Over90 }

    /// <summary>
    /// Kategori satu transaksi dari DueDate vs ReportDate. Hari terlambat ≤ 0 = belum jatuh
    /// tempo (termasuk jatuh tempo tepat pada tanggal laporan).
    /// </summary>
    public static AgingBucket BucketFor(DateOnly dueDate, DateOnly reportDate)
    {
        var overdueDays = reportDate.DayNumber - dueDate.DayNumber;
        if (overdueDays <= 0) return AgingBucket.NotDue;
        if (overdueDays <= 30) return AgingBucket.Days1To30;
        if (overdueDays <= 60) return AgingBucket.Days31To60;
        if (overdueDays <= 90) return AgingBucket.Days61To90;
        return AgingBucket.Over90;
    }
}
