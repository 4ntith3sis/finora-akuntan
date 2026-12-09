using Finora.Domain.Entities;

namespace Finora.API.Contracts;

// ============================================================================
// Accounts Receivable & Accounts Payable (Phase 7) — kontrak DTO. Tidak ada
// entity database yang diekspos; seluruh response memakai record ini (§11).
// ============================================================================

// ---------- Pelanggan (§4) ----------

/// <summary>Request membuat pelanggan. Status selalu melalui PATCH /status (bukan bagian dari body ini).</summary>
public sealed record CustomerRequest(string CustomerCode, string Name, string? ContactPerson, string? Email,
    string? Phone, string? Address, string? TaxIdentificationNumber, Guid? ReceivableAccountId,
    int PaymentTermsDays);

/// <summary>Request memperbarui pelanggan (tanpa field status — lihat <see cref="StatusRequest"/>).</summary>
public sealed record CustomerUpdateRequest(string CustomerCode, string Name, string? ContactPerson, string? Email,
    string? Phone, string? Address, string? TaxIdentificationNumber, Guid? ReceivableAccountId,
    int PaymentTermsDays);

/// <summary>Daftar pelanggan — termasuk agregat outstanding/receivable dari subledger (satu GROUP BY, tanpa N+1).</summary>
public sealed record CustomerListItemDto(Guid Id, string CustomerCode, string Name, string? ContactPerson,
    string? Email, string? Phone, string? Address, string? TaxIdentificationNumber,
    Guid? ReceivableAccountId, string? ReceivableAccountCode, string? ReceivableAccountName,
    int PaymentTermsDays, bool IsActive, int OpenReceivableCount, decimal OutstandingAmount,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Detail pelanggan — identik dengan item daftar (riwayat dibuka lewat filter /receivables?customerId=).</summary>
public sealed record CustomerDetailDto(Guid Id, string CustomerCode, string Name, string? ContactPerson,
    string? Email, string? Phone, string? Address, string? TaxIdentificationNumber,
    Guid? ReceivableAccountId, string? ReceivableAccountCode, string? ReceivableAccountName,
    int PaymentTermsDays, bool IsActive, int OpenReceivableCount, decimal OutstandingAmount,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

// ---------- Pemasok (§5) ----------

public sealed record SupplierRequest(string SupplierCode, string Name, string? ContactPerson, string? Email,
    string? Phone, string? Address, string? TaxIdentificationNumber, Guid? PayableAccountId,
    int PaymentTermsDays);

public sealed record SupplierUpdateRequest(string SupplierCode, string Name, string? ContactPerson, string? Email,
    string? Phone, string? Address, string? TaxIdentificationNumber, Guid? PayableAccountId,
    int PaymentTermsDays);

public sealed record SupplierListItemDto(Guid Id, string SupplierCode, string Name, string? ContactPerson,
    string? Email, string? Phone, string? Address, string? TaxIdentificationNumber,
    Guid? PayableAccountId, string? PayableAccountCode, string? PayableAccountName,
    int PaymentTermsDays, bool IsActive, int OpenPayableCount, decimal OutstandingAmount,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

public sealed record SupplierDetailDto(Guid Id, string SupplierCode, string Name, string? ContactPerson,
    string? Email, string? Phone, string? Address, string? TaxIdentificationNumber,
    Guid? PayableAccountId, string? PayableAccountCode, string? PayableAccountName,
    int PaymentTermsDays, bool IsActive, int OpenPayableCount, decimal OutstandingAmount,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

// ---------- Receivable (§6) ----------

/// <summary>
/// Request membuat receivable manual (§6.2). DueDate opsional — default = transactionDate +
/// syarat bayar pelanggan. ReceivableAccountId opsional — default = pemetaan akun pelanggan.
/// </summary>
public sealed record ReceivableRequest(Guid CustomerId, DateOnly TransactionDate, DateOnly? DueDate,
    string Description, string? ReferenceNumber, decimal Amount, Guid? ReceivableAccountId,
    Guid CounterpartAccountId);

/// <summary>Item daftar receivable — Overdue diturunkan (bukan status tersimpan, §6.5).</summary>
public sealed record ReceivableListItemDto(Guid Id, string ReceivableNumber, Guid CustomerId,
    string CustomerCode, string CustomerName, DateOnly TransactionDate, DateOnly DueDate,
    string Description, string? ReferenceNumber, decimal OriginalAmount, decimal OutstandingAmount,
    SubledgerStatus Status, bool IsOverdue, Guid ReceivableAccountId, string ReceivableAccountCode,
    string ReceivableAccountName, Guid CounterpartAccountId, string CounterpartCode, string CounterpartName,
    Guid? JournalId, string? JournalNumber, string? CreatedByName, DateTimeOffset CreatedAt);

/// <summary>Detail receivable termasuk riwayat alokasi pembayaran (jurnal drill-down lewat JournalId).</summary>
public sealed record ReceivableDetailDto(Guid Id, string ReceivableNumber, Guid CustomerId,
    string CustomerCode, string CustomerName, DateOnly TransactionDate, DateOnly DueDate,
    string Description, string? ReferenceNumber, decimal OriginalAmount, decimal OutstandingAmount,
    SubledgerStatus Status, bool IsOverdue, Guid ReceivableAccountId, string ReceivableAccountCode,
    string ReceivableAccountName, Guid CounterpartAccountId, string CounterpartCode, string CounterpartName,
    Guid? JournalId, string? JournalNumber, Guid? ReversalJournalId, string? ReversalJournalNumber,
    string? CreatedByName, DateTimeOffset CreatedAt,
    string? PostedByName, DateTimeOffset? PostedAt, string? ReversedByName, DateTimeOffset? ReversedAt,
    List<PaymentAllocationDto> Payments);

// ---------- Payable (§7) — cermin receivable ----------

public sealed record PayableRequest(Guid SupplierId, DateOnly TransactionDate, DateOnly? DueDate,
    string Description, string? ReferenceNumber, decimal Amount, Guid? PayableAccountId,
    Guid CounterpartAccountId);

public sealed record PayableListItemDto(Guid Id, string PayableNumber, Guid SupplierId,
    string SupplierCode, string SupplierName, DateOnly TransactionDate, DateOnly DueDate,
    string Description, string? ReferenceNumber, decimal OriginalAmount, decimal OutstandingAmount,
    SubledgerStatus Status, bool IsOverdue, Guid PayableAccountId, string PayableAccountCode,
    string PayableAccountName, Guid CounterpartAccountId, string CounterpartCode, string CounterpartName,
    Guid? JournalId, string? JournalNumber, string? CreatedByName, DateTimeOffset CreatedAt);

public sealed record PayableDetailDto(Guid Id, string PayableNumber, Guid SupplierId,
    string SupplierCode, string SupplierName, DateOnly TransactionDate, DateOnly DueDate,
    string Description, string? ReferenceNumber, decimal OriginalAmount, decimal OutstandingAmount,
    SubledgerStatus Status, bool IsOverdue, Guid PayableAccountId, string PayableAccountCode,
    string PayableAccountName, Guid CounterpartAccountId, string CounterpartCode, string CounterpartName,
    Guid? JournalId, string? JournalNumber, Guid? ReversalJournalId, string? ReversalJournalNumber,
    string? CreatedByName, DateTimeOffset CreatedAt,
    string? PostedByName, DateTimeOffset? PostedAt, string? ReversedByName, DateTimeOffset? ReversedAt,
    List<PaymentAllocationDto> Payments);

// ---------- Alokasi pembayaran (§8) ----------

/// <summary>
/// Request alokasi (§8.3–8.4): pembayaran Cash/Bank + subjek (Receivable ATAU Payable) +
/// pihak yang wajib cocok dengan pihak transaksi subjek. Endpoint menolak ketidakcocokan.
/// </summary>
public sealed record PaymentAllocationRequest(PaymentKind PaymentKind, Guid PaymentId,
    Guid? ReceivableId, Guid? PayableId, Guid? CustomerId, Guid? SupplierId, decimal Amount);

/// <summary>Baris alokasi — pembayaran, pihak, subjek, dan nominal dalam satu DTO (penghubung subledger §8.5).</summary>
public sealed record PaymentAllocationDto(Guid Id, PaymentKind PaymentKind, Guid PaymentId,
    string PaymentNumber, DateOnly PaymentDate, decimal PaymentAmount, DateOnly AllocationDate,
    decimal Amount, Guid PartyId, string PartyCode, string PartyName, Guid SubjectId, string SubjectNumber,
    JournalStatus PaymentStatus, string? CreatedByName, DateTimeOffset CreatedAt);

// ---------- Aging (§10) ----------

/// <summary>Baris aging per pelanggan/pemasok — lima kategori + total (wajib sama dengan subledger).</summary>
public sealed record AgingRowDto(Guid PartyId, string PartyCode, string PartyName,
    decimal NotDue, decimal Days1To30, decimal Days31To60, decimal Days61To90, decimal Over90,
    decimal Total, decimal OverdueTotal, int ItemCount);

public sealed record AgingTotalsDto(int ItemCount, decimal NotDue, decimal Days1To30, decimal Days31To60,
    decimal Days61To90, decimal Over90, decimal Total, decimal OverdueTotal);

/// <summary>Laporan aging. ReportDate selalu diekspresikan kembali — tidak pernah asumsi diam-diam (§10.2).</summary>
public sealed record AgingReportDto(string Kind, DateOnly ReportDate, Guid? PartyId,
    List<AgingRowDto> Items, AgingTotalsDto Totals);

// ---------- Rekonsiliasi subledger ↔ GL (§9) ----------

/// <summary>Satu akun kontrol: outstanding subledger vs saldo GL vs selisih (selisih ditampilkan, tidak disesuaikan).</summary>
public sealed record ReconciliationAccountDto(Guid AccountId, string AccountCode, string AccountName,
    decimal SubledgerOutstanding, decimal GlBalance, decimal Difference, int ItemCount);

public sealed record ReconciliationTotalsDto(int AccountCount, decimal TotalOutstanding,
    decimal TotalGlBalance, decimal TotalDifference);

public sealed record ReconciliationReportDto(string Kind, List<ReconciliationAccountDto> Accounts,
    ReconciliationTotalsDto Totals);
