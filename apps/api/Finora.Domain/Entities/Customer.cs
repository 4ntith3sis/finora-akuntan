namespace Finora.Domain.Entities;

/// <summary>
/// Pelanggan (Phase 7 §4) — master data subledger piutang. Bukan akun autentikasi:
/// baris ini tidak memiliki kredensial login dan tidak pernah menjadi User. Pelanggan
/// tidak dihapus secara fisik setelah memiliki transaksi; lifecycle berakhir dengan
/// nonaktif (deaktivasi) agar seluruh histori piutang tetap dapat ditelusuri.
/// </summary>
public sealed class Customer
{
    public Guid Id { get; set; }

    /// <summary>Kode pelanggan unik (huruf/angka/dash), mis. CUST-001.</summary>
    public string CustomerCode { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
    public string? ContactPerson { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public string? TaxIdentificationNumber { get; set; }

    /// <summary>Akun piutang default (opsional) — dipakai saat transaksi tidak menentukan akun.</summary>
    public Guid? ReceivableAccountId { get; set; }
    public Account? ReceivableAccount { get; set; }

    /// <summary>Syarat bayar dalam hari — dasar default Due Date saat membuat receivable.</summary>
    public int PaymentTermsDays { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
