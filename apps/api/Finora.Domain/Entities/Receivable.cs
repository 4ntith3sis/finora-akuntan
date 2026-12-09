namespace Finora.Domain.Entities;

/// <summary>
/// Status tersimpan subledger (Phase 7 §6.5/§7.5). <c>Overdue</c> TIDAK disimpan —
/// diturunkan dari DueDate vs tanggal laporan agar tidak pernah tidak konsisten.
/// </summary>
public enum SubledgerStatus
{
    Draft = 0,
    Open = 1,
    PartiallyPaid = 2,
    Paid = 3,
    Reversed = 4
}

/// <summary>
/// Piutang usaha manual (Phase 7 §6.2). Baris ini adalah catatan bisnis; efek akuntansi
/// hanya terjadi saat <see cref="SubledgerStatus.Posted"/>, ketika sebuah General Journal
/// 2 baris (Debit akun piutang / Credit akun lawan) dibuat dan diposting atomik lalu
/// dipautkan lewat <see cref="JournalEntryId"/>. Transaksi Posted tidak diubah/dihapus
/// langsung — koreksi lewat reversal. <see cref="OutstandingAmount"/> tersimpan dan hanya
/// berubah bersama alokasi pembayaran (atomik); angka ulang = OriginalAmount − Σ alokasi.
/// </summary>
public sealed class Receivable
{
    public Guid Id { get; set; }

    /// <summary>Nomor backend: AR-2026-000001 (dialokasikan saat create, §7.6).</summary>
    public string ReceivableNumber { get; set; } = string.Empty;

    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }

    public DateOnly TransactionDate { get; set; }

    /// <summary>Tanggal jatuh tempo — wajib ≥ TransactionDate; default dari syarat bayar pelanggan.</summary>
    public DateOnly DueDate { get; set; }

    public string Description { get; set; } = string.Empty;
    public string? ReferenceNumber { get; set; }

    public decimal OriginalAmount { get; set; }

    /// <summary>Sisa tagihan tersimpan (OriginalAmount − Σ alokasi). Konsistensi diuji per recompute.</summary>
    public decimal OutstandingAmount { get; set; }

    public SubledgerStatus Status { get; set; } = SubledgerStatus.Draft;

    /// <summary>Akun piutang (harus tipe Aset) — sisi debit jurnal pengakuan.</summary>
    public Guid ReceivableAccountId { get; set; }
    public Account? ReceivableAccount { get; set; }

    /// <summary>Akun lawan (mis. pendapatan) — sisi credit jurnal pengakuan.</summary>
    public Guid CounterpartAccountId { get; set; }
    public Account? CounterpartAccount { get; set; }

    public Guid? JournalEntryId { get; set; }
    public JournalEntry? JournalEntry { get; set; }

    public Guid? CreatedBy { get; set; }
    public Guid? PostedBy { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public Guid? ReversedBy { get; set; }
    public DateTimeOffset? ReversedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
