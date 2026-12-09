namespace Finora.Domain.Entities;

/// <summary>
/// Kategori aset tetap beserta akun default. Akun disimpan sebagai FK ke COA existing;
/// tidak ada nama akun yang di-hardcode oleh modul aset.
/// </summary>
public sealed class FixedAssetCategory
{
    public Guid Id { get; set; }
    public string CategoryCode { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string? Description { get; set; }

    public Guid AssetAccountId { get; set; }
    public Account? AssetAccount { get; set; }

    public Guid AccumulatedDepreciationAccountId { get; set; }
    public Account? AccumulatedDepreciationAccount { get; set; }

    public Guid DepreciationExpenseAccountId { get; set; }
    public Account? DepreciationExpenseAccount { get; set; }

    /// <summary>Akun pendapatan gain on disposal (opsional; wajib dipilih saat ada gain).</summary>
    public Guid? GainOnDisposalAccountId { get; set; }
    public Account? GainOnDisposalAccount { get; set; }

    /// <summary>Akun beban loss on disposal (opsional; wajib dipilih saat ada loss).</summary>
    public Guid? LossOnDisposalAccountId { get; set; }
    public Account? LossOnDisposalAccount { get; set; }

    public int DefaultUsefulLifeMonths { get; set; }
    public DepreciationMethod DefaultDepreciationMethod { get; set; } = DepreciationMethod.StraightLine;
    public bool IsActive { get; set; } = true;

    public ICollection<FixedAsset> Assets { get; set; } = new List<FixedAsset>();
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
