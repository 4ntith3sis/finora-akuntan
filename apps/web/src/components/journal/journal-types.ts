// Bentuk data General Journal — sinkron dengan JournalContracts.cs di backend.
export type JournalStatus = "Draft" | "Posted" | "Reversed";

export type JournalSummary = {
  id: string;
  journalNumber: string;
  journalDate: string;
  description: string;
  referenceNumber: string | null;
  status: JournalStatus;
  totalDebit: number;
  totalCredit: number;
  fiscalPeriodId: string;
  fiscalPeriodName: string;
  createdByName: string | null;
  createdAt: string;
};

export type JournalPeriod = { id: string; name: string; startDate: string; endDate: string; status: "Open" | "Closed" };

export type JournalLine = {
  lineNumber: number;
  accountId: string;
  accountCode: string;
  accountName: string;
  description: string | null;
  debit: number;
  credit: number;
};

export type JournalReference = { id: string; journalNumber: string };

export type JournalDetail = {
  id: string;
  journalNumber: string;
  journalDate: string;
  description: string;
  referenceNumber: string | null;
  status: JournalStatus;
  totalDebit: number;
  totalCredit: number;
  fiscalPeriod: JournalPeriod;
  lines: JournalLine[];
  createdByName: string | null;
  createdAt: string;
  updatedAt: string;
  postedByName: string | null;
  postedAt: string | null;
  reversedByName: string | null;
  reversedAt: string | null;
  reversalOf: JournalReference | null;
  reversedByJournal: JournalReference | null;
};

export type JournalAuditRow = {
  id: string;
  action: string;
  entityName: string;
  entityId: string | null;
  description: string;
  userName: string | null;
  createdAt: string;
};

export type Paged<T> = { items: T[]; total: number; page: number; pageSize: number };

export type AccountOption = {
  id: string;
  accountCode: string;
  accountName: string;
  isActive: boolean;
  isHeader: boolean;
};

/** Format Rupiah sesuai gaya Indonesia, dua desimal: Rp10.000.000,00. */
export const rupiah = (value: number): string =>
  new Intl.NumberFormat("id-ID", { style: "currency", currency: "IDR", minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(value);

/** Format tanggal DateOnly ("2026-01-15") menjadi gaya Indonesia ringkas. */
export const tanggal = (value: string): string =>
  new Date(`${value}T00:00:00`).toLocaleDateString("id-ID", { day: "2-digit", month: "short", year: "numeric" });

export const statusLabel = (status: JournalStatus): string =>
  status === "Draft" ? "Draft" : status === "Posted" ? "Terposting" : "Dibalik";

export const statusBadgeClass = (status: JournalStatus): string =>
  status === "Draft"
    ? "bg-slate-100 text-slate-600"
    : status === "Posted"
      ? "bg-emerald-50 text-emerald-800"
      : "bg-amber-50 text-amber-800";
