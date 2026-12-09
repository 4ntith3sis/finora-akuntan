// Bentuk data Accounts Receivable & Payable (Phase 7) — sinkron dengan ArApContracts.cs.
// Angka desimal datang sebagai number JSON; format tampilan memakai rupiah()/tanggal().
import type { JournalStatus } from "@/components/journal/journal-types";

export type SubledgerStatus = "Draft" | "Open" | "PartiallyPaid" | "Paid" | "Reversed";
export type PaymentKind = "Cash" | "Bank";
export type PartyKind = "customer" | "supplier";
export type ReportKind = "AR" | "AP";

// ---------- Pelanggan / Pemasok ----------

export type CustomerDto = {
  id: string;
  customerCode: string;
  name: string;
  contactPerson: string | null;
  email: string | null;
  phone: string | null;
  address: string | null;
  taxIdentificationNumber: string | null;
  receivableAccountId: string | null;
  receivableAccountCode: string | null;
  receivableAccountName: string | null;
  paymentTermsDays: number;
  isActive: boolean;
  openReceivableCount: number;
  outstandingAmount: number;
  createdAt: string;
  updatedAt: string;
};

export type SupplierDto = {
  id: string;
  supplierCode: string;
  name: string;
  contactPerson: string | null;
  email: string | null;
  phone: string | null;
  address: string | null;
  taxIdentificationNumber: string | null;
  payableAccountId: string | null;
  payableAccountCode: string | null;
  payableAccountName: string | null;
  paymentTermsDays: number;
  isActive: boolean;
  openPayableCount: number;
  outstandingAmount: number;
  createdAt: string;
  updatedAt: string;
};

/** Tampilan seragam pelanggan & pemasok untuk panel bersama. */
export type PartyRow = {
  id: string;
  code: string;
  name: string;
  contactPerson: string | null;
  email: string | null;
  phone: string | null;
  address: string | null;
  taxIdentificationNumber: string | null;
  accountId: string | null;
  accountCode: string | null;
  accountName: string | null;
  paymentTermsDays: number;
  isActive: boolean;
  openCount: number;
  outstanding: number;
  createdAt: string;
  updatedAt: string;
};

export const toPartyRow = (kind: PartyKind, dto: CustomerDto | SupplierDto): PartyRow => {
  if (kind === "customer") {
    const c = dto as CustomerDto;
    return {
      id: c.id, code: c.customerCode, name: c.name, contactPerson: c.contactPerson, email: c.email,
      phone: c.phone, address: c.address, taxIdentificationNumber: c.taxIdentificationNumber,
      accountId: c.receivableAccountId, accountCode: c.receivableAccountCode, accountName: c.receivableAccountName,
      paymentTermsDays: c.paymentTermsDays, isActive: c.isActive, openCount: c.openReceivableCount,
      outstanding: c.outstandingAmount, createdAt: c.createdAt, updatedAt: c.updatedAt,
    };
  }
  const s = dto as SupplierDto;
  return {
    id: s.id, code: s.supplierCode, name: s.name, contactPerson: s.contactPerson, email: s.email,
    phone: s.phone, address: s.address, taxIdentificationNumber: s.taxIdentificationNumber,
    accountId: s.payableAccountId, accountCode: s.payableAccountCode, accountName: s.payableAccountName,
    paymentTermsDays: s.paymentTermsDays, isActive: s.isActive, openCount: s.openPayableCount,
    outstanding: s.outstandingAmount, createdAt: s.createdAt, updatedAt: s.updatedAt,
  };
};

// ---------- Receivable (§6) ----------

export type ReceivableListItem = {
  id: string;
  receivableNumber: string;
  customerId: string;
  customerCode: string;
  customerName: string;
  transactionDate: string;
  dueDate: string;
  description: string;
  referenceNumber: string | null;
  originalAmount: number;
  outstandingAmount: number;
  status: SubledgerStatus;
  isOverdue: boolean;
  receivableAccountId: string;
  receivableAccountCode: string;
  receivableAccountName: string;
  counterpartAccountId: string;
  counterpartCode: string;
  counterpartName: string;
  journalId: string | null;
  journalNumber: string | null;
  createdByName: string | null;
  createdAt: string;
};

export type ReceivableDetail = ReceivableListItem & {
  reversalJournalId: string | null;
  reversalJournalNumber: string | null;
  postedByName: string | null;
  postedAt: string | null;
  reversedByName: string | null;
  reversedAt: string | null;
  payments: PaymentAllocation[];
};

// ---------- Payable (§7) — cermin receivable ----------

export type PayableListItem = {
  id: string;
  payableNumber: string;
  supplierId: string;
  supplierCode: string;
  supplierName: string;
  transactionDate: string;
  dueDate: string;
  description: string;
  referenceNumber: string | null;
  originalAmount: number;
  outstandingAmount: number;
  status: SubledgerStatus;
  isOverdue: boolean;
  payableAccountId: string;
  payableAccountCode: string;
  payableAccountName: string;
  counterpartAccountId: string;
  counterpartCode: string;
  counterpartName: string;
  journalId: string | null;
  journalNumber: string | null;
  createdByName: string | null;
  createdAt: string;
};

export type PayableDetail = PayableListItem & {
  reversalJournalId: string | null;
  reversalJournalNumber: string | null;
  postedByName: string | null;
  postedAt: string | null;
  reversedByName: string | null;
  reversedAt: string | null;
  payments: PaymentAllocation[];
};

// ---------- Alokasi pembayaran (§8) ----------

export type PaymentAllocation = {
  id: string;
  paymentKind: PaymentKind;
  paymentId: string;
  paymentNumber: string;
  paymentDate: string;
  paymentAmount: number;
  allocationDate: string;
  amount: number;
  partyId: string;
  partyCode: string;
  partyName: string;
  subjectId: string;
  subjectNumber: string;
  paymentStatus: JournalStatus;
  createdByName: string | null;
  createdAt: string;
};

/** Respons POST /payment-allocations — outstanding & status subjek setelah alokasi. */
export type AllocationResult = {
  allocation: PaymentAllocation;
  outstanding: number;
  status: SubledgerStatus;
};

// ---------- Aging (§10) ----------

export type AgingRow = {
  partyId: string;
  partyCode: string;
  partyName: string;
  notDue: number;
  days1To30: number;
  days31To60: number;
  days61To90: number;
  over90: number;
  total: number;
  overdueTotal: number;
  itemCount: number;
};

export type AgingTotals = {
  itemCount: number;
  notDue: number;
  days1To30: number;
  days31To60: number;
  days61To90: number;
  over90: number;
  total: number;
  overdueTotal: number;
};

/** ReportDate & total selalu diekspresikan kembali — tidak ada asumsi diam-diam (§10.2). */
export type AgingReport = {
  kind: ReportKind;
  reportDate: string;
  partyId: string | null;
  items: AgingRow[];
  totals: AgingTotals;
  page: number;
  pageSize: number;
  total: number;
};

// ---------- Rekonsiliasi subledger ↔ GL (§9) ----------

export type ReconciliationAccount = {
  accountId: string;
  accountCode: string;
  accountName: string;
  subledgerOutstanding: number;
  glBalance: number;
  difference: number;
  itemCount: number;
};

export type ReconciliationTotals = {
  accountCount: number;
  totalOutstanding: number;
  totalGlBalance: number;
  totalDifference: number;
};

export type ReconciliationReport = {
  kind: ReportKind;
  accounts: ReconciliationAccount[];
  totals: ReconciliationTotals;
};

// ---------- Label & utilitas ----------

export const SUBLEDGER_STATUSES: SubledgerStatus[] = ["Draft", "Open", "PartiallyPaid", "Paid", "Reversed"];

export const subledgerStatusLabel = (status: SubledgerStatus): string =>
  status === "Draft"
    ? "Draft"
    : status === "Open"
      ? "Belum dibayar"
      : status === "PartiallyPaid"
        ? "Dibayar sebagian"
        : status === "Paid"
          ? "Lunas"
          : "Dibalik";

export const subledgerStatusBadgeClass = (status: SubledgerStatus): string =>
  status === "Draft"
    ? "bg-slate-100 text-slate-600"
    : status === "Open"
      ? "bg-amber-50 text-amber-800"
      : status === "PartiallyPaid"
        ? "bg-sky-50 text-sky-800"
        : status === "Paid"
          ? "bg-emerald-50 text-emerald-800"
          : "bg-rose-50 text-rose-700";

export const paymentKindLabel = (kind: PaymentKind): string => (kind === "Cash" ? "Kas" : "Bank");

export const partyNoun = (kind: PartyKind): string => (kind === "customer" ? "pelanggan" : "pemasok");

/** Opsi pemetaan akun untuk select (hanya field yang dipakai). */
export type AccountLite = { id: string; accountCode: string; accountName: string };
