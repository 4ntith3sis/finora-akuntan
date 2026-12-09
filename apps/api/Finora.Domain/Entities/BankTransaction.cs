namespace Finora.Domain.Entities;

public enum BankTransactionType { Receipt = 0, Payment = 1, Transfer = 2 }

/// <summary>Jenis transfer internal (§7.3–7.5). Hanya berlaku untuk <see cref="BankTransactionType.Transfer"/>.</summary>
public enum BankTransferType { CashToBank = 0, BankToCash = 1, BankToBank = 2 }

/// <summary>
/// Transaksi operasional bank Phase 6: penerimaan (BR), pengeluaran (BP), dan transfer
/// internal (TR — kas→bank, bank→kas, bank→bank). Satu baris transfer mewakili SELURUH
/// perpindahan dana sehingga tidak pernah terjadi transaksi ganda, dan jurnal yang dihasilkan
/// (Debit tujuan, Credit sumber) dibuat atomik pada saat posting — sama seperti transaksi kas.
/// </summary>
public sealed class BankTransaction
{
    public Guid Id { get; set; }

    /// <summary>Nomor transaksi backend: BR-/BP-/TR-{tahun}-{urut 6 digit}.</summary>
    public string TransactionNumber { get; set; } = string.Empty;

    public BankTransactionType Type { get; set; }

    /// <summary>Jenis transfer; hanya diisi ketika <see cref="Type"/> = Transfer.</summary>
    public BankTransferType? TransferType { get; set; }

    /// <summary>
    /// Rekening bank utama baris ini: rekening bank pada penerimaan/pengeluaran; pada transfer
    /// = bank sumber (BankToCash/BankToBank) atau bank tujuan (CashToBank).
    /// </summary>
    public Guid BankAccountId { get; set; }
    public BankAccount? BankAccount { get; set; }

    /// <summary>Akun lawan pada penerimaan/pengeluaran bank; null untuk transfer.</summary>
    public Guid? CounterpartAccountId { get; set; }
    public Account? CounterpartAccount { get; set; }

    /// <summary>Sisi sumber transfer (akun COA: kas atau bank); null selain transfer.</summary>
    public Guid? TransferSourceAccountId { get; set; }
    public Account? TransferSourceAccount { get; set; }

    /// <summary>Sisi tujuan transfer (akun COA: kas atau bank); null selain transfer.</summary>
    public Guid? TransferDestinationAccountId { get; set; }
    public Account? TransferDestinationAccount { get; set; }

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
