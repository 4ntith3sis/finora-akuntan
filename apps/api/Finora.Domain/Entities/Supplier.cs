namespace Finora.Domain.Entities;

/// <summary>
/// Pemasok (Phase 7 §5) — master data subledger utang. Bukan akun autentikasi dan tidak
/// dihapus secara fisik setelah memiliki transaksi; lifecycle berakhir dengan deaktivasi
/// agar seluruh histori utang tetap dapat ditelusuri.
/// </summary>
public sealed class Supplier
{
    public Guid Id { get; set; }

    /// <summary>Kode pemasok unik (huruf/angka/dash), mis. SUPP-001.</summary>
    public string SupplierCode { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
    public string? ContactPerson { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public string? TaxIdentificationNumber { get; set; }

    /// <summary>Akun utang default (opsional) — dipakai saat transaksi tidak menentukan akun.</summary>
    public Guid? PayableAccountId { get; set; }
    public Account? PayableAccount { get; set; }

    /// <summary>Syarat bayar dalam hari — dasar default Due Date saat membuat payable.</summary>
    public int PaymentTermsDays { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
