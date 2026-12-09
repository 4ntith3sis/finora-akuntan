namespace Finora.Domain.Entities;

/// <summary>
/// Baris faktur pembelian. <see cref="AccountId"/> wajib akun Beban atau Aset (non-header,
/// aktif) — bukan akun utang kontrol. Diskon header dialokasikan proporsional ke baris
/// agar jurnal debit = credit utang.
/// </summary>
public sealed class PurchaseInvoiceLine
{
    public Guid Id { get; set; }

    public Guid PurchaseInvoiceId { get; set; }
    public PurchaseInvoice? PurchaseInvoice { get; set; }

    public int LineNumber { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? Unit { get; set; }

    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal LineTotal { get; set; }

    /// <summary>Akun beban atau aset untuk baris ini — sisi debit jurnal.</summary>
    public Guid AccountId { get; set; }
    public Account? Account { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
