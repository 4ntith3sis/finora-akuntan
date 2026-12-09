using Finora.Domain.Entities;

namespace Finora.Domain;

/// <summary>
/// Pure General Ledger &amp; Trial Balance rules (Phase 4): signed balance math based on the
/// account's normal balance, Trial Balance column presentation, deterministic transaction
/// ordering, and report range validation. Contains no database access so it stays
/// unit-testable in isolation.
///
/// Konvensi saldo (dipakai KONSISTEN di seluruh laporan Phase 4 — lihat
/// docs/general-ledger-trial-balance.md):
/// saldo ditampilkan sebagai SALDO NORMAL, yaitu nilai positif selalu berada di sisi normal akun.
/// Debit-normal (Asset/Expense): saldo = Debit − Kredit.
/// Credit-normal (Liability/Equity/Revenue): saldo = Kredit − Debit.
/// Saldo negatif = saldo abnormal dan tetap ditampilkan pada sisi lawan, tidak pernah disembunyikan.
/// </summary>
public static class LedgerRules
{
    /// <summary>Saldo signed berdasarkan saldo normal akun: positif = sisi normal, negatif = abnormal.</summary>
    public static decimal SignedBalance(NormalBalance normalBalance, decimal totalDebit, decimal totalCredit) =>
        normalBalance == NormalBalance.Debit ? totalDebit - totalCredit : totalCredit - totalDebit;

    /// <summary>Saldo berjalan/saldo akhir = saldo awal + mutasi signed sesuai saldo normal.</summary>
    public static decimal ClosingBalance(decimal openingBalance, NormalBalance normalBalance,
        decimal totalDebit, decimal totalCredit) =>
        openingBalance + SignedBalance(normalBalance, totalDebit, totalCredit);

    /// <summary>Saldo berjalan berikutnya setelah satu baris mutasi (Phase 4 §5.4).</summary>
    public static decimal NextRunningBalance(decimal runningBalance, decimal debit, decimal credit,
        NormalBalance normalBalance) => runningBalance + SignedBalance(normalBalance, debit, credit);

    /// <summary>
    /// Penempatan kolom Trial Balance dari saldo signed (Phase 4 §6.3). Butuh saldo normal akun:
    /// positif (sisi normal) masuk kolom sisi normal; negatif (saldo abnormal) masuk kolom sisi
    /// lawan dengan nilai absolut — tidak pernah disembunyikan atau dihapus.
    /// </summary>
    public static (decimal Debit, decimal Credit) PresentationColumns(NormalBalance normalBalance,
        decimal signedBalance)
    {
        if (signedBalance >= 0)
            return normalBalance == NormalBalance.Debit ? (signedBalance, 0m) : (0m, signedBalance);
        var abnormal = -signedBalance;
        return normalBalance == NormalBalance.Debit ? (0m, abnormal) : (abnormal, 0m);
    }

    /// <summary>Validasi rentang tanggal laporan: pesan kesalahan atau null bila valid (Phase 4 §7).</summary>
    public static string? ValidateRange(DateOnly? startDate, DateOnly? endDate) =>
        startDate.HasValue && endDate.HasValue && startDate.Value > endDate.Value
            ? "Tanggal awal tidak boleh lebih besar dari tanggal akhir."
            : null;

    /// <summary>Label rentang laporan yang informatif untuk response API dan tampilan periode.</summary>
    public static string FormatRangeLabel(DateOnly? startDate, DateOnly? endDate) =>
        (startDate, endDate) switch
        {
            (null, null) => "Semua tanggal",
            (null, var end) => $"Hingga {end:yyyy-MM-dd}",
            (var start, null) => $"Sejak {start:yyyy-MM-dd}",
            (var start, var end) => $"{start:yyyy-MM-dd} s/d {end:yyyy-MM-dd}",
        };
}
