namespace Finora.Domain.Entities;

/// <summary>
/// Pelepasan aset tetap. Satu aset hanya dapat memiliki satu disposal (unique AssetId), dan
/// seluruh dampak GL berasal dari satu jurnal disposal yang Posted.
/// </summary>
public sealed class FixedAssetDisposal
{
    public Guid Id { get; set; }

    public Guid AssetId { get; set; }
    public FixedAsset? Asset { get; set; }

    public DateOnly DisposalDate { get; set; }
    public AssetDisposalType DisposalType { get; set; }

    public decimal Proceeds { get; set; }
    public decimal AccumulatedDepreciation { get; set; }
    public decimal NetBookValue { get; set; }
    public decimal GainLoss { get; set; }

    public Guid? ProceedsAccountId { get; set; }
    public Account? ProceedsAccount { get; set; }

    public Guid? GainOnDisposalAccountId { get; set; }
    public Account? GainOnDisposalAccount { get; set; }

    public Guid? LossOnDisposalAccountId { get; set; }
    public Account? LossOnDisposalAccount { get; set; }

    public Guid JournalEntryId { get; set; }
    public JournalEntry? JournalEntry { get; set; }

    public string? Reason { get; set; }
    public Guid? DisposedBy { get; set; }
    public DateTimeOffset? DisposedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
