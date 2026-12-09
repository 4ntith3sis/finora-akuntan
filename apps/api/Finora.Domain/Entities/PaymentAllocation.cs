namespace Finora.Domain.Entities;

/// <summary>Jenis transaksi pembayaran yang menjadi sumber alokasi (Phase 7 §8.3).</summary>
public enum PaymentKind { Cash = 0, Bank = 1 }

/// <summary>
/// Alokasi pembayaran (Phase 7 §8.5): penghubung subledger antara transaksi kas/bank
/// Posted, pihak (customer/supplier), dan receivable/payable beserta nominal yang
/// dialokasikan. Tabel ini TIDAK PERNAH membuat jurnal — jurnal kas/bank sudah dibuat
/// saat pembayaran diposting, sehingga tidak ada duplicate journal. Satu baris selalu
/// menunjuk tepat satu pembayaran (Cash ATAU Bank), tepat satu subjek (Receivable ATAU
/// Payable), dan tepat satu pihak (Customer ATAU Supplier) — dijaga CHECK constraint.
/// </summary>
public sealed class PaymentAllocation
{
    public Guid Id { get; set; }

    public PaymentKind PaymentKind { get; set; }

    /// <summary>Tepat satu dari dua kolom ini terisi (dijaga CHECK + unique index pasangan).</summary>
    public Guid? CashTransactionId { get; set; }
    public CashTransaction? CashTransaction { get; set; }
    public Guid? BankTransactionId { get; set; }
    public BankTransaction? BankTransaction { get; set; }

    /// <summary>Pihak penerima (AR) — tepat satu dari CustomerId/SupplierId terisi.</summary>
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public Guid? SupplierId { get; set; }
    public Supplier? Supplier { get; set; }

    /// <summary>Subjek yang diselesaikan — tepat satu dari ReceivableId/PayableId terisi.</summary>
    public Guid? ReceivableId { get; set; }
    public Receivable? Receivable { get; set; }
    public Guid? PayableId { get; set; }
    public Payable? Payable { get; set; }

    public decimal Amount { get; set; }

    /// <summary>Tanggal efektif alokasi = tanggal transaksi pembayaran (dasar hitung historis).</summary>
    public DateOnly AllocationDate { get; set; }

    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
