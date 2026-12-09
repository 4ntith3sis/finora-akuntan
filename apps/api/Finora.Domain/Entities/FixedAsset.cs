namespace Finora.Domain.Entities;

/// <summary>
/// Register aset tetap. Draft belum menyentuh GL. Aset yang sudah dikapitalisasi menyimpan
/// referensi jurnal sumber (manual) atau jurnal purchase invoice (sumber pembelian), sehingga
/// histori tidak pernah diubah hanya untuk kebutuhan register aset.
/// </summary>
public sealed class FixedAsset
{
    public Guid Id { get; set; }

    /// <summary>Nomor immutable backend: FA-{tahun}-{urut 6 digit}.</summary>
    public string AssetCode { get; set; } = string.Empty;
    public string AssetName { get; set; } = string.Empty;

    public Guid CategoryId { get; set; }
    public FixedAssetCategory? Category { get; set; }

    public string? Description { get; set; }
    public DateOnly AcquisitionDate { get; set; }
    public DateOnly? CapitalizationDate { get; set; }

    public decimal AcquisitionCost { get; set; }
    public decimal ResidualValue { get; set; }
    public int UsefulLifeMonths { get; set; }
    public DepreciationMethod DepreciationMethod { get; set; } = DepreciationMethod.StraightLine;

    public Guid AssetAccountId { get; set; }
    public Account? AssetAccount { get; set; }

    public Guid AccumulatedDepreciationAccountId { get; set; }
    public Account? AccumulatedDepreciationAccount { get; set; }

    public Guid DepreciationExpenseAccountId { get; set; }
    public Account? DepreciationExpenseAccount { get; set; }

    public Guid? GainOnDisposalAccountId { get; set; }
    public Account? GainOnDisposalAccount { get; set; }

    public Guid? LossOnDisposalAccountId { get; set; }
    public Account? LossOnDisposalAccount { get; set; }

    public string? Location { get; set; }
    public string? SerialNumber { get; set; }
    public string? SupplierReference { get; set; }

    public FixedAssetSourceType SourceType { get; set; } = FixedAssetSourceType.Manual;

    /// <summary>Faktur pembelian sumber (hanya bila SourceType = PurchaseInvoice).</summary>
    public Guid? PurchaseInvoiceId { get; set; }
    public PurchaseInvoice? PurchaseInvoice { get; set; }

    /// <summary>Baris faktur pembelian sumber. Tidak unik untuk mendukung kapitalisasi parsial.</summary>
    public Guid? PurchaseInvoiceLineId { get; set; }
    public PurchaseInvoiceLine? PurchaseInvoiceLine { get; set; }

    /// <summary>Akun lawan manual yang dipilih eksplisit saat kapitalisasi manual.</summary>
    public Guid? CapitalizationCounterpartAccountId { get; set; }
    public Account? CapitalizationCounterpartAccount { get; set; }

    public FixedAssetStatus Status { get; set; } = FixedAssetStatus.Draft;

    /// <summary>
    /// Jurnal kapitalisasi manual, atau jurnal purchase invoice sumber untuk aset pembelian.
    /// Untuk aset pembelian jurnal ini dapat dipakai bersama beberapa aset dari satu faktur.
    /// </summary>
    public Guid? CapitalizationJournalId { get; set; }
    public JournalEntry? CapitalizationJournal { get; set; }

    public Guid? ReversalJournalId { get; set; }
    public JournalEntry? ReversalJournal { get; set; }

    public Guid? CreatedBy { get; set; }
    public Guid? CapitalizedBy { get; set; }
    public Guid? ReversedBy { get; set; }
    public DateTimeOffset? CapitalizedAt { get; set; }
    public DateTimeOffset? ReversedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public ICollection<DepreciationSchedule> DepreciationSchedules { get; set; } = new List<DepreciationSchedule>();
    public FixedAssetDisposal? Disposal { get; set; }
}
