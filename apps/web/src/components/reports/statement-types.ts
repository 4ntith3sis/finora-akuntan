// Bentuk data Financial Statements (Phase 5) — sinkron dengan StatementContracts.cs di backend.
// Seluruh nilai diturunkan dari jurnal Posted; tidak ada angka tersimpan di sisi klien.

import type { AccountType, NormalBalance } from "@/components/ledger/ledger-types";

/** Baris satu akun pada laporan. accountId null = baris turunan (Laba/Rugi) tanpa drill-down. */
export type StatementLine = {
  accountId: string | null;
  accountCode: string;
  accountName: string;
  amount: number;
};

/** Kelompok baris di bawah header interim (mis. "ASET LANCAR"); title null = baris langsung. */
export type StatementGroup = {
  title: string | null;
  lines: StatementLine[];
  total: number;
};

/** Bagian laporan: ASET / LIABILITAS / EKUITAS atau PENDAPATAN / BEBAN. */
export type StatementSection = {
  title: string;
  groups: StatementGroup[];
  total: number;
};

/** Laporan Posisi Keuangan (point-in-time, GET /financial-statements/financial-position). */
export type FinancialPosition = {
  asOfDate: string | null;
  fiscalPeriodId: string | null;
  fiscalPeriodName: string | null;
  label: string;
  sections: StatementSection[];
  totalAsset: number;
  totalLiability: number;
  totalEquity: number;
  currentPeriodProfit: number;
  difference: number;
  isBalanced: boolean;
};

/** Laporan Laba Rugi (periode, GET /financial-statements/income-statement). */
export type IncomeStatement = {
  startDate: string | null;
  endDate: string | null;
  fiscalPeriodId: string | null;
  fiscalPeriodName: string | null;
  label: string;
  sections: StatementSection[];
  totalRevenue: number;
  totalExpense: number;
  profit: number;
  isProfit: boolean;
};

/** Rincian saldo satu akun pada CALK (StatementAccountDetailDto). */
export type StatementAccountDetail = {
  accountId: string;
  accountCode: string;
  accountName: string;
  accountType: AccountType;
  normalBalance: NormalBalance;
  amount: number;
};

/** Fakta sistem penyusunan laporan — bukan asumsi kebijakan akuntansi (StatementBasisDto). */
export type StatementBasis = {
  metode: string;
  dasar: string;
  mataUang: string;
  sumberData: string;
};

/** Naratif CALK yang dikelola pengguna — tanpa angka laporan (FinancialNoteDto). */
export type FinancialNote = {
  id: string;
  title: string;
  content: string;
  createdAt: string;
  updatedAt: string;
  createdBy: string | null;
  updatedBy: string | null;
};

/** Profil perusahaan pada kepala CALK (subset CompanyResponse). */
export type StatementCompany = {
  id: string;
  companyName: string;
  businessType: string | null;
  country: string;
  currencyCode: string;
  timeZone: string;
  fiscalYearStartMonth: number;
};

/** Dokumen CALK lengkap (GET /financial-statements/notes). */
export type NotesDocument = {
  company: StatementCompany | null;
  reportDate: string | null;
  fiscalPeriodId: string | null;
  fiscalPeriodName: string | null;
  label: string;
  basis: StatementBasis;
  accountDetails: StatementAccountDetail[];
  notes: FinancialNote[];
};
