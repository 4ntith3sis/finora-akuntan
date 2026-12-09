namespace Finora.Domain.Entities;

/// <summary>
/// Siklus hidup dokumen faktur (Phase 8). Terpisah dari status pembayaran: sebuah faktur
/// Posted dapat berstatus pembayaran Unpaid/PartiallyPaid/Paid. Reversed bersifat final
/// dan tidak pernah kembali ke Posted.
/// </summary>
public enum InvoiceStatus
{
    Draft = 0,
    Posted = 1,
    Reversed = 2
}

/// <summary>
/// Status pembayaran faktur yang DITURUNKAN dari subledger AR/AP terkait. Faktur Draft
/// dan Reversed tidak memiliki pembayaran aktif sehingga selalu tampil Unpaid; status
/// akuntansinya tetap dibaca dari <see cref="InvoiceStatus"/>.
/// </summary>
public enum InvoicePaymentStatus
{
    Unpaid = 0,
    PartiallyPaid = 1,
    Paid = 2
}
