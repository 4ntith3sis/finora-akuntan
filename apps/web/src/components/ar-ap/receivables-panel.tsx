"use client";

import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import Link from "next/link";
import { adminApi, adminApiMessage, type SessionUser } from "@/lib/api/auth";
import { type Paged, rupiah, tanggal } from "@/components/journal/journal-types";
import { type BankTransactionListItem, type CashMovement, todayIso } from "@/components/cash-bank/cash-bank-types";
import { ArApNav } from "./ar-ap-nav";
import {
  type AccountLite,
  type AllocationResult,
  type CustomerDto,
  type PaymentAllocation,
  type PaymentKind,
  type ReceivableDetail,
  type ReceivableListItem,
  SUBLEDGER_STATUSES,
  subledgerStatusBadgeClass,
  subledgerStatusLabel,
} from "./ar-ap-types";

const message = (cause: unknown, fallback: string): string => (cause instanceof Error ? cause.message : fallback);

type PartyOption = { id: string; code: string; name: string };
type PaymentOption = { id: string; number: string; date: string; amount: number; counterpartLabel: string };

/** Transaksi Piutang (§6 & §8): daftar, create, post, reversal, riwayat bayar & alokasi. */
export function ReceivablesPanel({ user }: { user: SessionUser }) {
  const canWrite = user.roles.includes("Administrator") || user.roles.includes("Accountant");

  // ---------- Daftar ----------
  const [list, setList] = useState<Paged<ReceivableListItem> | null>(null);
  const [loading, setLoading] = useState(true);
  const [search, setSearch] = useState("");
  const [customerId, setCustomerId] = useState("");
  const [status, setStatus] = useState("");
  const [overdue, setOverdue] = useState("");
  const [startDate, setStartDate] = useState("");
  const [endDate, setEndDate] = useState("");
  const [page, setPage] = useState(1);
  const reqRef = useRef(0);

  // ---------- Pilihan ----------
  const [customers, setCustomers] = useState<PartyOption[]>([]);
  const [counterparts, setCounterparts] = useState<AccountLite[]>([]);
  const [receivableAccounts, setReceivableAccounts] = useState<AccountLite[]>([]);

  // ---------- Detail, form & alokasi ----------
  const [detail, setDetail] = useState<ReceivableDetail | null>(null);
  const [showCreate, setShowCreate] = useState(false);
  const [allocOpen, setAllocOpen] = useState(false);
  const [paymentKind, setPaymentKind] = useState<PaymentKind>("Cash");
  const [cashPayments, setCashPayments] = useState<PaymentOption[]>([]);
  const [bankPayments, setBankPayments] = useState<PaymentOption[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const load = useCallback(async () => {
    const requestId = ++reqRef.current;
    const params = new URLSearchParams({ page: String(page), pageSize: "20" });
    if (search) params.set("search", search);
    if (customerId) params.set("customerId", customerId);
    if (status) params.set("status", status);
    if (overdue) params.set("overdue", overdue);
    if (startDate) params.set("startDate", startDate);
    if (endDate) params.set("endDate", endDate);
    try {
      const data = await adminApi<Paged<ReceivableListItem>>(`receivables?${params.toString()}`);
      if (requestId === reqRef.current) { setList(data); setLoading(false); }
    } catch (cause) {
      if (requestId === reqRef.current) { setLoading(false); setError(message(cause, "Gagal memuat piutang.")); }
    }
  }, [customerId, endDate, overdue, page, search, startDate, status]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  // Tautan mendalam dari detail pelanggan / aging: /receivables?customerId=…
  useEffect(() => {
    const timer = window.setTimeout(() => {
      const cid = new URLSearchParams(window.location.search).get("customerId");
      if (cid) setCustomerId(cid);
    }, 0);
    return () => window.clearTimeout(timer);
  }, []);

  useEffect(() => {
    let isMounted = true;
    void Promise.all([
      adminApi<Paged<CustomerDto>>("customers?active=true&page=1&pageSize=100"),
      adminApi<Paged<AccountLite>>("accounts?type=Revenue&active=true&header=false&page=1&pageSize=100"),
      adminApi<Paged<AccountLite>>("accounts?type=Asset&active=true&header=false&page=1&pageSize=100"),
    ])
      .then(([custs, revenue, assets]) => {
        if (!isMounted) return;
        setCustomers(custs.items.map(c => ({ id: c.id, code: c.customerCode, name: c.name })));
        setCounterparts(revenue.items);
        setReceivableAccounts(assets.items);
      })
      .catch(cause => { if (isMounted) setError(message(cause, "Gagal memuat pilihan data.")); });
    return () => { isMounted = false; };
  }, []);

  // Penerimaan Posted (kas & bank) untuk picker alokasi — dimuat saat formulir dibuka.
  useEffect(() => {
    if (!allocOpen) return;
    let isMounted = true;
    void Promise.all([
      adminApi<Paged<CashMovement>>("cash/transactions?kind=Receipt&status=Posted&page=1&pageSize=50"),
      adminApi<Paged<BankTransactionListItem>>("bank/transactions?type=Receipt&status=Posted&page=1&pageSize=50"),
    ])
      .then(([cash, bank]) => {
        if (!isMounted) return;
        setCashPayments(cash.items.map(tx => ({ id: tx.id, number: tx.transactionNumber, date: tx.transactionDate, amount: tx.amount, counterpartLabel: tx.counterpartLabel })));
        setBankPayments(bank.items.map(tx => ({ id: tx.id, number: tx.transactionNumber, date: tx.transactionDate, amount: tx.amount, counterpartLabel: tx.counterpartLabel })));
      })
      .catch(cause => { if (isMounted) setError(message(cause, "Gagal memuat daftar penerimaan.")); });
    return () => { isMounted = false; };
  }, [allocOpen]);

  // ---------- Aksi ----------

  async function create(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true); setError(""); setNotice("");
    const form = new FormData(event.currentTarget);
    const body = {
      customerId: String(form.get("customerId")),
      transactionDate: String(form.get("transactionDate")),
      dueDate: String(form.get("dueDate") ?? "") || null,
      description: String(form.get("description")),
      referenceNumber: String(form.get("referenceNumber") ?? "").trim() || null,
      amount: Number(form.get("amount")),
      receivableAccountId: String(form.get("receivableAccountId") ?? "") || null,
      counterpartAccountId: String(form.get("counterpartAccountId")),
    };
    try {
      const dto = await adminApi<ReceivableDetail>("receivables", { method: "POST", body });
      setNotice(`Piutang ${dto.receivableNumber} dibuat sebagai Draft.`);
      setShowCreate(false);
      setDetail(dto);
      await load();
    } catch (cause) {
      setError(message(cause, "Piutang gagal dibuat."));
    } finally {
      setBusy(false);
    }
  }

  async function openDetail(id: string) {
    setBusy(true); setError("");
    try {
      setDetail(await adminApi<ReceivableDetail>(`receivables/${id}`));
    } catch (cause) {
      setError(message(cause, "Detail piutang gagal dimuat."));
    } finally {
      setBusy(false);
    }
  }

  async function postRow(id: string) {
    setBusy(true); setError(""); setNotice("");
    try {
      const dto = await adminApi<ReceivableDetail>(`receivables/${id}/post`, { method: "POST" });
      setNotice(`Piutang ${dto.receivableNumber} diposting ke jurnal.`);
      setDetail(dto);
      await load();
    } catch (cause) {
      setError(message(cause, "Piutang gagal diposting."));
    } finally {
      setBusy(false);
    }
  }

  async function reverseRow(row: ReceivableDetail) {
    if (!window.confirm(`Batalkan piutang ${row.receivableNumber}? Jurnal reversal dibuat otomatis dan seluruh alokasi pembayaran harus dilepas terlebih dulu.`)) return;
    setBusy(true); setError(""); setNotice("");
    try {
      const dto = await adminApi<ReceivableDetail>(`receivables/${row.id}/reverse`, { method: "POST", body: {} });
      setNotice(`Piutang ${dto.receivableNumber} di-reverse. Jurnal reversal: ${dto.reversalJournalNumber ?? "-"}.`);
      setDetail(dto);
      await load();
    } catch (cause) {
      setError(message(cause, "Piutang gagal di-reverse."));
    } finally {
      setBusy(false);
    }
  }

  async function allocate(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!detail) return;
    setBusy(true); setError(""); setNotice("");
    const form = new FormData(event.currentTarget);
    const amount = Number(form.get("amount"));
    try {
      const result = await adminApi<AllocationResult>("payment-allocations", {
        method: "POST",
        body: {
          paymentKind,
          paymentId: String(form.get("paymentId")),
          receivableId: detail.id,
          payableId: null,
          customerId: detail.customerId,
          supplierId: null,
          amount,
        },
      });
      setNotice(`Alokasi ${rupiah(amount)} dicatat. Sisa piutang ${rupiah(result.outstanding)} (${subledgerStatusLabel(result.status)}).`);
      setAllocOpen(false);
      await openDetail(detail.id);
      await load();
    } catch (cause) {
      setError(message(cause, "Alokasi gagal dicatat."));
    } finally {
      setBusy(false);
    }
  }

  async function releaseAllocation(allocation: PaymentAllocation) {
    if (!window.confirm(`Lepas alokasi ${rupiah(allocation.amount)} dari pembayaran ${allocation.paymentNumber}? Outstanding dipulihkan.`)) return;
    setBusy(true); setError(""); setNotice("");
    try {
      const msg = await adminApiMessage(`payment-allocations/${allocation.id}`, { method: "DELETE" });
      setNotice(msg);
      if (detail) await openDetail(detail.id);
      await load();
    } catch (cause) {
      setError(message(cause, "Alokasi gagal dilepas."));
    } finally {
      setBusy(false);
    }
  }

  const totalPages = Math.max(1, Math.ceil((list?.total ?? 0) / 20));
  const paymentOptions = paymentKind === "Cash" ? cashPayments : bankPayments;

  return (
    <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
      <div className="flex flex-col gap-4 border-b border-slate-200 p-5 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h1 className="text-xl font-bold text-[#102a43]">Piutang usaha</h1>
          <p className="mt-1 text-sm text-slate-500">Pengakuan piutang manual, posting, pembayaran, dan alokasi.</p>
        </div>
        {canWrite && (
          <button onClick={() => { setShowCreate(!showCreate); setError(""); }} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white">
            {showCreate ? "Tutup formulir" : "Tambah piutang"}
          </button>
        )}
      </div>

      <ArApNav kind="AR" />

      {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}
      {notice && <p role="status" className="m-5 rounded-lg bg-emerald-50 p-3 text-sm text-emerald-800">{notice}</p>}

      {showCreate && (
        <form onSubmit={create} className="grid gap-3 border-b border-slate-200 bg-slate-50 p-5 sm:grid-cols-2 lg:grid-cols-3">
          <label className="grid gap-1 text-sm">
            Pelanggan
            <select name="customerId" required defaultValue={customerId} className="rounded-lg border border-slate-300 px-3 py-2">
              <option value="">— pilih —</option>
              {customers.map(item => <option key={item.id} value={item.id}>{item.code} — {item.name}</option>)}
            </select>
          </label>
          <label className="grid gap-1 text-sm">
            Tanggal transaksi
            <input type="date" name="transactionDate" required defaultValue={todayIso()} className="rounded-lg border border-slate-300 px-3 py-2" />
          </label>
          <label className="grid gap-1 text-sm">
            Jatuh tempo
            <input type="date" name="dueDate" className="rounded-lg border border-slate-300 px-3 py-2" />
            <span className="text-xs text-slate-400">Kosong = ikut syarat bayar pelanggan</span>
          </label>
          <label className="grid gap-1 text-sm sm:col-span-2">
            Keterangan
            <input name="description" required maxLength={500} placeholder="Contoh: Penjualan jasa konsultasi" className="rounded-lg border border-slate-300 px-3 py-2" />
          </label>
          <label className="grid gap-1 text-sm">
            Nomor referensi
            <input name="referenceNumber" maxLength={100} placeholder="Opsional" className="rounded-lg border border-slate-300 px-3 py-2" />
          </label>
          <label className="grid gap-1 text-sm">
            Nominal (Rp)
            <input name="amount" type="number" required min="0.01" step="0.01" placeholder="0" className="rounded-lg border border-slate-300 px-3 py-2" />
          </label>
          <label className="grid gap-1 text-sm">
            Akun piutang
            <select name="receivableAccountId" defaultValue="" className="rounded-lg border border-slate-300 px-3 py-2">
              <option value="">— ikuti pemetaan pelanggan —</option>
              {receivableAccounts.map(item => <option key={item.id} value={item.id}>{item.accountCode} — {item.accountName}</option>)}
            </select>
          </label>
          <label className="grid gap-1 text-sm">
            Akun lawan (pendapatan)
            <select name="counterpartAccountId" required className="rounded-lg border border-slate-300 px-3 py-2">
              <option value="">— pilih —</option>
              {counterparts.map(item => <option key={item.id} value={item.id}>{item.accountCode} — {item.accountName}</option>)}
            </select>
          </label>
          <div className="flex items-end gap-2">
            <button disabled={busy} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy ? "Menyimpan…" : "Simpan piutang"}</button>
            <button type="button" onClick={() => setShowCreate(false)} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Batal</button>
          </div>
        </form>
      )}

      {detail && (
        <article className="m-5 rounded-xl border border-teal-200 bg-teal-50/50 p-5">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="flex flex-wrap items-center gap-3">
              <h3 className="font-mono text-sm font-bold text-teal-900">{detail.receivableNumber}</h3>
              <span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${subledgerStatusBadgeClass(detail.status)}`}>{subledgerStatusLabel(detail.status)}</span>
              {detail.isOverdue && detail.status !== "Paid" && detail.status !== "Reversed" && (
                <span className="rounded-full bg-rose-50 px-2.5 py-1 text-xs font-semibold text-rose-700">Jatuh tempo lewat</span>
              )}
            </div>
            <button onClick={() => setDetail(null)} className="text-sm font-semibold text-slate-600">Tutup</button>
          </div>
          <dl className="mt-3 grid gap-x-6 gap-y-2 text-sm sm:grid-cols-2 lg:grid-cols-3">
            <div><dt className="text-xs text-slate-500">Pelanggan</dt><dd className="text-slate-900">{detail.customerCode} — {detail.customerName}</dd></div>
            <div><dt className="text-xs text-slate-500">Tanggal</dt><dd className="text-slate-900">{tanggal(detail.transactionDate)}</dd></div>
            <div><dt className="text-xs text-slate-500">Jatuh tempo</dt><dd className="text-slate-900">{tanggal(detail.dueDate)}</dd></div>
            <div><dt className="text-xs text-slate-500">Akun piutang</dt><dd className="text-slate-900">{detail.receivableAccountCode} — {detail.receivableAccountName}</dd></div>
            <div><dt className="text-xs text-slate-500">Akun lawan</dt><dd className="text-slate-900">{detail.counterpartCode} — {detail.counterpartName}</dd></div>
            <div><dt className="text-xs text-slate-500">Referensi</dt><dd className="text-slate-900">{detail.referenceNumber ?? "—"}</dd></div>
            <div className="sm:col-span-2"><dt className="text-xs text-slate-500">Keterangan</dt><dd className="text-slate-900">{detail.description}</dd></div>
            <div><dt className="text-xs text-slate-500">Nominal awal</dt><dd className="text-slate-900">{rupiah(detail.originalAmount)}</dd></div>
            <div><dt className="text-xs text-slate-500">Sisa outstanding</dt><dd className="font-semibold text-slate-900">{rupiah(detail.outstandingAmount)}</dd></div>
            <div><dt className="text-xs text-slate-500">Dibuat oleh</dt><dd className="text-slate-900">{detail.createdByName ?? "—"} · {new Date(detail.createdAt).toLocaleString("id-ID")}</dd></div>
            {detail.postedAt && <div><dt className="text-xs text-slate-500">Diposting oleh</dt><dd className="text-slate-900">{detail.postedByName ?? "—"} · {new Date(detail.postedAt).toLocaleString("id-ID")}</dd></div>}
            {detail.reversedAt && <div><dt className="text-xs text-slate-500">Di-reverse oleh</dt><dd className="text-slate-900">{detail.reversedByName ?? "—"} · {new Date(detail.reversedAt).toLocaleString("id-ID")}</dd></div>}
          </dl>

          <div className="mt-4 flex flex-wrap items-center gap-2">
            {detail.journalId && (
              <Link href={`/accounting/general-journal/${detail.journalId}`} className="rounded-lg border border-teal-800 px-3 py-1.5 text-sm font-semibold text-teal-900">
                Lihat jurnal {detail.journalNumber}
              </Link>
            )}
            {detail.reversalJournalId && (
              <Link href={`/accounting/general-journal/${detail.reversalJournalId}`} className="rounded-lg border border-amber-500 px-3 py-1.5 text-sm font-semibold text-amber-800">
                Jurnal reversal {detail.reversalJournalNumber}
              </Link>
            )}
            {canWrite && detail.status === "Draft" && (
              <button disabled={busy} onClick={() => void postRow(detail.id)} className="rounded-lg bg-teal-800 px-3 py-1.5 text-sm font-semibold text-white disabled:opacity-50">Posting sekarang</button>
            )}
            {canWrite && detail.status !== "Draft" && detail.status !== "Reversed" && (
              <button disabled={busy} onClick={() => setAllocOpen(!allocOpen)} className="rounded-lg border border-slate-300 px-3 py-1.5 text-sm font-semibold text-slate-700 disabled:opacity-50">
                {allocOpen ? "Tutup alokasi" : "Catat pembayaran"}
              </button>
            )}
            {canWrite && (detail.status === "Open" || detail.status === "PartiallyPaid") && (
              <button disabled={busy} onClick={() => void reverseRow(detail)} className="rounded-lg border border-amber-500 px-3 py-1.5 text-sm font-semibold text-amber-800 disabled:opacity-50">Batalkan (reversal)</button>
            )}
          </div>

          {allocOpen && (
            <form onSubmit={allocate} className="mt-4 grid gap-3 rounded-xl border border-slate-200 bg-white p-4 sm:grid-cols-2 lg:grid-cols-4">
              <label className="grid gap-1 text-sm">
                Sumber pembayaran
                <select value={paymentKind} onChange={event => setPaymentKind(event.target.value as PaymentKind)} className="rounded-lg border border-slate-300 px-3 py-2">
                  <option value="Cash">Kas</option>
                  <option value="Bank">Bank</option>
                </select>
              </label>
              <label className="grid gap-1 text-sm sm:col-span-2">
                Penerimaan Posted
                <select name="paymentId" required className="rounded-lg border border-slate-300 px-3 py-2">
                  <option value="">— pilih penerimaan —</option>
                  {paymentOptions.map(item => (
                    <option key={item.id} value={item.id}>
                      {item.number} · {tanggal(item.date)} · {rupiah(item.amount)} · {item.counterpartLabel}
                    </option>
                  ))}
                </select>
              </label>
              <label className="grid gap-1 text-sm">
                Nominal alokasi (Rp)
                <input name="amount" type="number" required min="0.01" step="0.01" max={detail.outstandingAmount} placeholder="0" className="rounded-lg border border-slate-300 px-3 py-2" />
              </label>
              <div className="flex items-end gap-2 lg:col-span-4">
                <button disabled={busy} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy ? "Menyimpan…" : "Alokasikan"}</button>
                <span className="text-xs text-slate-500">Akun lawan penerimaan wajib sama dengan akun piutang transaksi ini.</span>
              </div>
            </form>
          )}

          <div className="mt-4">
            <h4 className="text-sm font-semibold text-slate-700">Riwayat pembayaran ({detail.payments.length})</h4>
            <div className="mt-2 overflow-x-auto rounded-xl border border-slate-200 bg-white">
              <table className="w-full min-w-[720px] text-left text-sm">
                <thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                  <tr>
                    <th className="px-4 py-2">Tanggal bayar</th>
                    <th className="px-4 py-2">Pembayaran</th>
                    <th className="px-4 py-2">Sumber</th>
                    <th className="px-4 py-2 text-right">Nominal bayar</th>
                    <th className="px-4 py-2 text-right">Dialokasikan</th>
                    <th className="px-4 py-2">Oleh</th>
                    {canWrite && <th className="px-4 py-2">Tindakan</th>}
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-100">
                  {detail.payments.map(item => (
                    <tr key={item.id}>
                      <td className="px-4 py-2 text-slate-600">{tanggal(item.paymentDate)}</td>
                      <td className="px-4 py-2 font-mono text-xs font-semibold text-slate-700">{item.paymentNumber}</td>
                      <td className="px-4 py-2 text-slate-600">{item.paymentKind === "Cash" ? "Kas" : "Bank"} · {item.paymentStatus === "Posted" ? "Terposting" : item.paymentStatus}</td>
                      <td className="px-4 py-2 text-right text-slate-600">{rupiah(item.paymentAmount)}</td>
                      <td className="px-4 py-2 text-right font-semibold text-slate-900">{rupiah(item.amount)}</td>
                      <td className="px-4 py-2 text-slate-600">{item.createdByName ?? "—"}</td>
                      {canWrite && (
                        <td className="px-4 py-2">
                          <button disabled={busy} onClick={() => void releaseAllocation(item)} className="font-semibold text-rose-700 disabled:opacity-50">Lepas</button>
                        </td>
                      )}
                    </tr>
                  ))}
                  {detail.payments.length === 0 && (
                    <tr><td colSpan={canWrite ? 7 : 6} className="px-4 py-6 text-center text-sm text-slate-500">Belum ada pembayaran dialokasikan.</td></tr>
                  )}
                </tbody>
              </table>
            </div>
          </div>
        </article>
      )}

      <div className="flex flex-wrap gap-3 p-5 pb-0">
        <label className="grid gap-1 text-xs text-slate-500">
          Cari
          <input value={search} onChange={event => { setSearch(event.target.value); setPage(1); }} placeholder="Nomor / keterangan / referensi" className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
        </label>
        <label className="grid gap-1 text-xs text-slate-500">
          Pelanggan
          <select value={customerId} onChange={event => { setCustomerId(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
            <option value="">Semua</option>
            {customers.map(item => <option key={item.id} value={item.id}>{item.code} — {item.name}</option>)}
          </select>
        </label>
        <label className="grid gap-1 text-xs text-slate-500">
          Status
          <select value={status} onChange={event => { setStatus(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
            <option value="">Semua</option>
            {SUBLEDGER_STATUSES.map(item => <option key={item} value={item}>{subledgerStatusLabel(item)}</option>)}
          </select>
        </label>
        <label className="grid gap-1 text-xs text-slate-500">
          Jatuh tempo
          <select value={overdue} onChange={event => { setOverdue(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
            <option value="">Semua</option>
            <option value="true">Terlambat</option>
            <option value="false">Belum terlambat</option>
          </select>
        </label>
        <label className="grid gap-1 text-xs text-slate-500">Dari<input type="date" value={startDate} onChange={event => { setStartDate(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" /></label>
        <label className="grid gap-1 text-xs text-slate-500">Sampai<input type="date" value={endDate} onChange={event => { setEndDate(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" /></label>
      </div>

      <div className="p-5">
        {loading ? (
          <p className="p-8 text-center text-sm text-slate-500">Memuat piutang…</p>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full min-w-[1040px] text-left text-sm">
              <thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                <tr>
                  <th className="px-4 py-3">Nomor</th>
                  <th className="px-4 py-3">Pelanggan</th>
                  <th className="px-4 py-3">Tanggal</th>
                  <th className="px-4 py-3">Jatuh tempo</th>
                  <th className="px-4 py-3 text-right">Awal</th>
                  <th className="px-4 py-3 text-right">Sisa</th>
                  <th className="px-4 py-3">Status</th>
                  <th className="px-4 py-3">Jurnal</th>
                  <th className="px-4 py-3">Tindakan</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100">
                {(list?.items ?? []).map(item => (
                  <tr key={item.id} className={detail && detail.id === item.id ? "bg-teal-50/40" : undefined}>
                    <td className="px-4 py-3 font-mono text-xs font-semibold text-slate-700">{item.receivableNumber}</td>
                    <td className="px-4 py-3 text-slate-700">{item.customerCode} · {item.customerName}</td>
                    <td className="px-4 py-3 text-slate-600">{tanggal(item.transactionDate)}</td>
                    <td className="px-4 py-3 text-slate-600">
                      {tanggal(item.dueDate)}
                      {item.isOverdue && <span className="ml-1.5 rounded-full bg-rose-50 px-1.5 py-0.5 text-[10px] font-semibold text-rose-700">terlambat</span>}
                    </td>
                    <td className="px-4 py-3 text-right text-slate-600">{rupiah(item.originalAmount)}</td>
                    <td className="px-4 py-3 text-right font-semibold text-slate-900">{rupiah(item.outstandingAmount)}</td>
                    <td className="px-4 py-3"><span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${subledgerStatusBadgeClass(item.status)}`}>{subledgerStatusLabel(item.status)}</span></td>
                    <td className="px-4 py-3">
                      {item.journalId ? (
                        <Link href={`/accounting/general-journal/${item.journalId}`} className="font-mono text-xs font-semibold text-teal-800 hover:underline">{item.journalNumber}</Link>
                      ) : <span className="text-slate-400">—</span>}
                    </td>
                    <td className="px-4 py-3">
                      <button disabled={busy} onClick={() => void openDetail(item.id)} className="font-semibold text-teal-800 disabled:opacity-50">Detail</button>
                    </td>
                  </tr>
                ))}
                {list && list.items.length === 0 && (
                  <tr><td colSpan={9} className="px-4 py-10 text-center text-slate-500">Tidak ada piutang pada filter ini.</td></tr>
                )}
              </tbody>
            </table>
          </div>
        )}

        <div className="mt-4 flex items-center justify-between text-sm text-slate-600">
          <span>{list?.total ?? 0} transaksi · halaman {page} dari {totalPages}</span>
          <div className="flex gap-2">
            <button disabled={busy || page <= 1} onClick={() => setPage(page - 1)} className="rounded-lg border border-slate-300 px-3 py-1.5 font-semibold disabled:opacity-40">Sebelumnya</button>
            <button disabled={busy || page >= totalPages} onClick={() => setPage(page + 1)} className="rounded-lg border border-slate-300 px-3 py-1.5 font-semibold disabled:opacity-40">Berikutnya</button>
          </div>
        </div>
      </div>
    </section>
  );
}
