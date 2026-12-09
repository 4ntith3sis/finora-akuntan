import { adminApi } from "@/lib/api/auth";
import type {
  Adjustment,
  Closing,
  ClosingRecordStatus,
  ClosingType,
  PagedAccounts,
  PeriodEndChecklistResponse,
  PeriodEndDashboardResponse,
  PeriodEndDetailResponse,
  PeriodEndHistoryResponse,
  PeriodEndReportResponse,
  PeriodEndStatus,
  PeriodEndWorkflow,
  Validation,
  YearEndDashboardResponse,
  YearEndDetailResponse,
  YearEndReportResponse,
  YearEndSetting,
} from "@/components/period-end/period-end-types";

type QueryValue = string | number | boolean | null | undefined;

function query(params: Record<string, QueryValue>): string {
  const search = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== null && String(value) !== "") search.set(key, String(value));
  }
  const text = search.toString();
  return text ? `?${text}` : "";
}

export type AdjustmentLineInput = {
  accountId: string;
  description: string | null;
  debit: number;
  credit: number;
};

export type AdjustmentInput = {
  journalDate: string;
  description: string;
  referenceNumber: string | null;
  notes: string | null;
  lines: AdjustmentLineInput[];
};

export const periodEndApi = {
  dashboard: (filters: { year?: number | null; status?: PeriodEndStatus | ""; search?: string; page?: number; pageSize?: number } = {}) =>
    adminApi<PeriodEndDashboardResponse>(`period-end${query({
      year: filters.year, status: filters.status, search: filters.search,
      page: filters.page ?? 1, pageSize: filters.pageSize ?? 50,
    })}`),
  detail: (periodId: string) => adminApi<PeriodEndDetailResponse>(`period-end/${periodId}`),
  checklist: (periodId: string) => adminApi<PeriodEndChecklistResponse>(`period-end/${periodId}/checklist`),
  report: (periodId: string) => adminApi<PeriodEndReportResponse>(`period-end/${periodId}/report`),
  history: (filters: { type?: ClosingType | ""; status?: ClosingRecordStatus | ""; year?: number | null; page?: number; pageSize?: number } = {}) =>
    adminApi<PeriodEndHistoryResponse>(`period-end/history${query({
      type: filters.type, status: filters.status, year: filters.year,
      page: filters.page ?? 1, pageSize: filters.pageSize ?? 25,
    })}`),
  closingDetail: (closingId: string) => adminApi<PeriodEndReportResponse>(`period-end/history/${closingId}`),
  start: (periodId: string) => adminApi<PeriodEndWorkflow>(`period-end/${periodId}/start`, { method: "POST" }),
  validate: (periodId: string) => adminApi<Validation>(`period-end/${periodId}/validate`, { method: "POST" }),
  submit: (periodId: string) => adminApi<PeriodEndWorkflow>(`period-end/${periodId}/submit`, { method: "POST" }),
  approve: (periodId: string) => adminApi<PeriodEndWorkflow>(`period-end/${periodId}/approve`, { method: "POST" }),
  close: (periodId: string) => adminApi<Closing>(`period-end/${periodId}/close`, { method: "POST" }),
  reopen: (periodId: string, reason: string) =>
    adminApi<Closing>(`period-end/${periodId}/reopen`, { method: "POST", body: { reason } }),
  createAdjustment: (periodId: string, input: AdjustmentInput) =>
    adminApi<Adjustment>(`period-end/${periodId}/adjustments`, { method: "POST", body: input }),
  accounts: () => adminApi<PagedAccounts>("accounts?page=1&pageSize=100&active=true&header=false"),
};

export const yearEndApi = {
  dashboard: (filters: { year?: number | null; search?: string; page?: number; pageSize?: number } = {}) =>
    adminApi<YearEndDashboardResponse>(`year-end${query({
      year: filters.year, search: filters.search, page: filters.page ?? 1, pageSize: filters.pageSize ?? 50,
    })}`),
  detail: (fiscalYearId: string) => adminApi<YearEndDetailResponse>(`year-end/${fiscalYearId}`),
  report: (fiscalYearId: string) => adminApi<YearEndReportResponse>(`year-end/${fiscalYearId}/report`),
  settings: () => adminApi<YearEndSetting>("year-end/settings"),
  saveSetting: (retainedEarningsAccountId: string) =>
    adminApi<YearEndSetting>("year-end/settings", {
      method: "PUT", body: { retainedEarningsAccountId },
    }),
  start: (fiscalYearId: string) =>
    adminApi<PeriodEndWorkflow>(`year-end/${fiscalYearId}/start`, { method: "POST" }),
  validate: (fiscalYearId: string) =>
    adminApi<Validation>(`year-end/${fiscalYearId}/validate`, { method: "POST" }),
  submit: (fiscalYearId: string) =>
    adminApi<PeriodEndWorkflow>(`year-end/${fiscalYearId}/submit`, { method: "POST" }),
  approve: (fiscalYearId: string) =>
    adminApi<PeriodEndWorkflow>(`year-end/${fiscalYearId}/approve`, { method: "POST" }),
  close: (fiscalYearId: string) =>
    adminApi<Closing>(`year-end/${fiscalYearId}/close`, { method: "POST" }),
  reopen: (fiscalYearId: string, reason: string) =>
    adminApi<Closing>(`year-end/${fiscalYearId}/reopen`, { method: "POST", body: { reason } }),
};
