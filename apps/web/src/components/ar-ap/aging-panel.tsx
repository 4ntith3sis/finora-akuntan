"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import Link from "next/link";
import { adminApi } from "@/lib/api/auth";
import { type Paged, rupiah, tanggal } from "@/components/journal/journal-types";
import { todayIso } from "@/components/cash-bank/cash-bank-types";
import { ArApNav } from "./ar-ap-nav";
import {
  type AgingReport,
  type CustomerDto,
  type ReportKind,
  type SupplierDto,
} from "./ar-ap-types";

const message = (cause: unknown, fallback: string): string => (cause instanceof Error ? cause.message : fallback);

type PartyOption = { id: string; code: string; name: string };

const toOption = (dto: CustomerDto | SupplierDto): PartyOption => ({
  id: dto.id,
  code: "customerCode" in dto ? dto.customerCode : (dto as SupplierDto).supplierCode,
  name: dto.name,
});

/** Laporan Aging AR/AP (§10): laporan per tanggal, filter pihak, lima kategori, drill-down. */
export function AgingPanel({ kind }: { kind: ReportKind }) {
  const isAr = kind === "AR";
  const endpoint = isAr ? "reports/ar-aging" : "reports/ap-aging";
  const partyParam = isAr ? "customerId" : "supplierId";
  const listHref = isAr ? "/receivables" : "/payables";
  const noun = isAr ? "piutang" : "utang";
  const partyLabel = isAr ? "Pelanggan" : "Pemasok";

  const [report, setReport] = useState<AgingReport | null>(null);
  const [loading, setLoading] = useState(true);
  const [reportDate, setReportDate] = useState(todayIso());
  const [partyId, setPartyId] = useState("");
  const [parties, setParties] = useState<PartyOption[]>([]);
  const [page, setPage] = useState(1);
  const [error, setError] = useState("");
  const reqRef = useRef(0);

  const load = useCallback(async () => {
    const requestId = ++reqRef.current;
    const params = new URLSearchParams({ reportDate, page: String(page), pageSize: "50" });
    if (partyId) params.set(partyParam, partyId);
    try {
      const data = await adminApi<AgingReport>(`${endpoint}?${params.toString()}`);
      if (requestId === reqRef.current) { setReport(data); setLoading(false); }
    } catch (cause) {
      if (reqRef.current === requestId) { setLoading(false); setError(message(cause, "Laporan aging gagal dimuat.")); }
    }
  }, [endpoint, page, partyId, partyParam, reportDate]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  useEffect(() => {
    let isMounted = true;
    void adminApi<Paged<CustomerDto | SupplierDto>>(`${isAr ? "customers" : "suppliers"}?active=true&page=1&pageSize=100`)
      .then(data => { if (isMounted) setParties(data.items.map(toOption)); })
      .catch(cause => { if (isMounted) setError(message(cause, "Gagal memuat daftar pihak.")); });
    return () => { isMounted = false; };
  }, [isAr]);

  const pageSize = report?.pageSize ?? 50;
  const totalPages = Math.max(1, Math.ceil((report?.total ?? 0) / pageSize));
  const currency = (value: number) => rupiah(value);

  return (
    <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
      <div className="flex flex-col gap-4 border-b border-slate-200 p-5 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h1 className="text-xl font-bold text-[#102a43]">Aging {isAr ? "Piutang" : "Utang"}</h1>
          <p className="mt-1 text-sm text-slate-500">
            Lima kategori jatuh tempo per {partyLabel.toLowerCase()}, total = subledger {noun}.
          </p>
        </div>
        <span className="rounded-lg bg-slate-100 px-3 py-1.5 text-sm font-semibold text-slate-700">
          {report ? `Per ${tanggal(report.reportDate)}` : "Memuat…"}
        </span>
      </div>

      <ArApNav kind={kind} />

      {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}

      <div className="flex flex-wrap gap-3 p-5 pb-0">
        <label className="grid gap-1 text-xs text-slate-500">
          Tanggal laporan
          <input type="date" value={reportDate} onChange={event => { setReportDate(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
        </label>
        <label className="grid gap-1 text-xs text-slate-500">
          {partyLabel}
          <select value={partyId} onChange={event => { setPartyId(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
            <option value="">Semua</option>
            {parties.map(item => <option key={item.id} value={item.id}>{item.code} — {item.name}</option>)}
          </select>
        </label>
      </div>

      <div className="p-5">
        {loading ? (
          <p className="p-8 text-center text-sm text-slate-500">Memuat laporan aging…</p>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full min-w-[1040px] text-left text-sm">
              <thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                <tr>
                  <th className="px-4 py-3">{partyLabel}</th>
                  <th className="px-4 py-3 text-right">Belum jatuh tempo</th>
                  <th className="px-4 py-3 text-right">1–30 hari</th>
                  <th className="px-4 py-3 text-right">31–60 hari</th>
                  <th className="px-4 py-3 text-right">61–90 hari</th>
                  <th className="px-4 py-3 text-right">&gt; 90 hari</th>
                  <th className="px-4 py-3 text-right">Total</th>
                  <th className="px-4 py-3 text-right">Terlambat</th>
                  <th className="px-4 py-3 text-right">Transaksi</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100">
                {(report?.items ?? []).map(row => (
                  <tr key={row.partyId}>
                    <td className="px-4 py-3">
                      <Link
                        href={`${listHref}?${isAr ? "customerId" : "supplierId"}=${row.partyId}`}
                        className="font-semibold text-teal-800 hover:underline"
                      >
                        {row.partyCode}
                      </Link>
                      <p className="text-xs text-slate-500">{row.partyName}</p>
                    </td>
                    <td className="px-4 py-3 text-right text-slate-600">{currency(row.notDue)}</td>
                    <td className="px-4 py-3 text-right text-slate-600">{currency(row.days1To30)}</td>
                    <td className="px-4 py-3 text-right text-slate-600">{currency(row.days31To60)}</td>
                    <td className="px-4 py-3 text-right text-slate-600">{currency(row.days61To90)}</td>
                    <td className="px-4 py-3 text-right text-slate-600">{currency(row.over90)}</td>
                    <td className="px-4 py-3 text-right font-semibold text-slate-900">{currency(row.total)}</td>
                    <td className={`px-4 py-3 text-right ${row.overdueTotal > 0 ? "font-semibold text-rose-700" : "text-slate-400"}`}>{currency(row.overdueTotal)}</td>
                    <td className="px-4 py-3 text-right text-slate-600">{row.itemCount}</td>
                  </tr>
                ))}
                {report && report.items.length === 0 && (
                  <tr><td colSpan={9} className="px-4 py-10 text-center text-slate-500">Tidak ada {noun} berjalan pada filter ini.</td></tr>
                )}
              </tbody>
              {report && report.items.length > 0 && (
                <tfoot className="border-t-2 border-slate-200 bg-slate-50 text-sm font-semibold text-slate-900">
                  <tr>
                    <td className="px-4 py-3">Total (seluruh filter)</td>
                    <td className="px-4 py-3 text-right">{currency(report.totals.notDue)}</td>
                    <td className="px-4 py-3 text-right">{currency(report.totals.days1To30)}</td>
                    <td className="px-4 py-3 text-right">{currency(report.totals.days31To60)}</td>
                    <td className="px-4 py-3 text-right">{currency(report.totals.days61To90)}</td>
                    <td className="px-4 py-3 text-right">{currency(report.totals.over90)}</td>
                    <td className="px-4 py-3 text-right">{currency(report.totals.total)}</td>
                    <td className="px-4 py-3 text-right">{currency(report.totals.overdueTotal)}</td>
                    <td className="px-4 py-3 text-right">{report.totals.itemCount}</td>
                  </tr>
                </tfoot>
              )}
            </table>
          </div>
        )}

        <div className="mt-4 flex items-center justify-between text-sm text-slate-600">
          <span>
            {report ? `${report.total} pihak · halaman ${page} dari ${totalPages} · total seluruh filter ${rupiah(report.totals.total)}` : "—"}
          </span>
          <div className="flex gap-2">
            <button disabled={loading || page <= 1} onClick={() => setPage(page - 1)} className="rounded-lg border border-slate-300 px-3 py-1.5 font-semibold disabled:opacity-40">Sebelumnya</button>
            <button disabled={loading || page >= totalPages} onClick={() => setPage(page + 1)} className="rounded-lg border border-slate-300 px-3 py-1.5 font-semibold disabled:opacity-40">Berikutnya</button>
          </div>
        </div>
      </div>
    </section>
  );
}
