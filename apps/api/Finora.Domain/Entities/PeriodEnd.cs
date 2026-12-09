namespace Finora.Domain.Entities;

/// <summary>
/// Status alur kerja tutup buku (Phase 10). FiscalPeriod.Status tetap menjadi sumber kebenaran
/// operasional; status workflow hanya boleh berubah melalui transisi yang divalidasi backend.
/// </summary>
public enum PeriodEndStatus
{
    NotStarted = 0,
    InProgress = 1,
    ReadyForReview = 2,
    ReadyToClose = 3,
    Closed = 4,
    Reopened = 5
}

/// <summary>Status satu butir checklist validasi tutup buku.</summary>
public enum PeriodChecklistStatus
{
    Pending = 0,
    Passed = 1,
    Warning = 2,
    Failed = 3
}

/// <summary>Hasil keseluruhan satu snapshot validasi backend.</summary>
public enum PeriodValidationOverallStatus
{
    Passed = 0,
    Warning = 1,
    Failed = 2
}

/// <summary>Jenis riwayat penutupan: tutup buku bulanan atau tutup tahun fiskal.</summary>
public enum ClosingType
{
    PeriodEnd = 0,
    YearEnd = 1
}

/// <summary>Status satu baris riwayat penutupan.</summary>
public enum ClosingRecordStatus
{
    Closed = 0,
    Reopened = 1
}

/// <summary>
/// Alur kerja tutup buku per periode fiskal. Satu periode memiliki paling banyak satu workflow.
/// </summary>
public sealed class PeriodEndWorkflow
{
    public Guid Id { get; set; }
    public Guid FiscalPeriodId { get; set; }
    public FiscalPeriod? FiscalPeriod { get; set; }

    public PeriodEndStatus Status { get; set; } = PeriodEndStatus.NotStarted;

    public Guid? StartedBy { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public Guid? SubmittedBy { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public Guid? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public Guid? ClosedBy { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }

    /// <summary>Snapshot validasi terakhir; penutupan selalu menjalankan validasi final baru.</summary>
    public Guid? LastValidationId { get; set; }
    public string? LastValidationHash { get; set; }
    public DateTimeOffset? LastValidatedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Snapshot immutable hasil validasi backend. Checklist disimpan sebagai salinan sehingga
/// hasil yang ditampilkan tetap dapat diaudit meskipun data sumber berubah kemudian.
/// </summary>
public sealed class PeriodEndValidation
{
    public Guid Id { get; set; }
    public Guid FiscalPeriodId { get; set; }
    public FiscalPeriod? FiscalPeriod { get; set; }

    public bool IsYearEnd { get; set; }
    public bool IsFinal { get; set; }
    public PeriodValidationOverallStatus OverallStatus { get; set; }
    public int PassedCount { get; set; }
    public int WarningCount { get; set; }
    public int FailedCount { get; set; }

    /// <summary>Hash data sumber saat validasi dijalankan — dipakai mendeteksi hasil basi.</summary>
    public string DataHash { get; set; } = string.Empty;

    public Guid? RunBy { get; set; }
    public DateTimeOffset RunAt { get; set; }
    public ICollection<PeriodEndChecklistResult> Items { get; set; } = new List<PeriodEndChecklistResult>();
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Satu butir checklist A–H (plus pemeriksaan khusus tahunan) dalam snapshot validasi.</summary>
public sealed class PeriodEndChecklistResult
{
    public Guid Id { get; set; }
    public Guid ValidationId { get; set; }
    public PeriodEndValidation? Validation { get; set; }

    public string AreaCode { get; set; } = string.Empty;
    public string AreaName { get; set; } = string.Empty;
    public PeriodChecklistStatus Status { get; set; }
    public bool IsBlocker { get; set; }
    public string ActualValue { get; set; } = string.Empty;
    public string ExpectedValue { get; set; } = string.Empty;
    public decimal? Difference { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? Reference { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset EvaluatedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Penanda jurnal penyesuaian yang dibuat dari modul tutup buku. Jurnalnya tetap merupakan
/// JournalEntry Phase 3 biasa dengan lifecycle Draft → Posted dan tidak memiliki jalur
/// posting khusus di luar General Journal.
/// </summary>
public sealed class PeriodEndAdjustment
{
    public Guid Id { get; set; }
    public Guid FiscalPeriodId { get; set; }
    public FiscalPeriod? FiscalPeriod { get; set; }
    public Guid JournalEntryId { get; set; }
    public JournalEntry? JournalEntry { get; set; }
    public string? Notes { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Riwayat penutupan. Baris historis tidak pernah dihapus; reopen mengubah status baris aktif
/// dan menyimpan alasan, aktor, serta waktu. Satu periode + jenis penutupan hanya boleh punya
/// satu baris aktif (unique partial index).
/// </summary>
public sealed class PeriodEndClosing
{
    public Guid Id { get; set; }
    public Guid FiscalPeriodId { get; set; }
    public FiscalPeriod? FiscalPeriod { get; set; }
    public ClosingType ClosingType { get; set; }
    public ClosingRecordStatus Status { get; set; } = ClosingRecordStatus.Closed;
    public bool IsActive { get; set; } = true;

    public Guid? FinalValidationId { get; set; }
    public Guid? ClosingJournalId { get; set; }
    public JournalEntry? ClosingJournal { get; set; }
    public Guid? ReversalJournalId { get; set; }
    public JournalEntry? ReversalJournal { get; set; }

    public Guid? ClosedBy { get; set; }
    public DateTimeOffset ClosedAt { get; set; }
    public Guid? ReopenedBy { get; set; }
    public DateTimeOffset? ReopenedAt { get; set; }
    public string? ReopenReason { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Konfigurasi akun penutup tahunan. Akun laba ditahan wajib akun Equity aktif non-header;
/// tidak ada penebakan berdasarkan nama akun.
/// </summary>
public sealed class YearEndClosingSetting
{
    public Guid Id { get; set; }
    public Guid RetainedEarningsAccountId { get; set; }
    public Account? RetainedEarningsAccount { get; set; }
    public Guid? CreatedBy { get; set; }
    public Guid? UpdatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
