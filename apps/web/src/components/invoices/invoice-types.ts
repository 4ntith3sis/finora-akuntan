// Bentuk data Faktur Penjualan & Pembelian (Phase 8) — sinkron dengan InvoiceContracts.cs.
// Angka desimal datang sebagai number JSON; total otoritatif tetap dihitung backend.

export type InvoiceKind = "sales" | "purchase";
export type InvoiceStatus = "Draft" | "Posted" | "Reversed";
export type InvoicePaymentStatus = "Unpaid" | "PartiallyPaid" | "Paid";
export type SubledgerStatus = "Draft" | "Open" | "PartiallyPaid" | "Paid" | "Reversed";

export type InvoicePartyOption = { id: string; code: string; name: string; paymentTermsDays: number };
export type AccountOption = { id: string; accountCode: string; accountName: string };

export type InvoiceLineRecord = {
  lineNumber: number;
  description: string;
  quantity: number;
  unit: string | null;
  unitPrice: number;
  discountAmount: number;
  lineTotal: number;
  accountId: string;
  accountCode: string;
  accountName: string;
};

export type InvoicePayment = {
  id: string;
  paymentKind: "Cash" | "Bank";
  paymentNumber: string;
  paymentDate: string;
  paymentAmount: number;
  allocationDate: string;
  amount: number;
  partyName: string;
  subjectNumber: string;
  paymentStatus: "Draft" | "Posted" | "Reversed";
  createdByName: string | null;
  createdAt: string;
};

export type InvoiceRecord = {
  id: string;
  kind: InvoiceKind;
  invoiceNumber: string;
  partyId: string;
  partyCode: string;
  partyName: string;
  supplierInvoiceReference: string | null;
  invoiceDate: string;
  dueDate: string;
  description: string;
  referenceNumber: string | null;
  subtotal: number;
  discountAmount: number;
  totalAmount: number;
  status: InvoiceStatus;
  paymentStatus: InvoicePaymentStatus;
  outstandingAmount: number;
  subledgerAccountId: string;
  subledgerAccountCode: string;
  subledgerAccountName: string;
  subledgerId: string | null;
  subledgerNumber: string | null;
  subledgerStatus: SubledgerStatus | null;
  isOverdue: boolean;
  journalId: string | null;
  journalNumber: string | null;
  reversalJournalId: string | null;
  reversalJournalNumber: string | null;
  lines: InvoiceLineRecord[];
  payments: InvoicePayment[];
  createdByName: string | null;
  createdAt: string;
  postedByName: string | null;
  postedAt: string | null;
  reversedByName: string | null;
  reversedAt: string | null;
};

export type InvoiceLineInput = {
  description: string;
  quantity: number;
  unit: string | null;
  unitPrice: number;
  discountAmount: number;
  accountId: string;
};

export type InvoiceFormInput = {
  partyId: string;
  supplierInvoiceReference: string | null;
  invoiceDate: string;
  dueDate: string | null;
  description: string;
  referenceNumber: string | null;
  discountAmount: number;
  subledgerAccountId: string | null;
  lines: InvoiceLineInput[];
};

// ---------- DTO mentah dari API ----------

type SalesLineDto = {
  lineNumber: number; description: string; quantity: number; unit: string | null;
  unitPrice: number; discountAmount: number; lineTotal: number; revenueAccountId: string;
  revenueAccountCode: string; revenueAccountName: string;
};

type PurchaseLineDto = {
  lineNumber: number; description: string; quantity: number; unit: string | null;
  unitPrice: number; discountAmount: number; lineTotal: number; accountId: string;
  accountCode: string; accountName: string;
};

type SharedListDto = {
  id: string; invoiceNumber: string; invoiceDate: string; dueDate: string; description: string;
  referenceNumber: string | null; subtotal: number; discountAmount: number; totalAmount: number;
  status: InvoiceStatus; paymentStatus: InvoicePaymentStatus; outstandingAmount: number;
  isOverdue: boolean; journalId: string | null; journalNumber: string | null;
  createdByName: string | null; createdAt: string;
};

export type SalesInvoiceListDto = SharedListDto & {
  customerId: string; customerCode: string; customerName: string;
  receivableAccountId: string; receivableAccountCode: string; receivableAccountName: string;
  receivableId: string | null; receivableNumber: string | null; receivableStatus: SubledgerStatus | null;
};

export type PurchaseInvoiceListDto = SharedListDto & {
  supplierId: string; supplierCode: string; supplierName: string; supplierInvoiceReference: string | null;
  payableAccountId: string; payableAccountCode: string; payableAccountName: string;
  payableId: string | null; payableNumber: string | null; payableStatus: SubledgerStatus | null;
};

export type SalesInvoiceDetailDto = SalesInvoiceListDto & {
  reversalJournalId: string | null; reversalJournalNumber: string | null;
  lines: SalesLineDto[]; payments: InvoicePayment[];
  postedByName: string | null; postedAt: string | null;
  reversedByName: string | null; reversedAt: string | null;
};

export type PurchaseInvoiceDetailDto = PurchaseInvoiceListDto & {
  reversalJournalId: string | null; reversalJournalNumber: string | null;
  lines: PurchaseLineDto[]; payments: InvoicePayment[];
  postedByName: string | null; postedAt: string | null;
  reversedByName: string | null; reversedAt: string | null;
};

export type InvoiceDetailDto = SalesInvoiceDetailDto | PurchaseInvoiceDetailDto;

type SummaryTotalsRaw = {
  invoiceCount: number; totalSales?: number; totalPurchases?: number;
  paidCount: number; paidAmount: number; partiallyPaidCount: number; partiallyPaidAmount: number;
  unpaidCount: number; unpaidAmount: number; outstandingAmount: number;
};

type SummaryPartyRaw = {
  invoiceCount: number; totalSales?: number; totalPurchases?: number;
  paidCount: number; paidAmount: number; partiallyPaidCount: number; partiallyPaidAmount: number;
  unpaidCount: number; unpaidAmount: number; outstandingAmount: number;
  customerId?: string; customerCode?: string; customerName?: string;
  supplierId?: string; supplierCode?: string; supplierName?: string;
};

type SummaryPeriodRaw = {
  period: string; invoiceCount: number; totalSales?: number; totalPurchases?: number;
  outstandingAmount: number;
};

export type SalesSummaryDto = {
  kind: "Sales"; startDate: string | null; endDate: string | null; customerId: string | null;
  totals: SummaryTotalsRaw; byCustomer: SummaryPartyRaw[]; totalCustomers: number;
  page: number; pageSize: number; byPeriod: SummaryPeriodRaw[];
};

export type PurchaseSummaryDto = {
  kind: "Purchase"; startDate: string | null; endDate: string | null; supplierId: string | null;
  totals: SummaryTotalsRaw; bySupplier: SummaryPartyRaw[]; totalSuppliers: number;
  page: number; pageSize: number; byPeriod: SummaryPeriodRaw[];
};

export type InvoiceSummaryTotals = {
  invoiceCount: number; totalAmount: number;
  paidCount: number; paidAmount: number; partiallyPaidCount: number; partiallyPaidAmount: number;
  unpaidCount: number; unpaidAmount: number; outstandingAmount: number;
};

export type InvoiceSummaryParty = InvoiceSummaryTotals & { id: string; code: string; name: string };

export type InvoiceSummaryPeriod = {
  period: string; invoiceCount: number; totalAmount: number; outstandingAmount: number;
};

export type InvoiceSummary = {
  kind: InvoiceKind;
  startDate: string | null;
  endDate: string | null;
  partyId: string | null;
  totals: InvoiceSummaryTotals;
  parties: InvoiceSummaryParty[];
  totalParties: number;
  page: number;
  pageSize: number;
  periods: InvoiceSummaryPeriod[];
};

// ---------- Normalisasi ----------

const normalizeLine = (line: SalesLineDto | PurchaseLineDto): InvoiceLineRecord => {
  const sales = line as SalesLineDto;
  const purchase = line as PurchaseLineDto;
  return {
    lineNumber: line.lineNumber,
    description: line.description,
    quantity: line.quantity,
    unit: line.unit,
    unitPrice: line.unitPrice,
    discountAmount: line.discountAmount,
    lineTotal: line.lineTotal,
    accountId: sales.revenueAccountId ?? purchase.accountId,
    accountCode: sales.revenueAccountCode ?? purchase.accountCode,
    accountName: sales.revenueAccountName ?? purchase.accountName,
  };
};

export const normalizeInvoiceList = (
  kind: InvoiceKind,
  dto: SalesInvoiceListDto | PurchaseInvoiceListDto,
): InvoiceRecord => {
  if (kind === "sales") {
    const sales = dto as SalesInvoiceListDto;
    return {
      id: sales.id, kind, invoiceNumber: sales.invoiceNumber,
      partyId: sales.customerId, partyCode: sales.customerCode, partyName: sales.customerName,
      supplierInvoiceReference: null, invoiceDate: sales.invoiceDate, dueDate: sales.dueDate,
      description: sales.description, referenceNumber: sales.referenceNumber,
      subtotal: sales.subtotal, discountAmount: sales.discountAmount, totalAmount: sales.totalAmount,
      status: sales.status, paymentStatus: sales.paymentStatus, outstandingAmount: sales.outstandingAmount,
      subledgerAccountId: sales.receivableAccountId,
      subledgerAccountCode: sales.receivableAccountCode,
      subledgerAccountName: sales.receivableAccountName,
      subledgerId: sales.receivableId, subledgerNumber: sales.receivableNumber,
      subledgerStatus: sales.receivableStatus, isOverdue: sales.isOverdue,
      journalId: sales.journalId, journalNumber: sales.journalNumber,
      reversalJournalId: null, reversalJournalNumber: null,
      lines: [], payments: [], createdByName: sales.createdByName, createdAt: sales.createdAt,
      postedByName: null, postedAt: null, reversedByName: null, reversedAt: null,
    };
  }
  const purchase = dto as PurchaseInvoiceListDto;
  return {
    id: purchase.id, kind, invoiceNumber: purchase.invoiceNumber,
    partyId: purchase.supplierId, partyCode: purchase.supplierCode, partyName: purchase.supplierName,
    supplierInvoiceReference: purchase.supplierInvoiceReference,
    invoiceDate: purchase.invoiceDate, dueDate: purchase.dueDate,
    description: purchase.description, referenceNumber: purchase.referenceNumber,
    subtotal: purchase.subtotal, discountAmount: purchase.discountAmount,
    totalAmount: purchase.totalAmount,
    status: purchase.status, paymentStatus: purchase.paymentStatus,
    outstandingAmount: purchase.outstandingAmount,
    subledgerAccountId: purchase.payableAccountId,
    subledgerAccountCode: purchase.payableAccountCode,
    subledgerAccountName: purchase.payableAccountName,
    subledgerId: purchase.payableId, subledgerNumber: purchase.payableNumber,
    subledgerStatus: purchase.payableStatus, isOverdue: purchase.isOverdue,
    journalId: purchase.journalId, journalNumber: purchase.journalNumber,
    reversalJournalId: null, reversalJournalNumber: null,
    lines: [], payments: [], createdByName: purchase.createdByName, createdAt: purchase.createdAt,
    postedByName: null, postedAt: null, reversedByName: null, reversedAt: null,
  };
};

export const normalizeInvoiceDetail = (
  kind: InvoiceKind,
  dto: SalesInvoiceDetailDto | PurchaseInvoiceDetailDto,
): InvoiceRecord => {
  const base = normalizeInvoiceList(kind, dto);
  return {
    ...base,
    lines: dto.lines.map(normalizeLine),
    payments: dto.payments,
    reversalJournalId: dto.reversalJournalId,
    reversalJournalNumber: dto.reversalJournalNumber,
    postedByName: dto.postedByName,
    postedAt: dto.postedAt,
    reversedByName: dto.reversedByName,
    reversedAt: dto.reversedAt,
  };
};

export const normalizeSummary = (
  kind: InvoiceKind,
  dto: SalesSummaryDto | PurchaseSummaryDto,
): InvoiceSummary => {
  const totals = dto.totals;
  const partiesRaw = kind === "sales"
    ? (dto as SalesSummaryDto).byCustomer
    : (dto as PurchaseSummaryDto).bySupplier;
  const partyId = kind === "sales"
    ? (dto as SalesSummaryDto).customerId
    : (dto as PurchaseSummaryDto).supplierId;
  return {
    kind,
    startDate: dto.startDate,
    endDate: dto.endDate,
    partyId,
    totals: {
      invoiceCount: totals.invoiceCount,
      totalAmount: kind === "sales" ? (totals.totalSales ?? 0) : (totals.totalPurchases ?? 0),
      paidCount: totals.paidCount,
      paidAmount: totals.paidAmount,
      partiallyPaidCount: totals.partiallyPaidCount,
      partiallyPaidAmount: totals.partiallyPaidAmount,
      unpaidCount: totals.unpaidCount,
      unpaidAmount: totals.unpaidAmount,
      outstandingAmount: totals.outstandingAmount,
    },
    parties: partiesRaw.map(party => ({
      id: kind === "sales" ? (party.customerId ?? "") : (party.supplierId ?? ""),
      code: kind === "sales" ? (party.customerCode ?? "") : (party.supplierCode ?? ""),
      name: kind === "sales" ? (party.customerName ?? "") : (party.supplierName ?? ""),
      invoiceCount: party.invoiceCount,
      totalAmount: kind === "sales" ? (party.totalSales ?? 0) : (party.totalPurchases ?? 0),
      paidCount: party.paidCount,
      paidAmount: party.paidAmount,
      partiallyPaidCount: party.partiallyPaidCount,
      partiallyPaidAmount: party.partiallyPaidAmount,
      unpaidCount: party.unpaidCount,
      unpaidAmount: party.unpaidAmount,
      outstandingAmount: party.outstandingAmount,
    })),
    totalParties: kind === "sales"
      ? (dto as SalesSummaryDto).totalCustomers
      : (dto as PurchaseSummaryDto).totalSuppliers,
    page: dto.page,
    pageSize: dto.pageSize,
    periods: dto.byPeriod.map(period => ({
      period: period.period,
      invoiceCount: period.invoiceCount,
      totalAmount: kind === "sales" ? (period.totalSales ?? 0) : (period.totalPurchases ?? 0),
      outstandingAmount: period.outstandingAmount,
    })),
  };
};

// ---------- Path & label ----------

export const invoiceApiPath = (kind: InvoiceKind): string =>
  kind === "sales" ? "sales/invoices" : "purchases/invoices";

export const invoicePagePath = (kind: InvoiceKind): string =>
  kind === "sales" ? "/sales/invoices" : "/purchases/invoices";

export const invoiceLabel = (kind: InvoiceKind): string =>
  kind === "sales" ? "Faktur penjualan" : "Faktur pembelian";

export const partyLabel = (kind: InvoiceKind): string =>
  kind === "sales" ? "Pelanggan" : "Pemasok";

export const summaryPath = (kind: InvoiceKind): string =>
  kind === "sales" ? "reports/sales-summary" : "reports/purchase-summary";

export const summaryPagePath = (kind: InvoiceKind): string =>
  kind === "sales" ? "/reports/sales-summary" : "/reports/purchase-summary";

export const invoiceStatusLabel = (status: InvoiceStatus): string =>
  status === "Draft" ? "Draft" : status === "Posted" ? "Terposting" : "Dibalik";

export const invoiceStatusBadgeClass = (status: InvoiceStatus): string =>
  status === "Draft"
    ? "bg-slate-100 text-slate-600"
    : status === "Posted"
      ? "bg-emerald-50 text-emerald-800"
      : "bg-amber-50 text-amber-800";

export const paymentStatusLabel = (status: InvoicePaymentStatus): string =>
  status === "Unpaid" ? "Belum dibayar" : status === "PartiallyPaid" ? "Dibayar sebagian" : "Lunas";

export const paymentStatusBadgeClass = (status: InvoicePaymentStatus): string =>
  status === "Unpaid"
    ? "bg-amber-50 text-amber-800"
    : status === "PartiallyPaid"
      ? "bg-sky-50 text-sky-800"
      : "bg-emerald-50 text-emerald-800";

// ---------- Pratinjau total (mengikuti rumus backend) ----------

export const roundMoney = (value: number): number =>
  Math.round((value + Number.EPSILON) * 100) / 100;

export const lineTotal = (line: Pick<InvoiceLineInput, "quantity" | "unitPrice" | "discountAmount">): number =>
  roundMoney(Math.max(0, line.quantity * line.unitPrice - line.discountAmount));

export const previewTotals = (lines: InvoiceLineInput[], discountAmount: number) => {
  const subtotal = roundMoney(lines.reduce((sum, line) => sum + lineTotal(line), 0));
  const discount = Math.min(Math.max(0, discountAmount), subtotal);
  return { subtotal, discountAmount: roundMoney(discount), totalAmount: roundMoney(subtotal - discount) };
};
