namespace Finora.Domain.Entities;

public enum StatementMatchStatus { Unmatched = 0, Matched = 1 }

/// <summary>
/// Satu baris pada bank statement (§9.2), dicatat manual per rekonsiliasi. <see cref="Debit"/>
/// = penarikan (mengurangi saldo bank), <see cref="Credit"/> = setoran (menambah saldo bank) —
/// sesuai perspektif rekening koran. Pencocokan bersifat satu-ke-satu: satu baris maksimal
/// satu transaksi internal, dan satu transaksi maksimal dipakai pada satu baris (unique index
/// pada <see cref="MatchedTransactionId"/>). Baris yang sudah matched tidak dapat dihapus.
/// </summary>
public sealed class StatementLine
{
    public Guid Id { get; set; }

    public Guid ReconciliationId { get; set; }
    public BankReconciliation? Reconciliation { get; set; }

    public DateOnly TransactionDate { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? ReferenceNumber { get; set; }

    /// <summary>Nominal penarikan (keluar); nol jika baris adalah setoran.</summary>
    public decimal Debit { get; set; }

    /// <summary>Nominal setoran (masuk); nol jika baris adalah penarikan.</summary>
    public decimal Credit { get; set; }

    public string? ExternalReference { get; set; }

    public StatementMatchStatus MatchStatus { get; set; } = StatementMatchStatus.Unmatched;
    public Guid? MatchedTransactionId { get; set; }
    public BankTransaction? MatchedTransaction { get; set; }
    public Guid? MatchedBy { get; set; }
    public DateTimeOffset? MatchedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
