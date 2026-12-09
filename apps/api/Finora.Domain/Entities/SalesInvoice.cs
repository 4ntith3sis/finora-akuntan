namespace Finora.Domain.Entities;

/// <summary>
/// Faktur penjualan (Phase 8 §5) — dokumen bisnis multi-baris. Draft belum memiliki efek
/// akuntansi. Posting atomik membuat tepat satu <see cref="Receivable"/> dan satu jurnal
/// multi-baris (Debit piutang / Credit akun pendapatan per baris) lalu menautkannya lewat
/// <see cref="ReceivableId"/> dan <see cref="JournalEntryId"/>. Koreksi hanya melalui
/// reversal yang membuat jurnal pembalik; dokumen Posted tidak dapat diubah/dihapus.
/// <see cref="TotalAmount"/> = Subtotal (setelah diskon baris) − DiscountAmount header.
/// </summary>
public sealed class SalesInvoice
{
    public Guid Id { get; set; }

    /// <summary>Nomor backend immutable: SI-{tahun}-{urut 6 digit}.</summary>
    public string InvoiceNumber { get; set; } = string.Empty;

    public Guid CustomerId { get; set; }
    public Customer? Customer { get; set; }

    public DateOnly InvoiceDate { get; set; }

    /// <summary>Tanggal jatuh tempo — wajib ≥ InvoiceDate; default dari syarat bayar pelanggan.</summary>
    public DateOnly DueDate { get; set; }

    public string Description { get; set; } = string.Empty;

    /// <summary>Referensi internal/PO pelanggan (opsional).</summary>
    public string? ReferenceNumber { get; set; }

    /// <summary>Σ total baris setelah diskon baris.</summary>
    public decimal Subtotal { get; set; }

    /// <summary>Diskon tingkat dokumen; dialokasikan proporsional ke baris pendapatan.</summary>
    public decimal DiscountAmount { get; set; }

    /// <summary>Subtotal − DiscountAmount; selalu &gt; 0.</summary>
    public decimal TotalAmount { get; set; }

    public InvoiceStatus Status { get; set; } = InvoiceStatus.Draft;

    /// <summary>Akun piutang kontrol (Aset) — sisi debit jurnal pengakuan.</summary>
    public Guid ReceivableAccountId { get; set; }
    public Account? ReceivableAccount { get; set; }

    public Guid? ReceivableId { get; set; }
    public Receivable? Receivable { get; set; }

    public Guid? JournalEntryId { get; set; }
    public JournalEntry? JournalEntry { get; set; }

    public Guid? ReversalJournalId { get; set; }
    public JournalEntry? ReversalJournal { get; set; }

    public Guid? CreatedBy { get; set; }
    public Guid? PostedBy { get; set; }
    public DateTimeOffset? PostedAt { get; set; }
    public Guid? ReversedBy { get; set; }
    public DateTimeOffset? ReversedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public ICollection<SalesInvoiceLine> Lines { get; set; } = new List<SalesInvoiceLine>();
}
