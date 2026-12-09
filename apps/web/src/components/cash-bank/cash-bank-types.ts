// Bentuk data Cash & Bank (Phase 6) — sinkron dengan CashBankContracts.cs di backend.
// Nomor rekening bank hanya pernah muncul dalam bentuk masked (****1234, §6.2).
import type { JournalStatus } from "@/components/journal/journal-types";

// ---------- Registry rekening kas / bank ----------

export type AccountBalance = {
  openingBalance: number;
  totalDebit: number;
  totalCredit: number;
  closingBalance: number;
};

export type CashAccount = {
  id: string;
  accountId: string;
  accountCode: string;
  accountName: string;
  description: string | null;
  isActive: boolean;
  balance: AccountBalance;
  createdAt: string;
  updatedAt: string;
};

export type BankAccount = {
  id: string;
  bankName: string;
  accountName: string;
  accountNumberMasked: string;
  accountId: string;
  accountCode: string;
  coaAccountName: string;
  branchName: string | null;
  description: string | null;
  isActive: boolean;
  balance: AccountBalance;
  createdAt: string;
  updatedAt: string;
};

// ---------- Transaksi kas ----------

export type CashHistoryKind = "Receipt" | "Payment" | "TransferIn" | "TransferOut";

export type CashMovement = {
  id: string;
  transactionNumber: string;
  kind: CashHistoryKind;
  transactionDate: string;
  description: string;
  referenceNumber: string | null;
  amount: number;
  status: JournalStatus;
  counterpartLabel: string;
  journalId: string | null;
  journalNumber: string | null;
  createdByName: string | null;
  createdAt: string;
  postedAt: string | null;
  reversedAt: string | null;
};

export type CashTransactionDetail = {
  id: string;
  transactionNumber: string;
  type: "Receipt" | "Payment";
  cashAccountId: string;
  cashAccountCode: string;
  cashAccountName: string;
  counterpartAccountId: string;
  counterpartCode: string;
  counterpartName: string;
  transactionDate: string;
  description: string;
  referenceNumber: string | null;
  amount: number;
  status: JournalStatus;
  journalId: string | null;
  journalNumber: string | null;
  createdByName: string | null;
  createdAt: string;
  postedByName: string | null;
  postedAt: string | null;
  reversedByName: string | null;
  reversedAt: string | null;
  reversalJournalId: string | null;
  reversalJournalNumber: string | null;
};

// ---------- Transaksi bank & transfer ----------

export type BankTransactionType = "Receipt" | "Payment" | "Transfer";
export type BankTransferType = "CashToBank" | "BankToCash" | "BankToBank";

export type BankTransactionListItem = {
  id: string;
  transactionNumber: string;
  type: BankTransactionType;
  transferType: BankTransferType | null;
  bankAccountId: string;
  bankName: string;
  accountNumberMasked: string;
  counterpartLabel: string;
  transactionDate: string;
  description: string;
  referenceNumber: string | null;
  amount: number;
  status: JournalStatus;
  journalId: string | null;
  journalNumber: string | null;
  createdAt: string;
};

export type BankTransactionDetail = {
  id: string;
  transactionNumber: string;
  type: BankTransactionType;
  transferType: BankTransferType | null;
  bankAccountId: string;
  bankName: string;
  accountNumberMasked: string;
  counterpartAccountId: string | null;
  counterpartCode: string | null;
  counterpartName: string | null;
  transferSourceAccountId: string | null;
  transferSourceCode: string | null;
  transferSourceName: string | null;
  transferDestinationAccountId: string | null;
  transferDestinationCode: string | null;
  transferDestinationName: string | null;
  transactionDate: string;
  description: string;
  referenceNumber: string | null;
  amount: number;
  status: JournalStatus;
  journalId: string | null;
  journalNumber: string | null;
  createdByName: string | null;
  createdAt: string;
  postedByName: string | null;
  postedAt: string | null;
  reversedByName: string | null;
  reversedAt: string | null;
  reversalJournalId: string | null;
  reversalJournalNumber: string | null;
};

// ---------- Rekonsiliasi bank ----------

export type ReconciliationStatus = "Draft" | "InProgress" | "Completed";
export type StatementMatchStatus = "Unmatched" | "Matched";

export type ReconciliationListItem = {
  id: string;
  bankAccountId: string;
  bankName: string;
  accountNumberMasked: string;
  periodStart: string;
  periodEnd: string;
  status: ReconciliationStatus;
  openingBalance: number;
  closingBalance: number;
  lineCount: number;
  matchedCount: number;
};

export type StatementLine = {
  id: string;
  transactionDate: string;
  description: string;
  referenceNumber: string | null;
  debit: number;
  credit: number;
  externalReference: string | null;
  matchStatus: StatementMatchStatus;
  matchedTransactionId: string | null;
  matchedTransactionNumber: string | null;
  matchedTransactionAmount: number | null;
  matchedTransactionDate: string | null;
  matchedByName: string | null;
  matchedAt: string | null;
};

export type UnmatchedTransaction = {
  id: string;
  transactionNumber: string;
  type: BankTransactionType;
  transferType: BankTransferType | null;
  transactionDate: string;
  description: string;
  referenceNumber: string | null;
  amount: number;
  effectOnBank: number;
};

export type ReconciliationSummary = {
  statementOpeningBalance: number;
  statementClosingBalance: number;
  statementMovement: number;
  statementConsistent: boolean;
  internalLedgerBalance: number;
  internalModuleMovement: number;
  glMovement: number;
  ledgerVariance: number;
  matchedCount: number;
  matchedNet: number;
  unmatchedStatementCount: number;
  unmatchedStatementNet: number;
  unmatchedInternalCount: number;
  unmatchedInternalNet: number;
  difference: number;
  canComplete: boolean;
  blockers: string[];
};

export type ReconciliationDetail = {
  id: string;
  bankAccountId: string;
  bankName: string;
  accountNumberMasked: string;
  periodStart: string;
  periodEnd: string;
  status: ReconciliationStatus;
  openingBalance: number;
  closingBalance: number;
  lines: StatementLine[];
  unmatchedTransactions: UnmatchedTransaction[];
  summary: ReconciliationSummary;
  createdByName: string | null;
  createdAt: string;
  updatedAt: string;
  completedByName: string | null;
  completedAt: string | null;
};

// ---------- Label & util ----------

/** Tanggal hari ini dalam format DateOnly ISO ("2026-12-02") menurut zona lokal. */
export const todayIso = (): string => {
  const d = new Date();
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
};

export const cashKindLabel = (kind: CashHistoryKind): string =>
  kind === "Receipt" ? "Penerimaan kas" : kind === "Payment" ? "Pengeluaran kas" : kind === "TransferIn" ? "Transfer masuk" : "Transfer keluar";

export const bankTypeLabel = (type: BankTransactionType, transferType: BankTransferType | null): string =>
  type === "Receipt" ? "Penerimaan bank" : type === "Payment" ? "Pengeluaran bank" : transferType === "CashToBank" ? "Transfer Kas → Bank" : transferType === "BankToCash" ? "Transfer Bank → Kas" : transferType === "BankToBank" ? "Transfer Bank → Bank" : "Transfer";

export const reconciliationStatusLabel = (status: ReconciliationStatus): string =>
  status === "Draft" ? "Draft" : status === "InProgress" ? "Berjalan" : "Selesai";

export const reconciliationStatusBadgeClass = (status: ReconciliationStatus): string =>
  status === "Draft" ? "bg-slate-100 text-slate-600" : status === "InProgress" ? "bg-amber-50 text-amber-800" : "bg-emerald-50 text-emerald-800";

/** Efek nominal baris statement terhadap saldo bank — konvensi backend (perspektif bank): kredit/setoran positif, debet/penarikan negatif. */
export const lineEffect = (line: Pick<StatementLine, "debit" | "credit">): number => Number(line.credit) - Number(line.debit);

/** Apakah sebuah baris statement cocok tepat (nominal + arah) dengan transaksi internal. */
export const isExactMatch = (line: Pick<StatementLine, "debit" | "credit">, tx: Pick<UnmatchedTransaction, "effectOnBank">): boolean =>
  Number(line.debit) + Number(line.credit) > 0 && lineEffect(line) === Number(tx.effectOnBank);
