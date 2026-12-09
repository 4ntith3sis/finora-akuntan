// Bentuk data laporan General Ledger & Trial Balance — sinkron dengan ReportContracts.cs di backend.
import type { JournalStatus } from "@/components/journal/journal-types";

export type AccountType = "Asset" | "Liability" | "Equity" | "Revenue" | "Expense";
export type NormalBalance = "Debit" | "Credit";

/** Informasi periode/rentang laporan yang menyertai setiap response laporan (ReportPeriodDto). */
export type ReportPeriod = {
  startDate: string | null;
  endDate: string | null;
  fiscalPeriodId: string | null;
  fiscalPeriodName: string | null;
  label: string;
};

/** Identitas akun untuk context laporan (LedgerAccountInfoDto). */
export type LedgerAccountInfo = {
  id: string;
  accountCode: string;
  accountName: string;
  accountType: AccountType;
  normalBalance: NormalBalance;
  isActive: boolean;
  isHeader: boolean;
};

/** Baris daftar akun General Ledger: saldo awal, mutasi, dan saldo akhir pada rentang (LedgerAccountDto). */
export type LedgerAccountRow = {
  accountId: string;
  accountCode: string;
  accountName: string;
  accountType: AccountType;
  normalBalance: NormalBalance;
  isActive: boolean;
  isHeader: boolean;
  openingBalance: number;
  totalDebit: number;
  totalCredit: number;
  closingBalance: number;
  transactionCount: number;
};

/** Baris mutasi transaksi satu akun dengan saldo berjalan (LedgerTransactionDto). */
export type LedgerTransaction = {
  journalId: string;
  journalLineId: string;
  journalDate: string;
  journalNumber: string;
  description: string;
  referenceNumber: string | null;
  lineDescription: string | null;
  debit: number;
  credit: number;
  runningBalance: number;
  status: JournalStatus;
  lineNumber: number;
};

/** Response daftar akun General Ledger (GET /general-ledger/accounts). */
export type AccountsPage = {
  items: LedgerAccountRow[];
  total: number;
  page: number;
  pageSize: number;
  period: ReportPeriod;
  totalDebit: number;
  totalCredit: number;
  difference: number;
};

/** Response mutasi transaksi satu akun (GET /general-ledger/accounts/{id}/transactions). */
export type TransactionsPage = {
  items: LedgerTransaction[];
  total: number;
  page: number;
  pageSize: number;
  account: LedgerAccountInfo;
  period: ReportPeriod;
  openingBalance: number;
  totalDebit: number;
  totalCredit: number;
  difference: number;
  closingBalance: number;
};

/** Baris Trial Balance: saldo pada kolom debit/kredit sesuai saldo signed (TrialBalanceRowDto). */
export type TrialBalanceRow = {
  accountId: string;
  accountCode: string;
  accountName: string;
  accountType: AccountType;
  normalBalance: NormalBalance;
  debitBalance: number;
  creditBalance: number;
  signedBalance: number;
};

/** Response Trial Balance (GET /trial-balance). */
export type TrialBalancePage = {
  items: TrialBalanceRow[];
  totalDebit: number;
  totalCredit: number;
  difference: number;
  isBalanced: boolean;
  accountCount: number;
  zeroBalanceCount: number;
  period: ReportPeriod;
  includeZeroBalance: boolean;
  accountType: AccountType | null;
};

export const accountTypeLabel = (type: AccountType): string =>
  type === "Asset" ? "Aset"
    : type === "Liability" ? "Liabilitas"
      : type === "Equity" ? "Ekuitas"
        : type === "Revenue" ? "Pendapatan"
          : "Beban";

export const normalBalanceLabel = (balance: NormalBalance): string =>
  balance === "Debit" ? "Normal debit" : "Normal kredit";
