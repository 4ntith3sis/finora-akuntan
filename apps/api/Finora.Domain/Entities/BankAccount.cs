namespace Finora.Domain.Entities;

/// <summary>
/// Rekening bank perusahaan Phase 6 (§6.1). Terhubung satu-ke-satu ke akun COA Asset.
/// Nomor rekening bersifat sensitif: disimpan untuk keperluan pencocokan statement, tetapi
/// hanya keluar dalam bentuk masked (lihat <c>CashBankRules.MaskAccountNumber</c>) dan tidak
/// pernah ditulis ke audit log. Tidak ada kredensial, PIN, atau data login perbankan.
/// </summary>
public sealed class BankAccount
{
    public Guid Id { get; set; }

    /// <summary>Nama bank (mis. "Bank Central Asia").</summary>
    public string BankName { get; set; } = string.Empty;

    /// <summary>Nama pemilik/label rekening pada bank.</summary>
    public string AccountName { get; set; } = string.Empty;

    /// <summary>Nomor rekening lengkap — TIDAK pernah diecho oleh API, selalu di-mask.</summary>
    public string AccountNumber { get; set; } = string.Empty;

    /// <summary>Akun COA (Asset, non-header, aktif) yang menjadi rekening bank ini — unik satu-ke-satu.</summary>
    public Guid AccountId { get; set; }
    public Account? Account { get; set; }

    public string? BranchName { get; set; }
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
