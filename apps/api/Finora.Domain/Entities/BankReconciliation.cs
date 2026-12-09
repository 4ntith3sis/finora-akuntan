namespace Finora.Domain.Entities;

public enum ReconciliationStatus { Draft = 0, InProgress = 1, Completed = 2 }

/// <summary>
/// Bank Reconciliation Phase 6 (§9). Memasangkan transaksi bank internal Finora dengan baris
/// statement bank yang dicatat manual. Rekonsiliasi HANYA membaca saldo — tidak pernah
/// menulis jurnal atau mengubah saldo; penyelesaian dikontrol oleh validasi selisih.
/// </summary>
public sealed class BankReconciliation
{
    public Guid Id { get; set; }

    public Guid BankAccountId { get; set; }
    public BankAccount? BankAccount { get; set; }

    public DateOnly PeriodStart { get; set; }
    public DateOnly PeriodEnd { get; set; }

    /// <summary>Saldo awal menurut statement bank (input pengguna).</summary>
    public decimal OpeningBalance { get; set; }

    /// <summary>Saldo akhir menurut statement bank (input pengguna).</summary>
    public decimal ClosingBalance { get; set; }

    public ReconciliationStatus Status { get; set; } = ReconciliationStatus.Draft;

    public Guid? CreatedBy { get; set; }
    public Guid? CompletedBy { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    public ICollection<StatementLine> Lines { get; set; } = new List<StatementLine>();
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
