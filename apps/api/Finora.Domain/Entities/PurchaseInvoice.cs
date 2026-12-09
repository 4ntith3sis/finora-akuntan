namespace Finora.Domain.Entities;

/// <summary>
/// Faktur pembelian (Phase 8 §6) — cermin faktur penjualan. Posting atomik membuat tepat
/// satu <see cref="Payable"/> dan satu jurnal multi-baris (Debit akun beban/aset per baris
/// / Credit utang). <see cref="SupplierInvoiceReference"/> opsional dan unik per pemasok
/// bila diisi, untuk mencegah pencatatan faktur pemasok yang sama dua kali.
/// </summary>
public sealed class PurchaseInvoice
{
    public Guid Id { get; set; }

    /// <summary>Nomor backend immutable: PI-{tahun}-{urut 6 digit}.</summary>
    public string InvoiceNumber { get; set; } = string.Empty;

    public Guid SupplierId { get; set; }
    public Supplier? Supplier { get; set; }

    /// <summary>Nomor faktur dari pemasok (opsional, unik per pemasok bila diisi).</summary>
    public string? SupplierInvoiceReference { get; set; }

    public DateOnly InvoiceDate { get; set; }
    public DateOnly DueDate { get; set; }

    public string Description { get; set; } = string.Empty;

    /// <summary>Referensi internal/dokumen pendukung (opsional).</summary>
    public string? ReferenceNumber { get; set; }

    public decimal Subtotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal TotalAmount { get; set; }

    public InvoiceStatus Status { get; set; } = InvoiceStatus.Draft;

    /// <summary>Akun utang kontrol (Liabilitas) — sisi credit jurnal pengakuan.</summary>
    public Guid PayableAccountId { get; set; }
    public Account? PayableAccount { get; set; }

    public Guid? PayableId { get; set; }
    public Payable? Payable { get; set; }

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

    public ICollection<PurchaseInvoiceLine> Lines { get; set; } = new List<PurchaseInvoiceLine>();
}
