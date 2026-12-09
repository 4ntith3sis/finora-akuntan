using Finora.Domain.Entities;

namespace Finora.Domain;

/// <summary>
/// Aturan murni alur tutup buku Phase 10. Semua transisi status, kebijakan blocker/warning,
/// validasi alasan reopen, dan validasi akun penutup dapat diuji tanpa database.
/// </summary>
public static class PeriodEndRules
{
    /// <summary>Id tetap untuk baris tunggal konfigurasi akun penutup.</summary>
    public static readonly Guid DefaultYearEndSettingId = Guid.Parse("2ec84f1b-f7c4-4c5f-a1d2-6f1b8a8f10ea");

    public static readonly string[] MonthlyAreas = ["A", "B", "C", "D", "E", "F", "G", "H"];

    /// <summary>Transisi workflow yang diizinkan. Selain peta ini selalu ditolak.</summary>
    public static string? ValidateTransition(PeriodEndStatus from, PeriodEndStatus to) => (from, to) switch
    {
        (PeriodEndStatus.NotStarted, PeriodEndStatus.InProgress) => null,
        (PeriodEndStatus.Reopened, PeriodEndStatus.InProgress) => null,
        (PeriodEndStatus.InProgress, PeriodEndStatus.ReadyForReview) => null,
        (PeriodEndStatus.ReadyForReview, PeriodEndStatus.ReadyToClose) => null,
        (PeriodEndStatus.ReadyForReview, PeriodEndStatus.InProgress) => null,
        (PeriodEndStatus.ReadyToClose, PeriodEndStatus.InProgress) => null,
        (PeriodEndStatus.ReadyToClose, PeriodEndStatus.Closed) => null,
        (PeriodEndStatus.Closed, PeriodEndStatus.Reopened) => null,
        _ => $"Transisi status tutup buku dari {from} ke {to} tidak diizinkan."
    };

    /// <summary>Penutupan hanya boleh jika tidak ada butir blocker yang gagal.</summary>
    public static bool CanClose(PeriodValidationOverallStatus overall) =>
        overall != PeriodValidationOverallStatus.Failed;

    public static string OverallLabel(PeriodValidationOverallStatus status) => status switch
    {
        PeriodValidationOverallStatus.Passed => "Lulus",
        PeriodValidationOverallStatus.Warning => "Lulus dengan peringatan",
        _ => "Gagal"
    };

    /// <summary>Alasan reopen wajib, tidak kosong, dan maksimal 500 karakter.</summary>
    public static string? ValidateReopenReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return "Alasan pembukaan kembali periode wajib diisi.";
        if (reason.Trim().Length > 500) return "Alasan pembukaan kembali maksimal 500 karakter.";
        return null;
    }

    /// <summary>Akun penutup tahunan harus akun Equity aktif dan non-header.</summary>
    public static string? ValidateClosingAccount(Account? account)
    {
        if (account is null) return "Akun laba ditahan tidak ditemukan.";
        if (!account.IsActive) return $"Akun {account.AccountCode} tidak aktif.";
        if (account.IsHeader) return $"Akun {account.AccountCode} adalah akun header dan tidak dapat dipakai sebagai akun penutup.";
        if (account.AccountType != AccountType.Equity)
            return $"Akun {account.AccountCode} harus bertipe Ekuitas.";
        return null;
    }

    /// <summary>Item gagal hanya memblokir bila ditandai blocker; warning tidak memblokir.</summary>
    public static bool BlocksClosing(PeriodChecklistStatus status, bool isBlocker) =>
        isBlocker && status == PeriodChecklistStatus.Failed;

    /// <summary>Status agregat dari butir-butir checklist.</summary>
    public static PeriodValidationOverallStatus Overall(IEnumerable<(PeriodChecklistStatus Status, bool IsBlocker)> items)
    {
        var list = items.ToList();
        if (list.Any(x => BlocksClosing(x.Status, x.IsBlocker))) return PeriodValidationOverallStatus.Failed;
        if (list.Any(x => x.Status == PeriodChecklistStatus.Warning)) return PeriodValidationOverallStatus.Warning;
        return PeriodValidationOverallStatus.Passed;
    }

    /// <summary>Label tampilan status workflow.</summary>
    public static string StatusLabel(PeriodEndStatus status) => status switch
    {
        PeriodEndStatus.NotStarted => "Belum dimulai",
        PeriodEndStatus.InProgress => "Sedang berjalan",
        PeriodEndStatus.ReadyForReview => "Siap direview",
        PeriodEndStatus.ReadyToClose => "Siap ditutup",
        PeriodEndStatus.Closed => "Ditutup",
        PeriodEndStatus.Reopened => "Dibuka kembali",
        _ => status.ToString()
    };
}
