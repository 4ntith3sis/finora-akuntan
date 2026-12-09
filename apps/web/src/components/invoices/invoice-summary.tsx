"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { adminApi } from "@/lib/api/auth";
import { type Paged, rupiah } from "@/components/journal/journal-types";
import { InvoiceNav } from "./invoice-nav";
import {
  type InvoiceKind,
  type InvoiceSummary,
  type PurchaseSummaryDto,
  type SalesSummaryDto,
  invoiceLabel,
  normalizeSummary,
  partyLabel,
  summaryPath,
} from "./invoice-types";

type PartyDto = { id: string; name: string; customerCode?: string; supplierCode?: string };
type PartyOption = { id: string; code: string; name: string };

const message = (cause: unknown, fallback: string): string =>
  cause instanceof Error ? cause.message : fallback;

/** Ringkasan penjualan/pembelian: hanya Posted, totals penuh, daftar pihak dipaginasi. */
export function InvoiceSummaryPanel({ kind }: { kind: InvoiceKind }) {
  const [summary, setSummary] = useState<InvoiceSummary | null>(null);
  const [parties, setParties] = useState<PartyOption[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [startDate, setStartDate] = useState("");
  const [endDate, setEndDate] = useState("");
  const [partyId, setPartyId] = useState("");
  const [page, setPage] = useState(1);
  const requestRef = useRef(0);

  const load = useCallback(async () => {
    const requestId = ++requestRef.current;
    const params = new URLSearchParams({ page: String(page), pageSize: "20" });
    if (startDate) params.set("startDate", startDate);
    if (endDate) params.set("endDate", endDate);
    if (partyId) params.set(kind === "sales" ? "customerId" : "supplierId", partyId);
    try {
      const dto = await adminApi<SalesSummaryDto | PurchaseSummaryDto>(
        `${summaryPath(kind)}?${params.toString()}`);
      if (requestId !== requestRef.current) return;
      setSummary(normalizeSummary(kind, dto));
      setLoading(false);
    } catch (cause) {
      if (requestId !== requestRef.current) return;
      setLoading(false);
      setError(message(cause, `Gagal memuat ringkasan ${invoiceLabel(kind).toLowerCase()}.`));
    }
  }, [endDate, kind, page, partyId, startDate]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  useEffect(() => {
    let active = true;
    const path = kind === "sales"
      ? "customers?active=true&page=1&pageSize=100"
      : "suppliers?active=true&page=1&pageSize=100";
    void adminApi<Paged<PartyDto>>(path).then(result => {
      if (!active) return;
      setParties(result.items.map(party => ({
        id: party.id,
        code: party.customerCode ?? party.supplierCode ?? "",
        name: party.name,
      })));
    }).catch(cause => { if (active) setError(message(cause, "Gagal memuat pilihan pihak.")); });
    return () => { active = false; };
  }, [kind]);

  const totalPages = summary ? Math.max(1, Math.ceil(summary.totalParties / summary.pageSize)) : 1;

  return (
    <div>
      <InvoiceNav kind={kind} active="summary" />
      <div className="mb-5 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="text-2xl font-semibold text-slate-900">
            Ringkasan {invoiceLabel(kind).toLowerCase()}
          </h1>
          <p className="mt-1 text-sm text-slate-600">
            Hanya faktur Posted yang dihitung. Draft dan Reversed tidak menjadi transaksi berjalan.
          </p>
        </div>
        <button type="button" onClick={() => window.print()}
          className="rounded-lg border border-slate-300 px-3 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50 print:hidden">
          Cetak ringkasan
        </button>
      </div>

      <section className="mb-4 grid gap-3 rounded-xl border border-slate-200 bg-white p-4 shadow-sm md:grid-cols-2 xl:grid-cols-4 print:hidden">
        <label className="text-xs font-medium text-slate-500">
          Dari tanggal
          <input type="date" value={startDate} onChange={event => { setStartDate(event.target.value); setPage(1); }}
            className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
        </label>
        <label className="text-xs font-medium text-slate-500">
          Sampai tanggal
          <input type="date" value={endDate} onChange={event => { setEndDate(event.target.value); setPage(1); }}
            className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
        </label>
        <label className="text-xs font-medium text-slate-500">
          {partyLabel(kind)}
          <select value={partyId} onChange={event => { setPartyId(event.target.value); setPage(1); }}
            className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
            <option value="">Semua {partyLabel(kind).toLowerCase()}</option>
            {parties.map(party => (
              <option key={party.id} value={party.id}>{party.code} — {party.name}</option>
            ))}
          </select>
        </label>
        <button type="button" onClick={() => { setStartDate(""); setEndDate(""); setPartyId(""); setPage(1); }}
          className="self-end rounded-lg border border-slate-300 px-3 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50">
          Reset filter
        </button>
      </section>

      {error ? <div className="mb-4 rounded-lg border border-rose-200 bg-rose-50 p-3 text-sm text-rose-800">{error}</div> : null}

      {loading && !summary ? <p className="text-slate-600">Memuat ringkasan…</p> : null}

      {summary ? (
        <>
          <section className="mb-5 grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
            <SummaryCard label="Jumlah faktur" value={String(summary.totals.invoiceCount)}
              hint={`Total ${rupiah(summary.totals.totalAmount)}`} />
            <SummaryCard label="Lunas" value={String(summary.totals.paidCount)}
              hint={`Nilai ${rupiah(summary.totals.paidAmount)}`} tone="emerald" />
            <SummaryCard label="Dibayar sebagian" value={String(summary.totals.partiallyPaidCount)}
              hint={`Nilai ${rupiah(summary.totals.partiallyPaidAmount)}`} tone="sky" />
            <SummaryCard label="Belum dibayar" value={String(summary.totals.unpaidCount)}
              hint={`Nilai ${rupiah(summary.totals.unpaidAmount)}`} tone="amber" />
          </section>

          <section className="mb-5 rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
            <div className="flex flex-wrap items-end justify-between gap-3">
              <div>
                <h2 className="text-lg font-semibold text-slate-900">Sisa {kind === "sales" ? "piutang" : "utang"}</h2>
                <p className="text-sm text-slate-600">Total outstanding dari seluruh faktur Posted pada filter.</p>
              </div>
              <div className="text-2xl font-semibold text-slate-900">{rupiah(summary.totals.outstandingAmount)}</div>
            </div>
          </section>

          <section className="mb-5 overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
            <div className="border-b border-slate-200 px-5 py-4">
              <h2 className="text-lg font-semibold text-slate-900">Per {partyLabel(kind).toLowerCase()}</h2>
              <p className="mt-1 text-sm text-slate-600">
                Nilai pada kolom status adalah total faktur dalam status tersebut, bukan nominal pembayaran.
              </p>
            </div>
            <div className="overflow-x-auto">
              <table className="w-full min-w-[980px] text-left text-sm">
                <thead className="border-b border-slate-200 bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                  <tr>
                    <th className="px-4 py-3">{partyLabel(kind)}</th>
                    <th className="px-4 py-3 text-right">Faktur</th>
                    <th className="px-4 py-3 text-right">Total</th>
                    <th className="px-4 py-3 text-right">Lunas</th>
                    <th className="px-4 py-3 text-right">Sebagian</th>
                    <th className="px-4 py-3 text-right">Belum bayar</th>
                    <th className="px-4 py-3 text-right">Sisa</th>
                  </tr>
                </thead>
                <tbody>
                  {summary.parties.length > 0 ? summary.parties.map(party => (
                    <tr key={party.id} className="border-b border-slate-100">
                      <td className="px-4 py-3">
                        <div className="font-medium text-slate-800">{party.name}</div>
                        <div className="text-xs text-slate-500">{party.code}</div>
                      </td>
                      <td className="px-4 py-3 text-right text-slate-700">{party.invoiceCount}</td>
                      <td className="px-4 py-3 text-right font-medium text-slate-900">{rupiah(party.totalAmount)}</td>
                      <td className="px-4 py-3 text-right text-slate-700">{rupiah(party.paidAmount)}</td>
                      <td className="px-4 py-3 text-right text-slate-700">{rupiah(party.partiallyPaidAmount)}</td>
                      <td className="px-4 py-3 text-right text-slate-700">{rupiah(party.unpaidAmount)}</td>
                      <td className="px-4 py-3 text-right font-medium text-slate-900">{rupiah(party.outstandingAmount)}</td>
                    </tr>
                  )) : (
                    <tr><td colSpan={7} className="px-4 py-8 text-center text-slate-500">
                      Tidak ada faktur Posted pada filter ini.
                    </td></tr>
                  )}
                </tbody>
              </table>
            </div>
            <div className="flex flex-wrap items-center justify-between gap-3 border-t border-slate-200 px-4 py-3 text-sm text-slate-600 print:hidden">
              <span>{summary.totalParties} {partyLabel(kind).toLowerCase()} · halaman {summary.page} dari {totalPages}</span>
              <div className="flex gap-2">
                <button type="button" disabled={page <= 1} onClick={() => setPage(current => Math.max(1, current - 1))}
                  className="rounded-lg border border-slate-300 px-3 py-1.5 disabled:opacity-40">Sebelumnya</button>
                <button type="button" disabled={page >= totalPages} onClick={() => setPage(current => current + 1)}
                  className="rounded-lg border border-slate-300 px-3 py-1.5 disabled:opacity-40">Berikutnya</button>
              </div>
            </div>
          </section>

          <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
            <div className="border-b border-slate-200 px-5 py-4">
              <h2 className="text-lg font-semibold text-slate-900">Per periode</h2>
            </div>
            <div className="overflow-x-auto">
              <table className="w-full min-w-[560px] text-left text-sm">
                <thead className="border-b border-slate-200 bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                  <tr>
                    <th className="px-4 py-3">Periode</th>
                    <th className="px-4 py-3 text-right">Faktur</th>
                    <th className="px-4 py-3 text-right">Total</th>
                    <th className="px-4 py-3 text-right">Outstanding</th>
                  </tr>
                </thead>
                <tbody>
                  {summary.periods.length > 0 ? summary.periods.map(period => (
                    <tr key={period.period} className="border-b border-slate-100">
                      <td className="px-4 py-3 text-slate-800">{period.period}</td>
                      <td className="px-4 py-3 text-right text-slate-700">{period.invoiceCount}</td>
                      <td className="px-4 py-3 text-right font-medium text-slate-900">{rupiah(period.totalAmount)}</td>
                      <td className="px-4 py-3 text-right text-slate-700">{rupiah(period.outstandingAmount)}</td>
                    </tr>
                  )) : (
                    <tr><td colSpan={4} className="px-4 py-8 text-center text-slate-500">
                      Belum ada periode dengan faktur Posted.
                    </td></tr>
                  )}
                </tbody>
              </table>
            </div>
          </section>
        </>
      ) : null}
    </div>
  );
}

function SummaryCard({ label, value, hint, tone = "slate" }: {
  label: string;
  value: string;
  hint: string;
  tone?: "slate" | "emerald" | "sky" | "amber";
}) {
  const toneClass = tone === "emerald"
    ? "text-emerald-800 bg-emerald-50 border-emerald-200"
    : tone === "sky"
      ? "text-sky-800 bg-sky-50 border-sky-200"
      : tone === "amber"
        ? "text-amber-800 bg-amber-50 border-amber-200"
        : "text-slate-800 bg-slate-50 border-slate-200";
  return (
    <div className={`rounded-xl border p-4 shadow-sm ${toneClass}`}>
      <div className="text-xs font-medium uppercase tracking-wide opacity-80">{label}</div>
      <div className="mt-2 text-2xl font-semibold">{value}</div>
      <div className="mt-1 text-sm opacity-80">{hint}</div>
    </div>
  );
}
