using Finora.Domain.Entities;

namespace Finora.API.Contracts;

/// <summary>Informasi periode/rentang laporan yang menyertai setiap response laporan Phase 4.</summary>
public sealed record ReportPeriodDto(DateOnly? StartDate, DateOnly? EndDate, Guid? FiscalPeriodId,
    string? FiscalPeriodName, string Label);

/// <summary>Identitas akun untuk context laporan (tanpa saldo).</summary>
public sealed record LedgerAccountInfoDto(Guid Id, string AccountCode, string AccountName, AccountType AccountType,
    NormalBalance NormalBalance, bool IsActive, bool IsHeader);

/// <summary>Baris daftar akun General Ledger: saldo awal, mutasi, dan saldo akhir dalam rentang laporan.</summary>
public sealed record LedgerAccountDto(Guid AccountId, string AccountCode, string AccountName, AccountType AccountType,
    NormalBalance NormalBalance, bool IsActive, bool IsHeader, decimal OpeningBalance, decimal TotalDebit,
    decimal TotalCredit, decimal ClosingBalance, int TransactionCount);

/// <summary>
/// Baris mutasi General Ledger (Phase 4 §5.1): identitas jurnal sumber untuk drill-down,
/// nilai debit/kredit baris, serta saldo berjalan pada titik baris tersebut.
/// </summary>
public sealed record LedgerTransactionDto(Guid JournalId, Guid JournalLineId, DateOnly JournalDate,
    string JournalNumber, string Description, string? ReferenceNumber, string? LineDescription,
    decimal Debit, decimal Credit, decimal RunningBalance, JournalStatus Status, int LineNumber);

/// <summary>Ringkasan saldo satu akun pada suatu rentang laporan (endpoint .../summary).</summary>
public sealed record LedgerSummaryDto(LedgerAccountInfoDto Account, decimal OpeningBalance, decimal TotalDebit,
    decimal TotalCredit, decimal Difference, decimal ClosingBalance, int TransactionCount, ReportPeriodDto Period);

/// <summary>
/// Baris Trial Balance: saldo akun disajikan pada kolom Debit atau Kredit sesuai saldo signed
/// (positif = sisi normal, negatif = sisi lawan/abnormal).
/// </summary>
public sealed record TrialBalanceRowDto(Guid AccountId, string AccountCode, string AccountName, AccountType AccountType,
    NormalBalance NormalBalance, decimal DebitBalance, decimal CreditBalance, decimal SignedBalance);

/// <summary>Ringkasan Trial Balance: total kolom, selisih, dan status keseimbangan (Phase 4 §6.4).</summary>
public sealed record TrialBalanceSummaryDto(decimal TotalDebit, decimal TotalCredit, decimal Difference,
    bool IsBalanced, int AccountCount, int ZeroBalanceCount, ReportPeriodDto Period);
