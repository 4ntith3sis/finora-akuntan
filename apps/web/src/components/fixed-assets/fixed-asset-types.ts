// Bentuk data Fixed Asset Management (Phase 9) — sinkron dengan FixedAssetContracts.cs.
// Semua nilai uang dihitung backend; frontend hanya menampilkan dan mengirim input mentah.

export type FixedAssetStatus = "Draft" | "Active" | "FullyDepreciated" | "Disposed" | "Reversed";
export type FixedAssetSourceType = "Manual" | "PurchaseInvoice";
export type DepreciationMethod = "StraightLine";
export type DepreciationScheduleStatus = "Unposted" | "Posted";
export type AssetDisposalType = "Sale" | "WriteOff" | "Retirement";

export type FixedAssetAccountRef = { id: string; accountCode: string; accountName: string };

export type FixedAssetListItem = {
  id: string;
  assetCode: string;
  assetName: string;
  categoryId: string;
  categoryCode: string;
  categoryName: string;
  acquisitionDate: string;
  capitalizationDate: string | null;
  acquisitionCost: number;
  accumulatedDepreciation: number;
  netBookValue: number;
  residualValue: number;
  usefulLifeMonths: number;
  depreciationMethod: DepreciationMethod;
  status: FixedAssetStatus;
  sourceType: FixedAssetSourceType;
  purchaseInvoiceId: string | null;
  purchaseInvoiceNumber: string | null;
  purchaseInvoiceLineId: string | null;
  capitalizationJournalId: string | null;
  capitalizationJournalNumber: string | null;
  location: string | null;
  serialNumber: string | null;
  supplierReference: string | null;
  disposalDate: string | null;
  createdAt: string;
};

export type FixedAssetSchedule = {
  id: string;
  assetId: string;
  assetCode: string;
  assetName: string;
  categoryId: string;
  categoryCode: string;
  categoryName: string;
  periodYear: number;
  periodMonth: number;
  periodDate: string;
  openingBookValue: number;
  depreciationAmount: number;
  accumulatedDepreciation: number;
  closingBookValue: number;
  status: DepreciationScheduleStatus;
  journalEntryId: string | null;
  journalNumber: string | null;
  postedByName: string | null;
  postedAt: string | null;
};

export type FixedAssetDisposal = {
  id: string;
  assetId: string;
  assetCode: string;
  assetName: string;
  categoryId: string;
  categoryCode: string;
  categoryName: string;
  disposalDate: string;
  disposalType: AssetDisposalType;
  proceeds: number;
  accumulatedDepreciation: number;
  netBookValue: number;
  gainLoss: number;
  proceedsAccount: FixedAssetAccountRef | null;
  gainOnDisposalAccount: FixedAssetAccountRef | null;
  lossOnDisposalAccount: FixedAssetAccountRef | null;
  journalEntryId: string;
  journalNumber: string;
  reason: string | null;
  disposedByName: string | null;
  disposedAt: string | null;
  createdAt: string;
};

export type FixedAssetDetail = {
  id: string;
  assetCode: string;
  assetName: string;
  categoryId: string;
  categoryCode: string;
  categoryName: string;
  description: string | null;
  acquisitionDate: string;
  capitalizationDate: string | null;
  acquisitionCost: number;
  residualValue: number;
  usefulLifeMonths: number;
  depreciationMethod: DepreciationMethod;
  status: FixedAssetStatus;
  sourceType: FixedAssetSourceType;
  assetAccount: FixedAssetAccountRef;
  accumulatedDepreciationAccount: FixedAssetAccountRef;
  depreciationExpenseAccount: FixedAssetAccountRef;
  gainOnDisposalAccount: FixedAssetAccountRef | null;
  lossOnDisposalAccount: FixedAssetAccountRef | null;
  location: string | null;
  serialNumber: string | null;
  supplierReference: string | null;
  purchaseInvoiceId: string | null;
  purchaseInvoiceNumber: string | null;
  purchaseInvoiceLineId: string | null;
  purchaseInvoiceLineNumber: number | null;
  purchaseInvoiceLineNetAmount: number | null;
  capitalizationCounterpartAccountId: string | null;
  capitalizationCounterpartAccountCode: string | null;
  capitalizationCounterpartAccountName: string | null;
  capitalizationJournalId: string | null;
  capitalizationJournalNumber: string | null;
  reversalJournalId: string | null;
  reversalJournalNumber: string | null;
  accumulatedDepreciation: number;
  netBookValue: number;
  postedDepreciationCount: number;
  unpostedDepreciationCount: number;
  schedules: FixedAssetSchedule[];
  disposal: FixedAssetDisposal | null;
  createdByName: string | null;
  createdAt: string;
  capitalizedByName: string | null;
  capitalizedAt: string | null;
  reversedByName: string | null;
  reversedAt: string | null;
};

export type FixedAssetCategory = {
  id: string;
  categoryCode: string;
  categoryName: string;
  description: string | null;
  assetAccount: FixedAssetAccountRef;
  accumulatedDepreciationAccount: FixedAssetAccountRef;
  depreciationExpenseAccount: FixedAssetAccountRef;
  gainOnDisposalAccount: FixedAssetAccountRef | null;
  lossOnDisposalAccount: FixedAssetAccountRef | null;
  defaultUsefulLifeMonths: number;
  defaultDepreciationMethod: DepreciationMethod;
  isActive: boolean;
  assetCount: number;
  createdAt: string;
  updatedAt: string;
};

export type FixedAssetList = {
  items: FixedAssetListItem[];
  total: number;
  page: number;
  pageSize: number;
  totalAcquisitionCost: number;
  totalAccumulatedDepreciation: number;
  totalNetBookValue: number;
};

export type FixedAssetScheduleList = {
  year: number | null;
  month: number | null;
  assetId: string | null;
  categoryId: string | null;
  status: string | null;
  items: FixedAssetSchedule[];
  totalDepreciation: number;
  postedCount: number;
  unpostedCount: number;
};

export type DepreciationPostResult = {
  scheduleId: string;
  assetId: string;
  assetCode: string;
  assetName: string;
  periodYear: number;
  periodMonth: number;
  depreciationAmount: number;
  journalEntryId: string;
  journalNumber: string;
  assetStatus: FixedAssetStatus;
  postedAt: string;
};

export type DepreciationBatchPostResult = {
  year: number;
  month: number;
  posted: DepreciationPostResult[];
  totalAmount: number;
};

export type FixedAssetCategorySummary = {
  categoryId: string;
  categoryCode: string;
  categoryName: string;
  assetCount: number;
  acquisitionCost: number;
  accumulatedDepreciation: number;
  netBookValue: number;
};

export type FixedAssetDashboard = {
  totalAssets: number;
  draftCount: number;
  activeCount: number;
  fullyDepreciatedCount: number;
  disposedCount: number;
  reversedCount: number;
  totalAcquisitionCost: number;
  totalAccumulatedDepreciation: number;
  totalNetBookValue: number;
  currentYear: number;
  currentMonth: number;
  currentMonthDepreciation: number;
  pendingDepreciationCount: number;
  pendingDepreciationThisMonthCount: number;
  byCategory: FixedAssetCategorySummary[];
  recentAssets: FixedAssetListItem[];
};

export type FixedAssetPurchaseLine = {
  invoiceId: string;
  invoiceNumber: string;
  supplierName: string;
  invoiceDate: string;
  lineId: string;
  lineNumber: number;
  description: string;
  lineTotal: number;
  allocatedNetAmount: number;
  capitalizedAmount: number;
  remainingAmount: number;
  accountId: string;
  accountCode: string;
  accountName: string;
};

export type FixedAssetDisposalList = {
  items: FixedAssetDisposal[];
  total: number;
  page: number;
  pageSize: number;
  totalProceeds: number;
  totalGainLoss: number;
};

export type FixedAssetRegisterRow = {
  assetId: string;
  assetCode: string;
  assetName: string;
  categoryId: string;
  categoryCode: string;
  categoryName: string;
  acquisitionDate: string;
  capitalizationDate: string | null;
  acquisitionCost: number;
  accumulatedDepreciation: number;
  netBookValue: number;
  residualValue: number;
  usefulLifeMonths: number;
  status: FixedAssetStatus;
  sourceType: FixedAssetSourceType;
  location: string | null;
};

export type FixedAssetRegisterReport = {
  asOfDate: string;
  categoryId: string | null;
  status: FixedAssetStatus | null;
  items: FixedAssetRegisterRow[];
  totals: { assetCount: number; acquisitionCost: number; accumulatedDepreciation: number; netBookValue: number };
};

export type DepreciationReportRow = {
  scheduleId: string;
  assetId: string;
  assetCode: string;
  assetName: string;
  categoryId: string;
  categoryCode: string;
  categoryName: string;
  periodYear: number;
  periodMonth: number;
  periodDate: string;
  openingBookValue: number;
  depreciationAmount: number;
  accumulatedDepreciation: number;
  closingBookValue: number;
  status: DepreciationScheduleStatus;
  journalEntryId: string | null;
  journalNumber: string | null;
};

export type DepreciationReport = {
  startDate: string;
  endDate: string;
  categoryId: string | null;
  assetId: string | null;
  items: DepreciationReportRow[];
  totals: {
    scheduleCount: number;
    postedCount: number;
    unpostedCount: number;
    scheduledDepreciation: number;
    postedDepreciation: number;
  };
};

export type AssetMovementRow = {
  categoryId: string;
  categoryCode: string;
  categoryName: string;
  openingCost: number;
  additions: number;
  disposals: number;
  closingCost: number;
  openingAccumulatedDepreciation: number;
  depreciation: number;
  depreciationRemoved: number;
  closingAccumulatedDepreciation: number;
  netBookValue: number;
};

export type AssetMovementReport = {
  startDate: string;
  endDate: string;
  categoryId: string | null;
  items: AssetMovementRow[];
  totals: {
    openingCost: number;
    additions: number;
    disposals: number;
    closingCost: number;
    openingAccumulatedDepreciation: number;
    depreciation: number;
    depreciationRemoved: number;
    closingAccumulatedDepreciation: number;
    netBookValue: number;
  };
};

export type AssetDisposalReport = {
  startDate: string;
  endDate: string;
  categoryId: string | null;
  items: FixedAssetDisposal[];
  count: number;
  totalProceeds: number;
  totalGainLoss: number;
};

export type AccountOption = {
  id: string;
  accountCode: string;
  accountName: string;
  accountType: string;
  isActive: boolean;
  isHeader: boolean;
};

export const assetStatusLabel = (status: FixedAssetStatus): string =>
  ({
    Draft: "Draft",
    Active: "Aktif",
    FullyDepreciated: "Tersusut penuh",
    Disposed: "Dilepas",
    Reversed: "Dibalik",
  })[status];

export const assetStatusBadgeClass = (status: FixedAssetStatus): string =>
  ({
    Draft: "bg-slate-100 text-slate-600",
    Active: "bg-emerald-50 text-emerald-800",
    FullyDepreciated: "bg-sky-50 text-sky-800",
    Disposed: "bg-amber-50 text-amber-800",
    Reversed: "bg-rose-50 text-rose-800",
  })[status];

export const sourceLabel = (source: FixedAssetSourceType): string =>
  source === "Manual" ? "Manual" : "Faktur pembelian";

export const scheduleStatusLabel = (status: DepreciationScheduleStatus): string =>
  status === "Posted" ? "Terposting" : "Belum diposting";

export const disposalTypeLabel = (type: AssetDisposalType): string =>
  ({ Sale: "Penjualan", WriteOff: "Write-off", Retirement: "Pensiun" })[type];

export const gainLossLabel = (value: number): "Gain" | "Loss" | "Impas" =>
  value > 0 ? "Gain" : value < 0 ? "Loss" : "Impas";

export const todayIso = (): string => {
  const now = new Date();
  return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, "0")}-${String(now.getDate()).padStart(2, "0")}`;
};

export const monthStartIso = (): string => `${todayIso().slice(0, 7)}-01`;
