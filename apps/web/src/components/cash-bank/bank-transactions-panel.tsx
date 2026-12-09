"use client";

import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import Link from "next/link";
import { adminApi, adminApiMessage, type SessionUser } from "@/lib/api/auth";
import {
  type AccountOption,
  type Paged,
  rupiah,
  statusBadgeClass,
  statusLabel,
  tanggal,
} from "@/components/journal/journal-types";
import {
  type BankAccount,
  type BankTransactionDetail,
  type BankTransactionListItem,
  type BankTransferType,
  bankTypeLabel,
  todayIso,
} from "./cash-bank-types";
import { BankNav } from "./bank-nav";

type TxForm = "receipt" | "payment" | "transfer";

const TYPES = ["Receipt", "Payment", "Transfer"] as const;
const TRANSFER_TYPES: BankTransferType[] = ["CashToBank", "BankToCash", "BankToBank"];
const STATUSES = ["Draft", "Posted", "Reversed"] as const;

const message = (cause: unknown, fallback: string): string => (cause instanceof Error ? cause.message : fallback);

/** Transaksi bank (§7): penerimaan/pengeluaran + transfer 3 jenis, posting & reversal. */
export function BankTransactionsPanel({ user }: { user: SessionUser }) {
  const canWrite = user.roles.includes("Administrator") || user.roles.includes("Accountant");

  // ---------- Pilihan rekening ----------
  const [bankAccounts, setBankAccounts] = useState<BankAccount[]>([]);
  const [cashAccounts, setCashAccounts] = useState<{ id: string; accountCode: string; accountName: string; isActive: boolean }[]>([]);
  const [coaLeafs, setCoaLeafs] = useState<AccountOption[]>([]);

  // ---------- Daftar transaksi ----------
  const [list, setList] = useState<Paged<BankTransactionListItem> | null>(null);
  const [loading, setLoading] = useState(true);
  const [search, setSearch] = useState("");
  const [type, setType] = useState("");
  const [transferType, setTransferType] = useState("");
  const [status, setStatus] = useState("");
  const [bankAccountId, setBankAccountId] = useState("");
  const [startDate, setStartDate] = useState("");
  const [endDate, setEndDate] = useState("");
  const [page, setPage] = useState(1);
  const reqRef = useRef(0);

  const [txForm, setTxForm] = useState<null | TxForm>(null);
  const [formTransferType, setFormTransferType] = useState<BankTransferType>("CashToBank");
  const [detail, setDetail] = useState<BankTransactionDetail | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const load = useCallback(async () => {
    const requestId = ++reqRef.current;
    const params = new URLSearchParams({ page: String(page), pageSize: "20" });
    if (search) params.set("search", search);
    if (type) params.set("type", type);
    if (transferType) params.set("transferType", transferType);
    if (status) params.set("status", status);
    if (bankAccountId) params.set("bankAccountId", bankAccountId);
    if (startDate) params.set("startDate", startDate);
    if (endDate) params.set("endDate", endDate);
    try {
      const data = await adminApi<Paged<BankTransactionListItem>>(`bank/transactions?${params.toString()}`);
      if (requestId === reqRef.current) { setList(data); setLoading(false); }
    } catch (cause) {
      if (requestId === reqRef.current) { setLoading(false); setError(message(cause, "Gagal memuat transaksi bank.")); }
    }
  }, [search, type, transferType, status, bankAccountId, startDate, endDate, page]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  useEffect(() => {
    let isMounted = true;
    const loadOptions = async () => {
      try {
        const [banks, cash, coa] = await Promise.all([
          adminApi<Paged<BankAccount>>("bank/accounts?page=1&pageSize=50"),
          adminApi<Paged<{ id: string; accountCode: string; accountName: string; isActive: boolean }>>("cash/accounts?page=1&pageSize=50"),
          adminApi<Paged<AccountOption>>("accounts?page=1&pageSize=100"),
        ]);
        if (!isMounted) return;
        setBankAccounts(banks.items);
        setCashAccounts(cash.items);
        setCoaLeafs(coa.items.filter(item => !item.isHeader && item.isActive));
      } catch (cause) {
        if (isMounted) setError(message(cause, "Gagal memuat pilihan rekening."));
      }
    };
    void loadOptions();
    return () => { isMounted = false; };
  }, []);

  // ---------- Aksi ----------

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!txForm) return;
    setBusy(true); setError(""); setNotice("");
    const form = new FormData(event.currentTarget);
    const description = String(form.get("description"));
    const referenceNumber = String(form.get("referenceNumber") ?? "").trim() || null;
    const amount = Number(form.get("amount"));
    const transactionDate = String(form.get("transactionDate"));
    try {
      let dto: BankTransactionDetail;
      if (txForm === "transfer") {
        const source = String(form.get("source") ?? "");
        const destination = String(form.get("destination") ?? "");
        if (source && source === destination) {
          setError("Rekening sumber dan tujuan tidak boleh sama.");
          setBusy(false);
          return;
        }
        const body = {
          transferType: formTransferType,
          sourceCashAccountId: formTransferType === "CashToBank" ? source || null : null,
          sourceBankAccountId: formTransferType === "CashToBank" ? null : source || null,
          destinationCashAccountId: formTransferType === "BankToCash" ? destination || null : null,
          destinationBankAccountId: formTransferType === "BankToCash" ? null : destination || null,
          transactionDate,
          description,
          referenceNumber,
          amount,
        };
        dto = await adminApi<BankTransactionDetail>("bank/transfers", { method: "POST", body });
      } else {
        const body = {
          transactionDate,
          bankAccountId: String(form.get("bankAccountId")),
          counterpartAccountId: String(form.get("counterpartAccountId") ?? "") || null,
          description,
          referenceNumber,
          amount,
        };
        dto = await adminApi<BankTransactionDetail>(txForm === "receipt" ? "bank/receipts" : "bank/payments", { method: "POST", body });
      }
      setNotice(`Transaksi ${dto.transactionNumber} dibuat sebagai Draft.`);
      setTxForm(null);
      setDetail(dto);
      await load();
    } catch (cause) {
      setError(message(cause, "Transaksi bank gagal dibuat."));
    } finally {
      setBusy(false);
    }
  }

  async function openDetail(id: string) {
    setBusy(true); setError("");
    try {
      setDetail(await adminApi<BankTransactionDetail>(`bank/transactions/${id}`));
    } catch (cause) {
      setError(message(cause, "Detail transaksi gagal dimuat."));
    } finally {
      setBusy(false);
    }
  }

  async function postTx(id: string) {
    setBusy(true); setError(""); setNotice("");
    try {
      const dto = await adminApi<BankTransactionDetail>(`bank/transactions/${id}/post`, { method: "POST" });
      setNotice(`Transaksi ${dto.transactionNumber} diposting ke jurnal.`);
      setDetail(dto);
      await load();
    } catch (cause) {
      setError(message(cause, "Transaksi gagal diposting."));
    } finally {
      setBusy(false);
    }
  }

  async function reverseTx(tx: BankTransactionDetail) {
    if (!window.confirm(`Batalkan transaksi ${tx.transactionNumber}? Jurnal koreksi (reversal) dibuat otomatis.`)) return;
    setBusy(true); setError(""); setNotice("");
    try {
      const dto = await adminApi<BankTransactionDetail>(`bank/transactions/${tx.id}/reverse`, { method: "POST", body: {} });
      setNotice(`Transaksi ${dto.transactionNumber} di-reverse. Jurnal reversal: ${dto.reversalJournalNumber ?? "-"}.`);
      setDetail(dto);
      await load();
    } catch (cause) {
      setError(message(cause, "Transaksi gagal di-reverse."));
    } finally {
      setBusy(false);
    }
  }

  async function deleteTx(tx: BankTransactionDetail) {
    if (!window.confirm(`Hapus transaksi ${tx.transactionNumber}? Hanya transaksi Draft yang dapat dihapus.`)) return;
    setBusy(true); setError(""); setNotice("");
    try {
      const msg = await adminApiMessage(`bank/transactions/${tx.id}`, { method: "DELETE" });
      setNotice(msg);
      setDetail(null);
      await load();
    } catch (cause) {
      setError(message(cause, "Transaksi gagal dihapus."));
    } finally {
      setBusy(false);
    }
  }

  const totalPages = Math.max(1, Math.ceil((list?.total ?? 0) / 20));
  const activeBanks = bankAccounts.filter(item => item.isActive);
  const activeCash = cashAccounts.filter(item => item.isActive);

  const signedAmount = (item: BankTransactionListItem): number => {
    if (item.type === "Payment") return -item.amount;
    if (item.type === "Receipt") return item.amount;
    return item.transferType === "CashToBank" ? item.amount : -item.amount;
  };

  return (
    <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
      <div className="flex flex-col gap-4 border-b border-slate-200 p-5 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h1 className="text-xl font-bold text-[#102a43]">Transaksi bank</h1>
          <p className="mt-1 text-sm text-slate-500">Penerimaan, pengeluaran, dan transfer internal bank ↔ kas.</p>
        </div>
        {canWrite && (
          <div className="flex flex-wrap gap-2">
            <button onClick={() => { setTxForm(txForm === "receipt" ? null : "receipt"); setError(""); }} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white">Penerimaan bank</button>
            <button onClick={() => { setTxForm(txForm === "payment" ? null : "payment"); setError(""); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm font-semibold text-slate-700">Pengeluaran bank</button>
            <button onClick={() => { setTxForm(txForm === "transfer" ? null : "transfer"); setError(""); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm font-semibold text-slate-700">Transfer</button>
          </div>
        )}
      </div>

      <BankNav />

      {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}
      {notice && <p role="status" className="m-5 rounded-lg bg-emerald-50 p-3 text-sm text-emerald-800">{notice}</p>}

      {txForm && (
        <form onSubmit={submit} className="grid gap-3 border-b border-slate-200 bg-slate-50 p-5 sm:grid-cols-2 lg:grid-cols-3">
          {txForm === "transfer" ? (
            <>
              <label className="grid gap-1 text-sm">Jenis transfer<select name="transferType" value={formTransferType} onChange={event => setFormTransferType(event.target.value as BankTransferType)} className="rounded-lg border border-slate-300 px-3 py-2">
                <option value="CashToBank">Kas → Bank</option>
                <option value="BankToCash">Bank → Kas</option>
                <option value="BankToBank">Bank → Bank</option>
              </select></label>
              <label className="grid gap-1 text-sm">
                Rekening sumber
                {formTransferType === "CashToBank" ? (
                  <select name="source" required className="rounded-lg border border-slate-300 px-3 py-2"><option value="">— pilih —</option>{activeCash.map(item => <option key={item.id} value={item.id}>Kas: {item.accountCode} — {item.accountName}</option>)}</select>
                ) : (
                  <select name="source" required className="rounded-lg border border-slate-300 px-3 py-2"><option value="">— pilih —</option>{activeBanks.map(item => <option key={item.id} value={item.id}>{item.bankName} {item.accountNumberMasked}</option>)}</select>
                )}
              </label>
              <label className="grid gap-1 text-sm">
                Rekening tujuan
                {formTransferType === "BankToCash" ? (
                  <select name="destination" required className="rounded-lg border border-slate-300 px-3 py-2"><option value="">— pilih —</option>{activeCash.map(item => <option key={item.id} value={item.id}>Kas: {item.accountCode} — {item.accountName}</option>)}</select>
                ) : (
                  <select name="destination" required className="rounded-lg border border-slate-300 px-3 py-2"><option value="">— pilih —</option>{activeBanks.map(item => <option key={item.id} value={item.id}>{item.bankName} {item.accountNumberMasked}</option>)}</select>
                )}
              </label>
            </>
          ) : (
            <>
              <label className="grid gap-1 text-sm">Rekening bank<select name="bankAccountId" required className="rounded-lg border border-slate-300 px-3 py-2"><option value="">— pilih —</option>{activeBanks.map(item => <option key={item.id} value={item.id}>{item.bankName} {item.accountNumberMasked}</option>)}</select></label>
              <label className="grid gap-1 text-sm">Akun lawan (COA)<select name="counterpartAccountId" className="rounded-lg border border-slate-300 px-3 py-2"><option value="">— tanpa lawan —</option>{coaLeafs.map(item => <option key={item.id} value={item.id}>{item.accountCode} — {item.accountName}</option>)}</select></label>
            </>
          )}
          <label className="grid gap-1 text-sm">Tanggal<input type="date" name="transactionDate" required defaultValue={todayIso()} className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <label className="grid gap-1 text-sm sm:col-span-2">Keterangan<input name="description" required maxLength={500} placeholder="Contoh: Pembayaran sewa gudang" className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <label className="grid gap-1 text-sm">Nomor referensi<input name="referenceNumber" maxLength={100} placeholder="Opsional" className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <label className="grid gap-1 text-sm">Nominal (Rp)<input name="amount" type="number" required min="0.01" step="0.01" placeholder="0" className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <div className="flex items-end gap-2">
            <button disabled={busy} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy ? "Menyimpan…" : "Simpan transaksi"}</button>
            <button type="button" onClick={() => setTxForm(null)} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Batal</button>
          </div>
        </form>
      )}

      {detail && (
        <article className="m-5 rounded-xl border border-teal-200 bg-teal-50/50 p-5">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="flex items-center gap-3">
              <h3 className="font-mono text-sm font-bold text-teal-900">{detail.transactionNumber}</h3>
              <span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${statusBadgeClass(detail.status)}`}>{statusLabel(detail.status)}</span>
            </div>
            <button onClick={() => setDetail(null)} className="text-sm font-semibold text-slate-600">Tutup</button>
          </div>
          <dl className="mt-3 grid gap-x-6 gap-y-2 text-sm sm:grid-cols-2 lg:grid-cols-3">
            <div><dt className="text-xs text-slate-500">Tanggal</dt><dd className="text-slate-900">{tanggal(detail.transactionDate)}</dd></div>
            <div><dt className="text-xs text-slate-500">Jenis</dt><dd className="text-slate-900">{bankTypeLabel(detail.type, detail.transferType)}</dd></div>
            <div><dt className="text-xs text-slate-500">Rekening bank</dt><dd className="text-slate-900">{detail.bankName} {detail.accountNumberMasked}</dd></div>
            {detail.type !== "Transfer" && detail.counterpartName && (
              <div><dt className="text-xs text-slate-500">Akun lawan</dt><dd className="text-slate-900">{detail.counterpartCode} — {detail.counterpartName}</dd></div>
            )}
            {detail.type === "Transfer" && (
              <div className="sm:col-span-2"><dt className="text-xs text-slate-500">Alur transfer</dt><dd className="text-slate-900">{detail.transferSourceName} → {detail.transferDestinationName}</dd></div>
            )}
            <div><dt className="text-xs text-slate-500">Nominal</dt><dd className="font-semibold text-slate-900">{rupiah(detail.amount)}</dd></div>
            <div><dt className="text-xs text-slate-500">Referensi</dt><dd className="text-slate-900">{detail.referenceNumber ?? "—"}</dd></div>
            <div className="sm:col-span-2 lg:col-span-3"><dt className="text-xs text-slate-500">Keterangan</dt><dd className="text-slate-900">{detail.description}</dd></div>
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
              <>
                <button disabled={busy} onClick={() => void postTx(detail.id)} className="rounded-lg bg-teal-800 px-3 py-1.5 text-sm font-semibold text-white disabled:opacity-50">Posting sekarang</button>
                <button disabled={busy} onClick={() => void deleteTx(detail)} className="rounded-lg border border-slate-300 px-3 py-1.5 text-sm font-semibold text-rose-700 disabled:opacity-50">Hapus</button>
              </>
            )}
            {canWrite && detail.status === "Posted" && (
              <button disabled={busy} onClick={() => void reverseTx(detail)} className="rounded-lg border border-amber-500 px-3 py-1.5 text-sm font-semibold text-amber-800 disabled:opacity-50">Batalkan (reversal)</button>
            )}
          </div>
        </article>
      )}

      <div className="flex flex-wrap gap-3 p-5 pb-0">
        <label className="grid gap-1 text-xs text-slate-500">Cari<input value={search} onChange={event => { setSearch(event.target.value); setPage(1); }} placeholder="Nomor / keterangan / bank" className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" /></label>
        <label className="grid gap-1 text-xs text-slate-500">Jenis<select value={type} onChange={event => { setType(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900"><option value="">Semua</option>{TYPES.map(item => <option key={item} value={item}>{item === "Receipt" ? "Penerimaan" : item === "Payment" ? "Pengeluaran" : "Transfer"}</option>)}</select></label>
        <label className="grid gap-1 text-xs text-slate-500">Transfer<select value={transferType} onChange={event => { setTransferType(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900"><option value="">Semua</option>{TRANSFER_TYPES.map(item => <option key={item} value={item}>{bankTypeLabel("Transfer", item)}</option>)}</select></label>
        <label className="grid gap-1 text-xs text-slate-500">Status<select value={status} onChange={event => { setStatus(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900"><option value="">Semua</option>{STATUSES.map(item => <option key={item} value={item}>{statusLabel(item)}</option>)}</select></label>
        <label className="grid gap-1 text-xs text-slate-500">Rekening bank<select value={bankAccountId} onChange={event => { setBankAccountId(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900"><option value="">Semua</option>{activeBanks.map(item => <option key={item.id} value={item.id}>{item.bankName} {item.accountNumberMasked}</option>)}</select></label>
        <label className="grid gap-1 text-xs text-slate-500">Dari<input type="date" value={startDate} onChange={event => { setStartDate(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" /></label>
        <label className="grid gap-1 text-xs text-slate-500">Sampai<input type="date" value={endDate} onChange={event => { setEndDate(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" /></label>
      </div>

      <div className="p-5">
        {loading ? (
          <p className="p-8 text-center text-sm text-slate-500">Memuat transaksi…</p>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full min-w-[980px] text-left text-sm">
              <thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                <tr>
                  <th className="px-4 py-3">Nomor</th>
                  <th className="px-4 py-3">Tanggal</th>
                  <th className="px-4 py-3">Jenis</th>
                  <th className="px-4 py-3">Bank</th>
                  <th className="px-4 py-3">Lawan</th>
                  <th className="px-4 py-3 text-right">Nominal</th>
                  <th className="px-4 py-3">Status</th>
                  <th className="px-4 py-3">Jurnal</th>
                  <th className="px-4 py-3">Tindakan</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100">
                {(list?.items ?? []).map(item => {
                  const value = signedAmount(item);
                  return (
                    <tr key={item.id} className={detail && detail.id === item.id ? "bg-teal-50/40" : undefined}>
                      <td className="px-4 py-3 font-mono text-xs font-semibold text-slate-700">{item.transactionNumber}</td>
                      <td className="px-4 py-3 text-slate-600">{tanggal(item.transactionDate)}</td>
                      <td className="px-4 py-3 text-slate-700">{bankTypeLabel(item.type, item.transferType)}</td>
                      <td className="px-4 py-3 text-slate-700">{item.bankName} <span className="font-mono text-xs text-slate-500">{item.accountNumberMasked}</span></td>
                      <td className="px-4 py-3 text-slate-600">{item.counterpartLabel}</td>
                      <td className={`px-4 py-3 text-right font-semibold ${value < 0 ? "text-rose-700" : "text-slate-900"}`}>{rupiah(value)}</td>
                      <td className="px-4 py-3"><span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${statusBadgeClass(item.status)}`}>{statusLabel(item.status)}</span></td>
                      <td className="px-4 py-3">
                        {item.journalId ? (
                          <Link href={`/accounting/general-journal/${item.journalId}`} className="font-mono text-xs font-semibold text-teal-800 hover:underline">{item.journalNumber}</Link>
                        ) : <span className="text-slate-400">—</span>}
                      </td>
                      <td className="px-4 py-3">
                        <button disabled={busy} onClick={() => void openDetail(item.id)} className="font-semibold text-teal-800 disabled:opacity-50">Detail</button>
                      </td>
                    </tr>
                  );
                })}
                {list && list.items.length === 0 && (
                  <tr><td colSpan={9} className="px-4 py-10 text-center text-slate-500">Tidak ada transaksi bank pada filter ini.</td></tr>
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
