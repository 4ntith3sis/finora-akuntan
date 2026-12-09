namespace Finora.Domain.Entities;

/// <summary>
/// Status lifecycle aset tetap. Reversed hanya dipakai untuk membatalkan kapitalisasi manual
/// yang belum pernah memiliki penyusutan terposting atau disposal.
/// </summary>
public enum FixedAssetStatus
{
    Draft = 0,
    Active = 1,
    FullyDepreciated = 2,
    Disposed = 3,
    Reversed = 4
}

/// <summary>
/// Phase 9 hanya mengaktifkan straight-line. Declining balance sengaja tidak dimasukkan
/// karena belum ada spesifikasi retrospektif/prospektif yang dapat diuji secara aman.
/// </summary>
public enum DepreciationMethod
{
    StraightLine = 0
}

public enum DepreciationScheduleStatus
{
    Unposted = 0,
    Posted = 1
}

public enum FixedAssetSourceType
{
    Manual = 0,
    PurchaseInvoice = 1
}

public enum AssetDisposalType
{
    Sale = 0,
    WriteOff = 1,
    Retirement = 2
}
