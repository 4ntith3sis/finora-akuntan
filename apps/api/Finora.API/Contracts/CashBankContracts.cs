using Finora.Domain.Entities;

namespace Finora.API.Contracts;

// ============================================================================
// Cash & Bank Management (Phase 6) — kontrak DTO. Nomor rekening bank tidak
// pernah diecho penuh: selalu AccountNumberMasked (4 digit terakhir, §6.2).
// ============================================================================

// ---------- Registry rekening kas / bank ----------

/// <summary>Request membuat/membarui rekening kas (§5.1). AccountId menunjuk akun COA aktif non-header.</summary>
public sealed record CashAccountRequest(Guid AccountId, string? Description, bool IsActive = true);

/// <summary>Saldo berbasis jurnal Posted pada rentang (bukan saldo tersimpan).</summary>
public sealed record AccountBalanceDto(decimal OpeningBalance, decimal TotalDebit, decimal TotalCredit,
    decimal ClosingBalance);

/// <summary>Rekening kas + saldo GL. Kode/nama akun selalu di-join dari COA (tanpa duplikasi).</summary>
public sealed record CashAccountDto(Guid Id, Guid AccountId, string AccountCode, string AccountName,
    string? Description, bool IsActive, AccountBalanceDto Balance, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Request membuat/membarui rekening bank (§6.1). AccountNumber null saat update = nomor tetap.</summary>
public sealed record BankAccountRequest(string BankName, string AccountName, string? AccountNumber,
    Guid AccountId, string? BranchName, string? Description, bool IsActive = true);

/// <summary>Rekening bank + saldo GL. Nomor rekening hanya dalam bentuk masked.</summary>
public sealed record BankAccountDto(Guid Id, string BankName, string AccountName, string AccountNumberMasked,
    Guid AccountId, string AccountCode, string CoaAccountName, string? BranchName, string? Description,
    bool IsActive, AccountBalanceDto Balance, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

// ---------- Transaksi kas ----------

/// <summary>Request membuat/membarui penerimaan atau pengeluaran kas (§5.3).</summary>
public sealed record CashTransactionRequest(DateOnly TransactionDate, Guid CashAccountId,
    Guid CounterpartAccountId, string Description, string? ReferenceNumber, decimal Amount);

/// <summary>Item riwayat kas — termasuk transfer kas↔bank (kind TransferIn/TransferOut) dari tabel bank.</summary>
public sealed record CashMovementDto(
    Guid Id,
    string TransactionNumber,
    string Kind, // Receipt | Payment | TransferIn | TransferOut
    DateOnly TransactionDate,
    string Description,
    string? ReferenceNumber,
    decimal Amount,
    JournalStatus Status,
    string CounterpartLabel,
    Guid? JournalId,
    string? JournalNumber,
    string? CreatedByName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PostedAt,
    DateTimeOffset? ReversedAt);

/// <summary>Detail transaksi kas (hanya baris CashTransactions — transfer dibuka lewat /bank/transactions).</summary>
public sealed record CashTransactionDto(
    Guid Id, string TransactionNumber, CashTransactionType Type,
    Guid CashAccountId, string CashAccountCode, string CashAccountName,
    Guid CounterpartAccountId, string CounterpartCode, string CounterpartName,
    DateOnly TransactionDate, string Description, string? ReferenceNumber, decimal Amount,
    JournalStatus Status, Guid? JournalId, string? JournalNumber,
    string? CreatedByName, DateTimeOffset CreatedAt,
    string? PostedByName, DateTimeOffset? PostedAt,
    string? ReversedByName, DateTimeOffset? ReversedAt,
    Guid? ReversalJournalId, string? ReversalJournalNumber);

// ---------- Transaksi bank & transfer ----------

/// <summary>Request penerimaan/pengeluaran bank (§7.1–7.2).</summary>
public sealed record BankTransactionRequest(DateOnly TransactionDate, Guid BankAccountId,
    Guid? CounterpartAccountId, string Description, string? ReferenceNumber, decimal Amount);

/// <summary>
/// Request transfer internal (§7.3–7.5). Sisi yang wajib diisi mengikuti jenis transfer:
/// CashToBank = sourceCash + destinationBank, BankToCash = sourceBank + destinationCash,
/// BankToBank = sourceBank + destinationBank. Backend me-resolve ke akun COA dan
/// memvalidasi sumber ≠ tujuan serta kedua rekening aktif.
/// </summary>
public sealed record BankTransferRequest(BankTransferType TransferType,
    Guid? SourceCashAccountId, Guid? SourceBankAccountId,
    Guid? DestinationCashAccountId, Guid? DestinationBankAccountId,
    DateOnly TransactionDate, string Description, string? ReferenceNumber, decimal Amount);

/// <summary>Detail transaksi bank (penerimaan, pengeluaran, atau transfer).</summary>
public sealed record BankTransactionDto(
    Guid Id, string TransactionNumber, BankTransactionType Type, BankTransferType? TransferType,
    Guid BankAccountId, string BankName, string AccountNumberMasked,
    Guid? CounterpartAccountId, string? CounterpartCode, string? CounterpartName,
    Guid? TransferSourceAccountId, string? TransferSourceCode, string? TransferSourceName,
    Guid? TransferDestinationAccountId, string? TransferDestinationCode, string? TransferDestinationName,
    DateOnly TransactionDate, string Description, string? ReferenceNumber, decimal Amount,
    JournalStatus Status, Guid? JournalId, string? JournalNumber,
    string? CreatedByName, DateTimeOffset CreatedAt,
    string? PostedByName, DateTimeOffset? PostedAt,
    string? ReversedByName, DateTimeOffset? ReversedAt,
    Guid? ReversalJournalId, string? ReversalJournalNumber);

/// <summary>Item riwayat transaksi bank (list) — tanpa sisi COA transfer yang panjang.</summary>
public sealed record BankTransactionListItemDto(
    Guid Id, string TransactionNumber, BankTransactionType Type, BankTransferType? TransferType,
    Guid BankAccountId, string BankName, string AccountNumberMasked,
    string CounterpartLabel,
    DateOnly TransactionDate, string Description, string? ReferenceNumber, decimal Amount,
    JournalStatus Status, Guid? JournalId, string? JournalNumber,
    DateTimeOffset CreatedAt);

/// <summary>Reversal transaksi kas/bank — tanggal reversal opsional (default = tanggal transaksi, §8.5).</summary>
public sealed record TransactionReverseRequest(DateOnly? ReversalDate);

/// <summary>Filter riwayat kas: dua jenis kas + dua arah transfer (transfer terlihat di riwayat kas agar saldo dapat dijelaskan).</summary>
public enum CashHistoryKind { Receipt, Payment, TransferIn, TransferOut }

// ---------- Bank Reconciliation ----------

/// <summary>Request membuat/membarui rekonsiliasi (§9.1–9.2). Rekening bank tidak berubah setelah dibuat.</summary>
public sealed record ReconciliationRequest(Guid BankAccountId, DateOnly PeriodStart, DateOnly PeriodEnd,
    decimal OpeningBalance, decimal ClosingBalance);

/// <summary>Input satu baris statement bank (§9.2). Tepat satu sisi nominal: Debit ATAU Credit.</summary>
public sealed record StatementLineRequest(DateOnly TransactionDate, string Description,
    string? ReferenceNumber, decimal Debit, decimal Credit, string? ExternalReference);

/// <summary>Baris statement + status pencocokannya (nominal transaksi yang cocok disertai bila ada).</summary>
/// <remarks>Nama diawali Bank karena namespace ini juga punya StatementLineDto laporan Phase 5.</remarks>
public sealed record BankStatementLineDto(Guid Id, DateOnly TransactionDate, string Description,
    string? ReferenceNumber, decimal Debit, decimal Credit, string? ExternalReference,
    StatementMatchStatus MatchStatus, Guid? MatchedTransactionId, string? MatchedTransactionNumber,
    decimal? MatchedTransactionAmount, DateOnly? MatchedTransactionDate, string? MatchedByName,
    DateTimeOffset? MatchedAt);

/// <summary>Request match: satu baris statement ↔ satu transaksi internal (exact amount + direction).</summary>
public sealed record MatchRequest(Guid StatementLineId, Guid TransactionId);

/// <summary>Request membatalkan match baris statement (hanya sebelum rekonsiliasi Completed).</summary>
public sealed record UnmatchRequest(Guid StatementLineId);

/// <summary>Transaksi bank internal Posted yang belum cocok — kandidat match pada satu rekonsiliasi.</summary>
public sealed record UnmatchedTransactionDto(Guid Id, string TransactionNumber, BankTransactionType Type,
    BankTransferType? TransferType, DateOnly TransactionDate, string Description, string? ReferenceNumber,
    decimal Amount, decimal EffectOnBank);

/// <summary>
/// Ringkasan rekonsiliasi (§9.6). Difference = mutasi statement − mutasi modul internal;
/// LedgerVariance = mutasi GL − mutasi modul (jurnal di luar modul) dan memblokir penyelesaian.
/// </summary>
public sealed record ReconciliationSummaryDto(
    decimal StatementOpeningBalance,
    decimal StatementClosingBalance,
    decimal StatementMovement,
    bool StatementConsistent,
    decimal InternalLedgerBalance,
    decimal InternalModuleMovement,
    decimal GlMovement,
    decimal LedgerVariance,
    int MatchedCount,
    decimal MatchedNet,
    int UnmatchedStatementCount,
    decimal UnmatchedStatementNet,
    int UnmatchedInternalCount,
    decimal UnmatchedInternalNet,
    decimal Difference,
    bool CanComplete,
    List<string> Blockers);

/// <summary>Detail rekonsiliasi: ringkasan + baris statement + transaksi internal yang belum cocok.</summary>
public sealed record ReconciliationDetailDto(Guid Id, Guid BankAccountId, string BankName,
    string AccountNumberMasked, DateOnly PeriodStart, DateOnly PeriodEnd, ReconciliationStatus Status,
    decimal OpeningBalance, decimal ClosingBalance, List<BankStatementLineDto> Lines,
    List<UnmatchedTransactionDto> UnmatchedTransactions, ReconciliationSummaryDto Summary,
    string? CreatedByName, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    string? CompletedByName, DateTimeOffset? CompletedAt);

/// <summary>Item daftar rekonsiliasi (ringkas — ringkasan selisih dihitung pada detail).</summary>
public sealed record ReconciliationListItemDto(Guid Id, Guid BankAccountId, string BankName,
    string AccountNumberMasked, DateOnly PeriodStart, DateOnly PeriodEnd, ReconciliationStatus Status,
    decimal OpeningBalance, decimal ClosingBalance, int LineCount, int MatchedCount);
