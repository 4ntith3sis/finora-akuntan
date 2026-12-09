// Bentuk data Phase 10 — sinkron dengan PeriodEndContracts.cs di backend.
export type PeriodEndStatus =
  | "NotStarted"
  | "InProgress"
  | "ReadyForReview"
  | "ReadyToClose"
  | "Closed"
  | "Reopened";

export type ChecklistStatus = "Pending" | "Passed" | "Warning" | "Failed";
export type ValidationOverall = "Passed" | "Warning" | "Failed";
export type ClosingType = "PeriodEnd" | "YearEnd";
export type ClosingRecordStatus = "Closed" | "Reopened";
export type FiscalPeriodStatus = "Open" | "Closed";
export type FiscalPeriodType = "Monthly" | "Annual";
export type JournalStatus = "Draft" | "Posted" | "Reversed";

export type PeriodEndPeriod = {
  id: string;
  name: string;
  startDate: string;
  endDate: string;
  fiscalStatus: FiscalPeriodStatus;
  periodType: FiscalPeriodType;
  parentPeriodId: string | null;
};

export type PeriodEndWorkflow = {
  id: string | null;
  status: PeriodEndStatus;
  startedBy: string | null;
  startedByName: string | null;
  startedAt: string | null;
  submittedBy: string | null;
  submittedByName: string | null;
  submittedAt: string | null;
  approvedBy: string | null;
  approvedByName: string | null;
  approvedAt: string | null;
  closedBy: string | null;
  closedByName: string | null;
  closedAt: string | null;
  lastValidationId: string | null;
  lastValidatedAt: string | null;
};

export type ValidationSummary = {
  id: string;
  isYearEnd: boolean;
  isFinal: boolean;
  overallStatus: ValidationOverall;
  passedCount: number;
  warningCount: number;
  failedCount: number;
  dataHash: string;
  runBy: string | null;
  runByName: string | null;
  runAt: string;
  isStale: boolean;
};

export type ChecklistItem = {
  areaCode: string;
  areaName: string;
  status: ChecklistStatus;
  isBlocker: boolean;
  actualValue: string;
  expectedValue: string;
  difference: number | null;
  message: string;
  reference: string | null;
  sortOrder: number;
  evaluatedAt: string;
};

export type Validation = {
  id: string;
  fiscalPeriodId: string;
  isYearEnd: boolean;
  isFinal: boolean;
  overallStatus: ValidationOverall;
  passedCount: number;
  warningCount: number;
  failedCount: number;
  dataHash: string;
  runBy: string | null;
  runByName: string | null;
  runAt: string;
  isStale: boolean;
  items: ChecklistItem[];
};

export type JournalRef = {
  id: string;
  journalNumber: string;
  journalDate: string;
  description: string;
  status: JournalStatus;
  totalDebit: number;
  totalCredit: number;
};

export type Adjustment = {
  id: string;
  journalEntryId: string;
  journalNumber: string;
  journalDate: string;
  description: string;
  status: JournalStatus;
  totalDebit: number;
  totalCredit: number;
  notes: string | null;
  createdByName: string | null;
  createdAt: string;
};

export type Closing = {
  id: string;
  fiscalPeriodId: string;
  fiscalPeriodName: string;
  closingType: ClosingType;
  status: ClosingRecordStatus;
  isActive: boolean;
  finalValidationId: string | null;
  finalStatus: ValidationOverall | null;
  closingJournal: JournalRef | null;
  reversalJournal: JournalRef | null;
  closedByName: string | null;
  closedAt: string;
  reopenedByName: string | null;
  reopenedAt: string | null;
  reopenReason: string | null;
  notes: string | null;
};

export type PeriodEndDashboardItem = {
  period: PeriodEndPeriod;
  workflowStatus: PeriodEndStatus;
  lastValidationId: string | null;
  lastValidationOverall: ValidationOverall | null;
  lastValidatedAt: string | null;
  isValidationStale: boolean;
  isClosed: boolean;
  closedAt: string | null;
  activeClosingId: string | null;
  activeClosingType: ClosingType | null;
};

export type PeriodEndDashboardResponse = { items: PeriodEndDashboardItem[]; total: number };

export type PeriodEndDetailResponse = {
  period: PeriodEndPeriod;
  workflow: PeriodEndWorkflow;
  isValidationStale: boolean;
  latestValidation: Validation | null;
  validations: ValidationSummary[];
  closings: Closing[];
  adjustments: Adjustment[];
};

export type PeriodEndChecklistResponse = {
  period: PeriodEndPeriod;
  workflow: PeriodEndWorkflow;
  latestValidation: Validation | null;
  isValidationStale: boolean;
};

export type PeriodEndHistoryResponse = { items: Closing[]; total: number };

export type PeriodEndReportResponse = {
  period: PeriodEndPeriod;
  closing: Closing;
  finalValidation: Validation;
  checklist: ChecklistItem[];
  adjustments: Adjustment[];
  journals: JournalRef[];
};

export type YearEndSetting = {
  id: string | null;
  retainedEarningsAccountId: string | null;
  accountCode: string | null;
  accountName: string | null;
  isConfigured: boolean;
  error: string | null;
};

export type YearEndProfit = {
  revenue: number;
  expense: number;
  netProfit: number;
  revenueAccounts: number;
  expenseAccounts: number;
};

export type YearEndDashboardItem = {
  period: PeriodEndPeriod;
  workflowStatus: PeriodEndStatus;
  isClosed: boolean;
  hasActiveClosing: boolean;
  closingStatus: ClosingRecordStatus | null;
  closedAt: string | null;
  lastValidationOverall: ValidationOverall | null;
  isValidationStale: boolean;
  profit: YearEndProfit;
};

export type YearEndDashboardResponse = {
  items: YearEndDashboardItem[];
  setting: YearEndSetting;
};

export type YearEndDetailResponse = {
  period: PeriodEndPeriod;
  workflow: PeriodEndWorkflow;
  setting: YearEndSetting;
  profit: YearEndProfit;
  isValidationStale: boolean;
  latestValidation: Validation | null;
  validations: ValidationSummary[];
  closings: Closing[];
  activeClosing: Closing | null;
};

export type YearEndReportResponse = {
  period: PeriodEndPeriod;
  setting: YearEndSetting;
  profit: YearEndProfit;
  closing: Closing | null;
  finalValidation: Validation | null;
  checklist: ChecklistItem[];
  closingJournal: JournalRef | null;
  reversalJournal: JournalRef | null;
  history: Closing[];
};

export type AccountOption = {
  id: string;
  accountCode: string;
  accountName: string;
  accountType: string;
  normalBalance: string;
  isHeader: boolean;
  isActive: boolean;
};

export type PagedAccounts = { items: AccountOption[]; total: number; page: number; pageSize: number };

export const rupiah = (value: number): string =>
  new Intl.NumberFormat("id-ID", {
    style: "currency",
    currency: "IDR",
    minimumFractionDigits: 2,
    maximumFractionDigits: 2,
  }).format(value);

export const tanggal = (value: string | null): string =>
  value ? new Date(`${value}T00:00:00`).toLocaleDateString("id-ID", {
    day: "2-digit", month: "short", year: "numeric",
  }) : "—";

export const waktu = (value: string | null): string =>
  value ? new Date(value).toLocaleString("id-ID", {
    day: "2-digit", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit",
  }) : "—";

export const workflowLabel = (status: PeriodEndStatus): string => ({
  NotStarted: "Belum dimulai",
  InProgress: "Berjalan",
  ReadyForReview: "Siap review",
  ReadyToClose: "Siap ditutup",
  Closed: "Ditutup",
  Reopened: "Dibuka kembali",
}[status]);

export const workflowBadgeClass = (status: PeriodEndStatus): string => ({
  NotStarted: "bg-slate-100 text-slate-600",
  InProgress: "bg-sky-50 text-sky-800",
  ReadyForReview: "bg-amber-50 text-amber-800",
  ReadyToClose: "bg-teal-50 text-teal-800",
  Closed: "bg-emerald-50 text-emerald-800",
  Reopened: "bg-rose-50 text-rose-800",
}[status]);

export const validationLabel = (status: ValidationOverall): string => ({
  Passed: "Lulus", Warning: "Peringatan", Failed: "Gagal",
}[status]);

export const validationBadgeClass = (status: ValidationOverall): string => ({
  Passed: "bg-emerald-50 text-emerald-800",
  Warning: "bg-amber-50 text-amber-800",
  Failed: "bg-rose-50 text-rose-800",
}[status]);

export const checklistLabel = (status: ChecklistStatus): string => ({
  Pending: "Menunggu", Passed: "Lulus", Warning: "Peringatan", Failed: "Gagal",
}[status]);

export const checklistBadgeClass = (status: ChecklistStatus): string => ({
  Pending: "bg-slate-100 text-slate-600",
  Passed: "bg-emerald-50 text-emerald-800",
  Warning: "bg-amber-50 text-amber-800",
  Failed: "bg-rose-50 text-rose-800",
}[status]);

export const closingLabel = (status: ClosingRecordStatus): string =>
  status === "Closed" ? "Ditutup" : "Dibuka kembali";

export const closingBadgeClass = (status: ClosingRecordStatus): string =>
  status === "Closed" ? "bg-emerald-50 text-emerald-800" : "bg-amber-50 text-amber-800";

export const typeLabel = (type: ClosingType): string =>
  type === "PeriodEnd" ? "Tutup bulanan" : "Tutup tahun";

export const canWrite = (user: { roles: string[] }): boolean =>
  user.roles.includes("Administrator") || user.roles.includes("Accountant");

export const isAdministrator = (user: { roles: string[] }): boolean =>
  user.roles.includes("Administrator");

export const staleLabel = "Hasil validasi sudah basi karena data berubah. Jalankan validasi ulang sebelum melanjutkan.";
