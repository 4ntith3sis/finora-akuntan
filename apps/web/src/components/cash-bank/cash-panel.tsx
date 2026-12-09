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
  type CashAccount,
  type CashHistoryKind,
  type CashMovement,
  type CashTransactionDetail,
  cashKindLabel,
  todayIso,
} from "./cash-bank-types";

type AccountPage = Paged<CashAccount> & { startDate: string; endDate: string };
type TxForm = "receipt" | "payment";

const KINDS: CashHistoryKind[] = ["Receipt", "Payment", "TransferIn", "TransferOut"];
const STATUSES = ["Draft", "Posted", "Reversed"] as const;

const message = (cause: unknown, fallback: string): string => (cause instanceof Error ? cause.message : fallback);

/** Panel Kas (§5): saldo rekening kas berbasis jurnal, riwayat (termasuk transfer), penerimaan/pengeluaran, posting & reversal. */
export function CashPanel({ user }: { user: SessionUser }) {
  const canWrite = user.roles.includes("Administrator") || user.roles.includes("Accountant");
  const canManage = user.roles.includes("Administrator");

  // ---------- Registry & saldo ----------
  const [accounts, setAccounts] = useState<AccountPage | null>(null);
  const [accLoading, setAccLoading] = useState(true);
  const [accSearch, setAccSearch] = useState("");
  const [accActive, setAccActive] = useState("");
  const [accStart, setAccStart] = useState("");
  const [accEnd, setAccEnd] = useState("");
  const [accForm, setAccForm] = useState<null | "create" | CashAccount>(null);
  const accReqRef = useRef(0);

  // ---------- Daftar akun COA (lawan transaksi) ----------
  const [coaLeafs, setCoaLeafs] = useState<AccountOption[]>([]);

  // ---------- Riwayat ----------
  const [history, setHistory] = useState<Paged<CashMovement> | null>(null);
  const [histLoading, setHistLoading] = useState(true);
  const [search, setSearch] = useState("");
  const [kind, setKind] = useState("");
  const [status, setStatus] = useState("");
  const [cashAccountId, setCashAccountId] = useState("");
  const [startDate, setStartDate] = useState("");
  const [endDate, setEndDate] = useState("");
  const [page, setPage] = useState(1);
  const histReqRef = useRef(0);

  const [txForm, setTxForm] = useState<null | TxForm>(null);
  const [detail, setDetail] = useState<CashTransactionDetail | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const loadAccounts = useCallback(async () => {
    const requestId = ++accReqRef.current;
    const params = new URLSearchParams({ page: "1", pageSize: "50" });
    if (accSearch) params.set("search", accSearch);
    if (accActive) params.set("active", accActive);
    if (accStart) params.set("startDate", accStart);
    if (accEnd) params.set("endDate", accEnd);
    try {
      const data = await adminApi<AccountPage>(`cash/accounts?${params.toString()}`);
      if (requestId === accReqRef.current) { setAccounts(data); setAccLoading(false); }
    } catch (cause) {
      if (requestId === accReqRef.current) { setAccLoading(false); setError(message(cause, "Gagal memuat rekening kas.")); }
    }
  }, [accSearch, accActive, accStart, accEnd]);

  const loadHistory = useCallback(async () => {
    const requestId = ++histReqRef.current;
    const params = new URLSearchParams({ page: String(page), pageSize: "20" });
    if (search) params.set("search", search);
    if (kind) params.set("kind", kind);
    if (status) params.set("status", status);
    if (cashAccountId) params.set("cashAccountId", cashAccountId);
    if (startDate) params.set("startDate", startDate);
    if (endDate) params.set("endDate", endDate);
    try {
      const data = await adminApi<Paged<CashMovement>>(`cash/transactions?${params.toString()}`);
      if (requestId === histReqRef.current) { setHistory(data); setHistLoading(false); }
    } catch (cause) {
      if (requestId === histReqRef.current) { setHistLoading(false); setError(message(cause, "Gagal memuat riwayat kas.")); }
    }
  }, [search, kind, status, cashAccountId, startDate, endDate, page]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void loadAccounts(); }, 0);
    return () => window.clearTimeout(timer);
  }, [loadAccounts]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void loadHistory(); }, 0);
    return () => window.clearTimeout(timer);
  }, [loadHistory]);

  useEffect(() => {
    let active = true;
    void adminApi<Paged<AccountOption>>("accounts?page=1&pageSize=100")
      .then(data => { if (active) setCoaLeafs(data.items.filter(item => !item.isHeader && item.isActive)); })
      .catch(cause => { if (active) setError(message(cause, "Gagal memuat daftar akun.")); });
    return () => { active = false; };
  }, []);

  // ---------- Aksi transaksi ----------

  async function submitTx(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!txForm) return;
    setBusy(true); setError(""); setNotice("");
    const form = new FormData(event.currentTarget);
    const body = {
      transactionDate: String(form.get("transactionDate")),
      cashAccountId: String(form.get("cashAccountId")),
      counterpartAccountId: String(form.get("counterpartAccountId")),
      description: String(form.get("description")),
      referenceNumber: String(form.get("referenceNumber") ?? "").trim() || null,
      amount: Number(form.get("amount")),
    };
    try {
      const dto = await adminApi<CashTransactionDetail>(
        txForm === "receipt" ? "cash/receipts" : "cash/payments",
        { method: "POST", body },
      );
      setNotice(`Transaksi ${dto.transactionNumber} dibuat sebagai Draft.`);
      setTxForm(null);
      setDetail(dto);
      await loadHistory();
      await loadAccounts();
    } catch (cause) {
      setError(message(cause, "Transaksi kas gagal dibuat."));
    } finally {
      setBusy(false);
    }
  }

  async function openDetail(id: string) {
    setBusy(true); setError("");
    try {
      setDetail(await adminApi<CashTransactionDetail>(`cash/transactions/${id}`));
    } catch (cause) {
      setError(message(cause, "Detail transaksi gagal dimuat."));
    } finally {
      setBusy(false);
    }
  }

  async function postTx(id: string) {
    setBusy(true); setError(""); setNotice("");
    try {
      const dto = await adminApi<CashTransactionDetail>(`cash/transactions/${id}/post`, { method: "POST" });
      setNotice(`Transaksi ${dto.transactionNumber} diposting ke jurnal.`);
      setDetail(dto);
      await loadHistory();
      await loadAccounts();
    } catch (cause) {
      setError(message(cause, "Transaksi gagal diposting."));
    } finally {
      setBusy(false);
    }
  }

  async function reverseTx(tx: CashTransactionDetail) {
    if (!window.confirm(`Balikkan transaksi ${tx.transactionNumber}? Jurnal koreksi (reversal) dibuat otomatis dan transaksi tidak dapat diubah lagi.`)) return;
    setBusy(true); setError(""); setNotice("");
    try {
      const dto = await adminApi<CashTransactionDetail>(`cash/transactions/${tx.id}/reverse`, { method: "POST", body: {} });
      setNotice(`Transaksi ${dto.transactionNumber} di-reverse. Jurnal reversal: ${dto.reversalJournalNumber ?? "-"}.`);
      setDetail(dto);
      await loadHistory();
      await loadAccounts();
    } catch (cause) {
      setError(message(cause, "Transaksi gagal di-reverse."));
    } finally {
      setBusy(false);
    }
  }

  async function deleteTx(tx: CashTransactionDetail) {
    if (!window.confirm(`Hapus transaksi ${tx.transactionNumber}? Hanya transaksi Draft yang dapat dihapus.`)) return;
    setBusy(true); setError(""); setNotice("");
    try {
      const msg = await adminApiMessage(`cash/transactions/${tx.id}`, { method: "DELETE" });
      setNotice(msg);
      setDetail(null);
      await loadHistory();
      await loadAccounts();
    } catch (cause) {
      setError(message(cause, "Transaksi gagal dihapus."));
    } finally {
      setBusy(false);
    }
  }

  // ---------- Aksi registry (Administrator) ----------

  async function submitAccount(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true); setError(""); setNotice("");
    const form = new FormData(event.currentTarget);
    const editing = accForm && accForm !== "create" ? accForm : null;
    const body = {
      accountId: String(form.get("accountId")),
      description: String(form.get("description") ?? "").trim() || null,
      isActive: form.get("isActive") === "on",
    };
    try {
      const msg = await adminApiMessage(editing ? `cash/accounts/${editing.id}` : "cash/accounts", { method: editing ? "PUT" : "POST", body });
      setNotice(msg);
      setAccForm(null);
      await loadAccounts();
    } catch (cause) {
      setError(message(cause, "Rekening kas gagal disimpan."));
    } finally {
      setBusy(false);
    }
  }

  async function toggleAccount(account: CashAccount) {
    setBusy(true); setError(""); setNotice("");
    try {
      await adminApi(`cash/accounts/${account.id}/status`, { method: "PATCH", body: { isActive: !account.isActive } });
      setNotice(`Status ${account.accountCode} diperbarui.`);
      await loadAccounts();
    } catch (cause) {
      setError(message(cause, "Status gagal diperbarui."));
    } finally {
      setBusy(false);
    }
  }

  const totalPages = Math.max(1, Math.ceil((history?.total ?? 0) / 20));
  const editingAccount = accForm && accForm !== "create" ? accForm : null;

  return (
    <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
      <div className="flex flex-col gap-4 border-b border-slate-200 p-5 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h1 className="text-xl font-bold text-[#102a43]">Kas</h1>
          <p className="mt-1 text-sm text-slate-500">Saldo rekening kas, riwayat transaksi, penerimaan & pengeluaran kas.</p>
        </div>
        {canWrite && (
          <div className="flex gap-2">
            <button onClick={() => { setTxForm(txForm === "receipt" ? null : "receipt"); setError(""); }} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white">Penerimaan kas</button>
            <button onClick={() => { setTxForm(txForm === "payment" ? null : "payment"); setError(""); }} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Pengeluaran kas</button>
          </div>
        )}
      </div>

      {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}
      {notice && <p role="status" className="m-5 rounded-lg bg-emerald-50 p-3 text-sm text-emerald-800">{notice}</p>}

      {txForm && (
        <form onSubmit={submitTx} className="grid gap-3 border-b border-slate-200 bg-slate-50 p-5 sm:grid-cols-2 lg:grid-cols-3">
          <label className="grid gap-1 text-sm">Tanggal<input type="date" name="transactionDate" required defaultValue={todayIso()} className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <label className="grid gap-1 text-sm">Rekening kas<select name="cashAccountId" required className="rounded-lg border border-slate-300 px-3 py-2"><option value="">— pilih —</option>{(accounts?.items ?? []).filter(item => item.isActive).map(item => <option key={item.id} value={item.id}>{item.accountCode} — {item.accountName}</option>)}</select></label>
          <label className="grid gap-1 text-sm">Akun lawan (COA)<select name="counterpartAccountId" required className="rounded-lg border border-slate-300 px-3 py-2"><option value="">— pilih —</option>{coaLeafs.map(item => <option key={item.id} value={item.id}>{item.accountCode} — {item.accountName}</option>)}</select></label>
          <label className="grid gap-1 text-sm sm:col-span-2">Keterangan<input name="description" required maxLength={500} placeholder="Contoh: Penjualan tunai hari ini" className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <label className="grid gap-1 text-sm">Nomor referensi<input name="referenceNumber" maxLength={100} placeholder="Opsional" className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <label className="grid gap-1 text-sm">Nominal (Rp)<input name="amount" type="number" required min="0.01" step="0.01" placeholder="0" className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <div className="flex items-end gap-2">
            <button disabled={busy} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy ? "Menyimpan…" : "Simpan transaksi"}</button>
            <button type="button" onClick={() => setTxForm(null)} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Batal</button>
          </div>
        </form>
      )}

      {/* ---------- Registry & saldo ---------- */}
      <div className="border-b border-slate-200 p-5">
        <div className="flex flex-wrap items-end justify-between gap-3">
          <div>
            <h2 className="font-semibold text-[#102a43]">Saldo rekening kas</h2>
            <p className="text-sm text-slate-500">
              {accounts ? `Saldo berbasis jurnal Posted per ${tanggal(accounts.startDate)} – ${tanggal(accounts.endDate)}.` : "Memuat saldo…"}
            </p>
          </div>
          {canManage && (
            <button onClick={() => { setAccForm(accForm ? null : "create"); setError(""); }} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">
              {accForm ? "Tutup form" : "Tambah rekening kas"}
            </button>
          )}
        </div>

        <div className="mt-4 flex flex-wrap gap-3">
          <label className="grid gap-1 text-xs text-slate-500">Cari<input value={accSearch} onChange={event => setAccSearch(event.target.value)} placeholder="Kode / nama / deskripsi" className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" /></label>
          <label className="grid gap-1 text-xs text-slate-500">Status<select value={accActive} onChange={event => setAccActive(event.target.value)} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900"><option value="">Semua</option><option value="true">Aktif</option><option value="false">Nonaktif</option></select></label>
          <label className="grid gap-1 text-xs text-slate-500">Saldo dari<input type="date" value={accStart} onChange={event => setAccStart(event.target.value)} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" /></label>
          <label className="grid gap-1 text-xs text-slate-500">Saldo sampai<input type="date" value={accEnd} onChange={event => setAccEnd(event.target.value)} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" /></label>
        </div>

        {accForm && (
          <form onSubmit={submitAccount} className="mt-4 grid gap-3 rounded-xl border border-slate-200 bg-slate-50 p-4 sm:grid-cols-2 lg:grid-cols-4">
            <label className="grid gap-1 text-sm">Rekening COA<select name="accountId" required defaultValue={editingAccount?.accountId ?? ""} className="rounded-lg border border-slate-300 px-3 py-2"><option value="">— pilih —</option>{coaLeafs.map(item => <option key={item.id} value={item.id}>{item.accountCode} — {item.accountName}</option>)}</select></label>
            <label className="grid gap-1 text-sm sm:col-span-2">Deskripsi<input name="description" maxLength={500} defaultValue={editingAccount?.description ?? ""} placeholder="Opsional" className="rounded-lg border border-slate-300 px-3 py-2" /></label>
            <label className="flex items-center gap-2 text-sm"><input type="checkbox" name="isActive" defaultChecked={editingAccount ? editingAccount.isActive : true} />Rekening aktif</label>
            <div className="flex gap-2 sm:col-span-2 lg:col-span-4">
              <button disabled={busy} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{editingAccount ? "Simpan perubahan" : "Tambah rekening"}</button>
              <button type="button" onClick={() => setAccForm(null)} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Batal</button>
            </div>
          </form>
        )}

        <div className="mt-4 overflow-x-auto">
          {accLoading ? (
            <p className="p-8 text-center text-sm text-slate-500">Memuat rekening kas…</p>
          ) : (
            <table className="w-full min-w-[760px] text-left text-sm">
              <thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                <tr>
                  <th className="px-4 py-3">Rekening</th>
                  <th className="px-4 py-3 text-right">Saldo awal</th>
                  <th className="px-4 py-3 text-right">Debet</th>
                  <th className="px-4 py-3 text-right">Kredit</th>
                  <th className="px-4 py-3 text-right">Saldo akhir</th>
                  <th className="px-4 py-3">Status</th>
                  {canManage && <th className="px-4 py-3">Tindakan</th>}
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100">
                {(accounts?.items ?? []).map(account => (
                  <tr key={account.id}>
                    <td className="px-4 py-3">
                      <span className="font-mono text-xs text-slate-500">{account.accountCode}</span>
                      <p className="font-semibold text-slate-900">{account.accountName}</p>
                      {account.description && <p className="text-xs text-slate-500">{account.description}</p>}
                    </td>
                    <td className="px-4 py-3 text-right text-slate-600">{rupiah(account.balance.openingBalance)}</td>
                    <td className="px-4 py-3 text-right text-slate-600">{rupiah(account.balance.totalDebit)}</td>
                    <td className="px-4 py-3 text-right text-slate-600">{rupiah(account.balance.totalCredit)}</td>
                    <td className="px-4 py-3 text-right font-semibold text-slate-900">{rupiah(account.balance.closingBalance)}</td>
                    <td className="px-4 py-3"><span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${account.isActive ? "bg-emerald-50 text-emerald-800" : "bg-slate-100 text-slate-600"}`}>{account.isActive ? "Aktif" : "Nonaktif"}</span></td>
                    {canManage && (
                      <td className="px-4 py-3">
                        <div className="flex gap-2">
                          <button disabled={busy} onClick={() => { setAccForm(account); setError(""); }} className="font-semibold text-teal-800 disabled:opacity-50">Ubah</button>
                          <button disabled={busy} onClick={() => void toggleAccount(account)} className="font-semibold text-slate-600 disabled:opacity-50">{account.isActive ? "Nonaktifkan" : "Aktifkan"}</button>
                        </div>
                      </td>
                    )}
                  </tr>
                ))}
                {accounts && accounts.items.length === 0 && (
                  <tr><td colSpan={canManage ? 7 : 6} className="px-4 py-8 text-center text-slate-500">Belum ada rekening kas. Administrator dapat menambahkannya.</td></tr>
                )}
              </tbody>
            </table>
          )}
        </div>
        {accounts && <p className="mt-3 text-xs text-slate-500">{accounts.total} rekening · maksimal 50 ditampilkan</p>}
      </div>

      {/* ---------- Riwayat ---------- */}
      <div className="p-5">
        <h2 className="font-semibold text-[#102a43]">Riwayat transaksi kas</h2>
        <p className="text-sm text-slate-500">Termasuk transfer kas ↔ bank agar pergerakan saldo dapat dijelaskan.</p>

        <div className="mt-4 flex flex-wrap gap-3">
          <label className="grid gap-1 text-xs text-slate-500">Cari<input value={search} onChange={event => { setSearch(event.target.value); setPage(1); }} placeholder="Nomor / keterangan / referensi" className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" /></label>
          <label className="grid gap-1 text-xs text-slate-500">Jenis<select aria-label="Jenis riwayat" value={kind} onChange={event => { setKind(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900"><option value="">Semua</option>{KINDS.map(item => <option key={item} value={item}>{cashKindLabel(item)}</option>)}</select></label>
          <label className="grid gap-1 text-xs text-slate-500">Status<select aria-label="Status riwayat" value={status} onChange={event => { setStatus(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900"><option value="">Semua</option>{STATUSES.map(item => <option key={item} value={item}>{statusLabel(item)}</option>)}</select></label>
          <label className="grid gap-1 text-xs text-slate-500">Rekening<select value={cashAccountId} onChange={event => { setCashAccountId(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900"><option value="">Semua</option>{(accounts?.items ?? []).map(item => <option key={item.id} value={item.id}>{item.accountCode} — {item.accountName}</option>)}</select></label>
          <label className="grid gap-1 text-xs text-slate-500">Dari<input type="date" value={startDate} onChange={event => { setStartDate(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" /></label>
          <label className="grid gap-1 text-xs text-slate-500">Sampai<input type="date" value={endDate} onChange={event => { setEndDate(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" /></label>
        </div>

        {detail && (
          <article className="mt-4 rounded-xl border border-teal-200 bg-teal-50/50 p-5">
            <div className="flex flex-wrap items-center justify-between gap-3">
              <div className="flex items-center gap-3">
                <h3 className="font-mono text-sm font-bold text-teal-900">{detail.transactionNumber}</h3>
                <span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${statusBadgeClass(detail.status)}`}>{statusLabel(detail.status)}</span>
              </div>
              <button onClick={() => setDetail(null)} className="text-sm font-semibold text-slate-600">Tutup</button>
            </div>
            <dl className="mt-3 grid gap-x-6 gap-y-2 text-sm sm:grid-cols-2 lg:grid-cols-3">
              <div><dt className="text-xs text-slate-500">Tanggal</dt><dd className="text-slate-900">{tanggal(detail.transactionDate)}</dd></div>
              <div><dt className="text-xs text-slate-500">Jenis</dt><dd className="text-slate-900">{detail.type === "Receipt" ? "Penerimaan kas" : "Pengeluaran kas"}</dd></div>
              <div><dt className="text-xs text-slate-500">Rekening kas</dt><dd className="text-slate-900">{detail.cashAccountCode} — {detail.cashAccountName}</dd></div>
              <div><dt className="text-xs text-slate-500">Akun lawan</dt><dd className="text-slate-900">{detail.counterpartCode} — {detail.counterpartName}</dd></div>
              <div><dt className="text-xs text-slate-500">Nominal</dt><dd className="font-semibold text-slate-900">{rupiah(detail.amount)}</dd></div>
              <div><dt className="text-xs text-slate-500">Referensi</dt><dd className="text-slate-900">{detail.referenceNumber ?? "—"}</dd></div>
              <div className="sm:col-span-2"><dt className="text-xs text-slate-500">Keterangan</dt><dd className="text-slate-900">{detail.description}</dd></div>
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

        <div className="mt-4 overflow-x-auto">
          {histLoading ? (
            <p className="p-8 text-center text-sm text-slate-500">Memuat riwayat…</p>
          ) : (
            <table className="w-full min-w-[900px] text-left text-sm">
              <thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                <tr>
                  <th className="px-4 py-3">Nomor</th>
                  <th className="px-4 py-3">Tanggal</th>
                  <th className="px-4 py-3">Jenis</th>
                  <th className="px-4 py-3">Keterangan</th>
                  <th className="px-4 py-3">Lawan</th>
                  <th className="px-4 py-3 text-right">Nominal</th>
                  <th className="px-4 py-3">Status</th>
                  <th className="px-4 py-3">Jurnal</th>
                  <th className="px-4 py-3">Tindakan</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100">
                {(history?.items ?? []).map(item => {
                  const outflow = item.kind === "Payment" || item.kind === "TransferOut";
                  const isTransfer = item.kind === "TransferIn" || item.kind === "TransferOut";
                  return (
                    <tr key={item.id} className={detail && detail.id === item.id ? "bg-teal-50/40" : undefined}>
                      <td className="px-4 py-3 font-mono text-xs font-semibold text-slate-700">{item.transactionNumber}</td>
                      <td className="px-4 py-3 text-slate-600">{tanggal(item.transactionDate)}</td>
                      <td className="px-4 py-3 text-slate-700">{cashKindLabel(item.kind)}</td>
                      <td className="px-4 py-3 text-slate-700">{item.description}</td>
                      <td className="px-4 py-3 text-slate-600">{item.counterpartLabel}</td>
                      <td className={`px-4 py-3 text-right font-semibold ${outflow ? "text-rose-700" : "text-slate-900"}`}>{rupiah(outflow ? -item.amount : item.amount)}</td>
                      <td className="px-4 py-3"><span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${statusBadgeClass(item.status)}`}>{statusLabel(item.status)}</span></td>
                      <td className="px-4 py-3">
                        {item.journalId ? (
                          <Link href={`/accounting/general-journal/${item.journalId}`} className="font-mono text-xs font-semibold text-teal-800 hover:underline">{item.journalNumber}</Link>
                        ) : <span className="text-slate-400">—</span>}
                      </td>
                      <td className="px-4 py-3">
                        {isTransfer ? (
                          <Link href="/bank/transactions" className="font-semibold text-teal-800 hover:underline">Buka di Bank</Link>
                        ) : (
                          <button disabled={busy} onClick={() => void openDetail(item.id)} className="font-semibold text-teal-800 disabled:opacity-50">Detail</button>
                        )}
                      </td>
                    </tr>
                  );
                })}
                {history && history.items.length === 0 && (
                  <tr><td colSpan={9} className="px-4 py-10 text-center text-slate-500">Tidak ada transaksi kas pada filter ini.</td></tr>
                )}
              </tbody>
            </table>
          )}
        </div>

        <div className="mt-4 flex items-center justify-between text-sm text-slate-600">
          <span>{history?.total ?? 0} transaksi · halaman {page} dari {totalPages}</span>
          <div className="flex gap-2">
            <button disabled={busy || page <= 1} onClick={() => setPage(page - 1)} className="rounded-lg border border-slate-300 px-3 py-1.5 font-semibold disabled:opacity-40">Sebelumnya</button>
            <button disabled={busy || page >= totalPages} onClick={() => setPage(page + 1)} className="rounded-lg border border-slate-300 px-3 py-1.5 font-semibold disabled:opacity-40">Berikutnya</button>
          </div>
        </div>
      </div>
    </section>
  );
}
