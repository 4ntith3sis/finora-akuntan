"use client";

import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import Link from "next/link";
import { adminApi, type SessionUser } from "@/lib/api/auth";
import { type Paged, rupiah, tanggal } from "@/components/journal/journal-types";
import { InvoiceNav } from "./invoice-nav";
import {
  type InvoiceKind,
  type InvoiceRecord,
  type SalesInvoiceListDto,
  type PurchaseInvoiceListDto,
  invoiceLabel,
  invoicePagePath,
  invoiceStatusBadgeClass,
  invoiceStatusLabel,
  normalizeInvoiceList,
  partyLabel,
  paymentStatusBadgeClass,
  paymentStatusLabel,
} from "./invoice-types";

type PartyDto = { id: string; name: string; customerCode?: string; supplierCode?: string };
type PartyOption = { id: string; code: string; name: string };

const message = (cause: unknown, fallback: string): string =>
  cause instanceof Error ? cause.message : fallback;

const INVOICE_STATUSES = ["Draft", "Posted", "Reversed"] as const;
const PAYMENT_STATUSES = ["Unpaid", "PartiallyPaid", "Paid"] as const;

/** Daftar faktur dengan filter status, status pembayaran, pihak, tanggal, dan paginasi. */
export function InvoicesPanel({ kind, user }: { kind: InvoiceKind; user: SessionUser }) {
  const canWrite = user.roles.includes("Administrator") || user.roles.includes("Accountant");
  const [list, setList] = useState<Paged<InvoiceRecord> | null>(null);
  const [parties, setParties] = useState<PartyOption[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [search, setSearch] = useState("");
  const [partyId, setPartyId] = useState("");
  const [status, setStatus] = useState("");
  const [paymentStatus, setPaymentStatus] = useState("");
  const [startDate, setStartDate] = useState("");
  const [endDate, setEndDate] = useState("");
  const [overdue, setOverdue] = useState("");
  const [page, setPage] = useState(1);
  const requestRef = useRef(0);

  const partyKey = kind === "sales" ? "customerId" : "supplierId";

  const load = useCallback(async () => {
    const requestId = ++requestRef.current;
    const params = new URLSearchParams({ page: String(page), pageSize: "20" });
    if (search) params.set("search", search);
    if (partyId) params.set(partyKey, partyId);
    if (status) params.set("status", status);
    if (paymentStatus) params.set("paymentStatus", paymentStatus);
    if (startDate) params.set("startDate", startDate);
    if (endDate) params.set("endDate", endDate);
    if (overdue) params.set("overdue", overdue);
    try {
      const data = await adminApi<Paged<SalesInvoiceListDto | PurchaseInvoiceListDto>>(
        `${kind === "sales" ? "sales/invoices" : "purchases/invoices"}?${params.toString()}`);
      if (requestId !== requestRef.current) return;
      setList({
        items: data.items.map(item => normalizeInvoiceList(kind, item)),
        total: data.total,
        page: data.page,
        pageSize: data.pageSize,
      });
      setLoading(false);
    } catch (cause) {
      if (requestId !== requestRef.current) return;
      setLoading(false);
      setError(message(cause, `Gagal memuat ${invoiceLabel(kind).toLowerCase()}.`));
    }
  }, [endDate, kind, overdue, page, partyId, partyKey, paymentStatus, search, startDate, status]);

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

  useEffect(() => {
    const timer = window.setTimeout(() => {
      const value = new URLSearchParams(window.location.search).get(partyKey);
      if (value) { setPartyId(value); setPage(1); }
    }, 0);
    return () => window.clearTimeout(timer);
  }, [partyKey]);

  const totalPages = useMemo(() => list ? Math.max(1, Math.ceil(list.total / list.pageSize)) : 1, [list]);

  function resetPage<T>(setter: (value: T) => void) {
    return (value: T) => { setter(value); setPage(1); };
  }

  return (
    <div>
      <InvoiceNav kind={kind} active="list" />
      <div className="mb-5 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="text-2xl font-semibold text-slate-900">{invoiceLabel(kind)}</h1>
          <p className="mt-1 text-sm text-slate-600">
            Draft belum memengaruhi GL. Posting membuat tepat satu {kind === "sales" ? "piutang" : "utang"}
            {" "}dan satu jurnal multi-baris.
          </p>
        </div>
        {canWrite ? (
          <Link href={`${invoicePagePath(kind)}/new`}
            className="rounded-lg bg-slate-900 px-4 py-2.5 text-sm font-semibold text-white hover:bg-slate-700">
            Buat {invoiceLabel(kind).toLowerCase()}
          </Link>
        ) : null}
      </div>

      <section className="mb-4 grid gap-3 rounded-xl border border-slate-200 bg-white p-4 shadow-sm md:grid-cols-2 xl:grid-cols-4">
        <input value={search} onChange={event => resetPage(setSearch)(event.target.value)}
          placeholder="Cari nomor, keterangan, referensi, pihak"
          className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
        <select value={partyId} onChange={event => resetPage(setPartyId)(event.target.value)}
          className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
          <option value="">Semua {partyLabel(kind).toLowerCase()}</option>
          {parties.map(party => (
            <option key={party.id} value={party.id}>{party.code} — {party.name}</option>
          ))}
        </select>
        <select value={status} onChange={event => resetPage(setStatus)(event.target.value)}
          className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
          <option value="">Semua status</option>
          {INVOICE_STATUSES.map(item => (
            <option key={item} value={item}>{invoiceStatusLabel(item)}</option>
          ))}
        </select>
        <select value={paymentStatus} onChange={event => resetPage(setPaymentStatus)(event.target.value)}
          className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
          <option value="">Semua status pembayaran</option>
          {PAYMENT_STATUSES.map(item => (
            <option key={item} value={item}>{paymentStatusLabel(item)}</option>
          ))}
        </select>
        <label className="text-xs font-medium text-slate-500">
          Dari tanggal
          <input type="date" value={startDate} onChange={event => resetPage(setStartDate)(event.target.value)}
            className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
        </label>
        <label className="text-xs font-medium text-slate-500">
          Sampai tanggal
          <input type="date" value={endDate} onChange={event => resetPage(setEndDate)(event.target.value)}
            className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
        </label>
        <label className="text-xs font-medium text-slate-500">
          Jatuh tempo
          <select value={overdue} onChange={event => resetPage(setOverdue)(event.target.value)}
            className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
            <option value="">Semua</option>
            <option value="true">Lewat jatuh tempo</option>
            <option value="false">Belum lewat</option>
          </select>
        </label>
        <button type="button" onClick={() => {
          setSearch(""); setPartyId(""); setStatus(""); setPaymentStatus("");
          setStartDate(""); setEndDate(""); setOverdue(""); setPage(1);
        }} className="self-end rounded-lg border border-slate-300 px-3 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50">
          Reset filter
        </button>
      </section>

      {error ? <div className="mb-4 rounded-lg border border-rose-200 bg-rose-50 p-3 text-sm text-rose-800">{error}</div> : null}

      <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
        <div className="overflow-x-auto">
          <table className="w-full min-w-[980px] text-left text-sm">
            <thead className="border-b border-slate-200 bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
              <tr>
                <th className="px-4 py-3">Nomor</th>
                <th className="px-4 py-3">{partyLabel(kind)}</th>
                <th className="px-4 py-3">Tanggal</th>
                <th className="px-4 py-3">Jatuh tempo</th>
                <th className="px-4 py-3 text-right">Total</th>
                <th className="px-4 py-3 text-right">Sisa</th>
                <th className="px-4 py-3">Status</th>
                <th className="px-4 py-3">Pembayaran</th>
                <th className="px-4 py-3">Jurnal</th>
              </tr>
            </thead>
            <tbody>
              {loading ? (
                <tr><td colSpan={9} className="px-4 py-8 text-center text-slate-500">Memuat faktur…</td></tr>
              ) : list && list.items.length > 0 ? list.items.map(row => (
                <tr key={row.id} className="border-b border-slate-100 hover:bg-slate-50">
                  <td className="px-4 py-3">
                    <Link href={`${invoicePagePath(kind)}/${row.id}`}
                      className="font-medium text-slate-900 underline-offset-2 hover:underline">
                      {row.invoiceNumber}
                    </Link>
                    {row.supplierInvoiceReference ? (
                      <div className="text-xs text-slate-500">Ref. {row.supplierInvoiceReference}</div>
                    ) : null}
                  </td>
                  <td className="px-4 py-3">
                    <div className="font-medium text-slate-800">{row.partyName}</div>
                    <div className="text-xs text-slate-500">{row.partyCode}</div>
                  </td>
                  <td className="px-4 py-3 text-slate-700">{tanggal(row.invoiceDate)}</td>
                  <td className="px-4 py-3">
                    <span className={row.isOverdue ? "font-medium text-rose-700" : "text-slate-700"}>
                      {tanggal(row.dueDate)}
                    </span>
                  </td>
                  <td className="px-4 py-3 text-right font-medium text-slate-900">{rupiah(row.totalAmount)}</td>
                  <td className="px-4 py-3 text-right text-slate-800">{rupiah(row.outstandingAmount)}</td>
                  <td className="px-4 py-3">
                    <span className={`inline-flex rounded-full px-2 py-1 text-xs font-medium ${invoiceStatusBadgeClass(row.status)}`}>
                      {invoiceStatusLabel(row.status)}
                    </span>
                  </td>
                  <td className="px-4 py-3">
                    <span className={`inline-flex rounded-full px-2 py-1 text-xs font-medium ${paymentStatusBadgeClass(row.paymentStatus)}`}>
                      {paymentStatusLabel(row.paymentStatus)}
                    </span>
                  </td>
                  <td className="px-4 py-3">
                    {row.journalId ? (
                      <Link href={`/accounting/general-journal/${row.journalId}`}
                        className="text-sm font-medium text-slate-700 underline-offset-2 hover:underline">
                        {row.journalNumber}
                      </Link>
                    ) : <span className="text-slate-400">—</span>}
                  </td>
                </tr>
              )) : (
                <tr><td colSpan={9} className="px-4 py-8 text-center text-slate-500">
                  Tidak ada faktur yang cocok dengan filter.
                </td></tr>
              )}
            </tbody>
          </table>
        </div>
        <div className="flex flex-wrap items-center justify-between gap-3 border-t border-slate-200 px-4 py-3 text-sm text-slate-600">
          <span>
            {list ? `${list.total} faktur · halaman ${list.page} dari ${totalPages}` : "—"}
          </span>
          <div className="flex gap-2">
            <button type="button" disabled={page <= 1} onClick={() => setPage(current => Math.max(1, current - 1))}
              className="rounded-lg border border-slate-300 px-3 py-1.5 disabled:opacity-40">Sebelumnya</button>
            <button type="button" disabled={page >= totalPages} onClick={() => setPage(current => current + 1)}
              className="rounded-lg border border-slate-300 px-3 py-1.5 disabled:opacity-40">Berikutnya</button>
          </div>
        </div>
      </section>
    </div>
  );
}
