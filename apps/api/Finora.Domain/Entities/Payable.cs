namespace Finora.Domain.Entities;

/// <summary>
/// Utang usaha manual (Phase 7 §7.2). Efek akuntansi hanya saat Posted: General Journal
/// 2 baris (Debit akun lawan / Credit akun utang) dibuat atomik. <see cref="SubledgerStatus"/>
/// dan <see cref="OutstandingAmount"/> mengikuti aturan yang sama dengan receivable.
/// </summary>
public sealed class Payable
{
    public Guid Id { get; set; }

    /// <summary>Nomor backend: AP-2026-000001.</summary>
    public string PayableNumber { get; set; } = string.Empty;

    public Guid SupplierId { get; set; }
    public Supplier? Supplier { get; set; }

    public DateOnly TransactionDate { get; set; }

    /// <summary>Tanggal jatuh tempo — wajib ≥ TransactionDate; default dari syarat bayar pemasok.</summary>
    public DateOnly DueDate { get; set; }

    public string Description { get; set; } = string.Empty;
    public string? ReferenceNumber { get; set; }

    public decimal OriginalAmount { get; set; }
    public decimal OutstandingAmount { get; set; }

    public SubledgerStatus Status { get; set; } = SubledgerStatus.Draft;

    /// <summary>Akun utang (harus tipe Liability) — sisi credit jurnal pengakuan.</summary>
    public Guid PayableAccountId { get; set; }
    public Account? PayableAccount { get; set; }

    /// <summary>Akun lawan (mis. beban) — sisi debit jurnal pengakuan.</summary>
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
