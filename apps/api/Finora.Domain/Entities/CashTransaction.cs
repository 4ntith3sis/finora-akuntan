namespace Finora.Domain.Entities;

public enum CashTransactionType { Receipt = 0, Payment = 1 }

/// <summary>
/// Transaksi operasional kas Phase 6 (§5.3). Baris ini adalah catatan bisnis; dampak
/// akuntansi hanya terjadi ketika berstatus <see cref="JournalStatus.Posted"/>, pada saat
/// itu sebuah General Journal 2 baris dibuat dan diposting secara atomik serta dipautkan
/// lewat <see cref="JournalEntryId"/>. Status memakai lifecycle yang sama dengan jurnal
/// Phase 3 (Draft → Posted → Reversed); transaksi Posted tidak pernah diubah/dihapus
/// secara langsung — koreksi lewat reversal (§8.5).
/// </summary>
public sealed class CashTransaction
{
    public Guid Id { get; set; }

    /// <summary>Nomor transaksi backend: CR-2026-000001 (penerimaan) / CP-2026-000001 (pengeluaran).</summary>
    public string TransactionNumber { get; set; } = string.Empty;

    public CashTransactionType Type { get; set; }

    public Guid CashAccountId { get; set; }
    public CashAccount? CashAccount { get; set; }

    /// <summary>Akun lawan transaksi dari COA (bukan rekening kas/bank terdaftar — untuk itu ada transfer).</summary>
    public Guid CounterpartAccountId { get; set; }
    public Account? CounterpartAccount { get; set; }

    public DateOnly TransactionDate { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? ReferenceNumber { get; set; }
    public decimal Amount { get; set; }

    public JournalStatus Status { get; set; } = JournalStatus.Draft;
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
