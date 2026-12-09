namespace Finora.Domain.Entities;

/// <summary>
/// Registry akun kas Phase 6: penunjuk satu-ke-satu ke akun COA (§5.1). Tabel ini TIDAK
/// menyimpan kode/nama akun — selalu di-join ke <see cref="Account"/> agar tidak ada
/// duplikasi sumber data COA. Menonaktifkan rekening tidak menghapus histori transaksi.
/// </summary>
public sealed class CashAccount
{
    public Guid Id { get; set; }

    /// <summary>Akun COA (Asset, non-header, aktif) yang menjadi rekening kas ini — unik satu-ke-satu.</summary>
    public Guid AccountId { get; set; }
    public Account? Account { get; set; }

    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
