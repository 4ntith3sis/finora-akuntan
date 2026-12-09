namespace Finora.Domain.Entities;

/// <summary>
/// Baris faktur penjualan. <see cref="LineTotal"/> = round(Quantity × UnitPrice −
/// DiscountAmount, 2). Diskon header tidak disimpan per baris; saat posting dialokasikan
/// proporsional ke baris pendapatan agar jurnal tetap seimbang tanpa akun diskon khusus.
/// </summary>
public sealed class SalesInvoiceLine
{
    public Guid Id { get; set; }

    public Guid SalesInvoiceId { get; set; }
    public SalesInvoice? SalesInvoice { get; set; }

    public int LineNumber { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? Unit { get; set; }

    /// <summary>Kuantitas presisi empat desimal (NUMERIC(18,4)).</summary>
    public decimal Quantity { get; set; }

    public decimal UnitPrice { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal LineTotal { get; set; }

    /// <summary>Akun pendapatan (Revenue) untuk baris ini — sisi credit jurnal.</summary>
    public Guid RevenueAccountId { get; set; }
    public Account? RevenueAccount { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
