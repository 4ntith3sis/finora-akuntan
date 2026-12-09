namespace Finora.Domain.Entities;

/// <summary>
/// Jadwal penyusutan deterministik per aset per bulan. Baris Posted tidak boleh diedit dan
/// hanya dapat dibuat oleh proses posting yang juga membuat jurnal.
/// </summary>
public sealed class DepreciationSchedule
{
    public Guid Id { get; set; }

    public Guid AssetId { get; set; }
    public FixedAsset? Asset { get; set; }

    public int PeriodYear { get; set; }
    public int PeriodMonth { get; set; }

    /// <summary>Akhir bulan periode (kebijakan full-month).</summary>
    public DateOnly PeriodDate { get; set; }

    public decimal OpeningBookValue { get; set; }
    public decimal DepreciationAmount { get; set; }
    public decimal AccumulatedDepreciation { get; set; }
    public decimal ClosingBookValue { get; set; }

    public DepreciationScheduleStatus Status { get; set; } = DepreciationScheduleStatus.Unposted;

    public Guid? JournalEntryId { get; set; }
    public JournalEntry? JournalEntry { get; set; }

    public Guid? PostedBy { get; set; }
    public DateTimeOffset? PostedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
