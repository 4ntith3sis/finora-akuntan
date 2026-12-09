"use client";

import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import { adminApi, adminApiMessage, type SessionUser } from "@/lib/api/auth";
import { type AccountOption, type Paged, rupiah, tanggal } from "@/components/journal/journal-types";
import { type BankAccount } from "./cash-bank-types";
import { BankNav } from "./bank-nav";

type AccountPage = Paged<BankAccount> & { startDate: string; endDate: string };

const message = (cause: unknown, fallback: string): string => (cause instanceof Error ? cause.message : fallback);

/** Registry rekening bank (§6.1): COA terhubung, nomor selalu masked, mutasi = Administrator. */
export function BankAccountsPanel({ user }: { user: SessionUser }) {
  const canManage = user.roles.includes("Administrator");

  const [accounts, setAccounts] = useState<AccountPage | null>(null);
  const [loading, setLoading] = useState(true);
  const [search, setSearch] = useState("");
  const [active, setActive] = useState("");
  const [startDate, setStartDate] = useState("");
  const [endDate, setEndDate] = useState("");
  const [form, setForm] = useState<null | "create" | BankAccount>(null);
  const [coaLeafs, setCoaLeafs] = useState<AccountOption[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const reqRef = useRef(0);

  const load = useCallback(async () => {
    const requestId = ++reqRef.current;
    const params = new URLSearchParams({ page: "1", pageSize: "50" });
    if (search) params.set("search", search);
    if (active) params.set("active", active);
    if (startDate) params.set("startDate", startDate);
    if (endDate) params.set("endDate", endDate);
    try {
      const data = await adminApi<AccountPage>(`bank/accounts?${params.toString()}`);
      if (requestId === reqRef.current) { setAccounts(data); setLoading(false); }
    } catch (cause) {
      if (requestId === reqRef.current) { setLoading(false); setError(message(cause, "Gagal memuat rekening bank.")); }
    }
  }, [search, active, startDate, endDate]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  useEffect(() => {
    let isMounted = true;
    void adminApi<Paged<AccountOption>>("accounts?page=1&pageSize=100")
      .then(data => { if (isMounted) setCoaLeafs(data.items.filter(item => !item.isHeader && item.isActive)); })
      .catch(cause => { if (isMounted) setError(message(cause, "Gagal memuat daftar akun.")); });
    return () => { isMounted = false; };
  }, []);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true); setError(""); setNotice("");
    const data = new FormData(event.currentTarget);
    const editing = form && form !== "create" ? form : null;
    const number = String(data.get("accountNumber") ?? "").trim();
    const body = {
      bankName: String(data.get("bankName")),
      accountName: String(data.get("accountName")),
      accountNumber: number || null,
      accountId: String(data.get("accountId")),
      branchName: String(data.get("branchName") ?? "").trim() || null,
      description: String(data.get("description") ?? "").trim() || null,
      isActive: data.get("isActive") === "on",
    };
    try {
      const msg = await adminApiMessage(editing ? `bank/accounts/${editing.id}` : "bank/accounts", { method: editing ? "PUT" : "POST", body });
      setNotice(msg);
      setForm(null);
      await load();
    } catch (cause) {
      setError(message(cause, "Rekening bank gagal disimpan."));
    } finally {
      setBusy(false);
    }
  }

  async function toggle(account: BankAccount) {
    setBusy(true); setError(""); setNotice("");
    try {
      await adminApi(`bank/accounts/${account.id}/status`, { method: "PATCH", body: { isActive: !account.isActive } });
      setNotice(`Status rekening ${account.bankName} ${account.accountNumberMasked} diperbarui.`);
      await load();
    } catch (cause) {
      setError(message(cause, "Status gagal diperbarui."));
    } finally {
      setBusy(false);
    }
  }

  const editing = form && form !== "create" ? form : null;

  return (
    <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
      <div className="flex flex-wrap items-center justify-between gap-3 border-b border-slate-200 p-5">
        <div>
          <h1 className="text-xl font-bold text-[#102a43]">Rekening bank</h1>
          <p className="mt-1 text-sm text-slate-500">Daftar rekening bank perusahaan. Nomor rekening hanya ditampilkan dalam bentuk tersamar (****1234).</p>
        </div>
        {canManage && (
          <button onClick={() => { setForm(form ? null : "create"); setError(""); }} className="rounded-lg bg-[#102a43] px-4 py-2 text-sm font-semibold text-white">
            {form ? "Tutup form" : "Tambah rekening bank"}
          </button>
        )}
      </div>

      <BankNav />

      {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}
      {notice && <p role="status" className="m-5 rounded-lg bg-emerald-50 p-3 text-sm text-emerald-800">{notice}</p>}

      <div className="flex flex-wrap gap-3 p-5 pb-0">
        <label className="grid gap-1 text-xs text-slate-500">Cari<input value={search} onChange={event => setSearch(event.target.value)} placeholder="Bank / nama / cabang" className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" /></label>
        <label className="grid gap-1 text-xs text-slate-500">Status<select value={active} onChange={event => setActive(event.target.value)} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900"><option value="">Semua</option><option value="true">Aktif</option><option value="false">Nonaktif</option></select></label>
        <label className="grid gap-1 text-xs text-slate-500">Saldo dari<input type="date" value={startDate} onChange={event => setStartDate(event.target.value)} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" /></label>
        <label className="grid gap-1 text-xs text-slate-500">Saldo sampai<input type="date" value={endDate} onChange={event => setEndDate(event.target.value)} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" /></label>
      </div>

      {form && (
        <form onSubmit={submit} className="grid gap-3 border-b border-slate-200 bg-slate-50 p-5 sm:grid-cols-2 lg:grid-cols-3">
          <label className="grid gap-1 text-sm">Nama bank<input name="bankName" required maxLength={120} defaultValue={editing?.bankName ?? ""} placeholder="Contoh: BCA" className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <label className="grid gap-1 text-sm">Nama rekening<input name="accountName" required maxLength={120} defaultValue={editing?.accountName ?? ""} placeholder="Contoh: Operasional" className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <label className="grid gap-1 text-sm">
            Nomor rekening{editing ? " (kosongkan untuk tetap)" : ""}
            <input name="accountNumber" required={!editing} pattern="[0-9]{8,34}" inputMode="numeric" placeholder={editing ? `Saat ini ${editing.accountNumberMasked}` : "8–34 digit"} className="rounded-lg border border-slate-300 px-3 py-2" />
          </label>
          <label className="grid gap-1 text-sm">Rekening COA<select name="accountId" required defaultValue={editing?.accountId ?? ""} className="rounded-lg border border-slate-300 px-3 py-2"><option value="">— pilih —</option>{coaLeafs.map(item => <option key={item.id} value={item.id}>{item.accountCode} — {item.accountName}</option>)}</select></label>
          <label className="grid gap-1 text-sm">Cabang<input name="branchName" maxLength={120} defaultValue={editing?.branchName ?? ""} placeholder="Opsional" className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <label className="grid gap-1 text-sm">Deskripsi<input name="description" maxLength={500} defaultValue={editing?.description ?? ""} placeholder="Opsional" className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <label className="flex items-center gap-2 text-sm"><input type="checkbox" name="isActive" defaultChecked={editing ? editing.isActive : true} />Rekening aktif</label>
          <div className="flex gap-2">
            <button disabled={busy} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{editing ? "Simpan perubahan" : "Tambah rekening"}</button>
            <button type="button" onClick={() => setForm(null)} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Batal</button>
          </div>
        </form>
      )}

      <div className="p-5 pt-0">
        {loading ? (
          <p className="p-8 text-center text-sm text-slate-500">Memuat rekening bank…</p>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full min-w-[960px] text-left text-sm">
              <thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                <tr>
                  <th className="px-4 py-3">Bank / rekening</th>
                  <th className="px-4 py-3">Nomor</th>
                  <th className="px-4 py-3">Rekening COA</th>
                  <th className="px-4 py-3">Cabang</th>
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
                      <p className="font-semibold text-slate-900">{account.bankName}</p>
                      <p className="text-slate-600">{account.accountName}</p>
                      {account.description && <p className="text-xs text-slate-500">{account.description}</p>}
                    </td>
                    <td className="px-4 py-3 font-mono text-xs text-slate-700">{account.accountNumberMasked}</td>
                    <td className="px-4 py-3"><span className="font-mono text-xs text-slate-500">{account.accountCode}</span><p className="text-slate-700">{account.coaAccountName}</p></td>
                    <td className="px-4 py-3 text-slate-600">{account.branchName ?? "—"}</td>
                    <td className="px-4 py-3 text-right text-slate-600">{rupiah(account.balance.openingBalance)}</td>
                    <td className="px-4 py-3 text-right text-slate-600">{rupiah(account.balance.totalDebit)}</td>
                    <td className="px-4 py-3 text-right text-slate-600">{rupiah(account.balance.totalCredit)}</td>
                    <td className="px-4 py-3 text-right font-semibold text-slate-900">{rupiah(account.balance.closingBalance)}</td>
                    <td className="px-4 py-3"><span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${account.isActive ? "bg-emerald-50 text-emerald-800" : "bg-slate-100 text-slate-600"}`}>{account.isActive ? "Aktif" : "Nonaktif"}</span></td>
                    {canManage && (
                      <td className="px-4 py-3">
                        <div className="flex gap-2">
                          <button disabled={busy} onClick={() => { setForm(account); setError(""); }} className="font-semibold text-teal-800 disabled:opacity-50">Ubah</button>
                          <button disabled={busy} onClick={() => void toggle(account)} className="font-semibold text-slate-600 disabled:opacity-50">{account.isActive ? "Nonaktifkan" : "Aktifkan"}</button>
                        </div>
                      </td>
                    )}
                  </tr>
                ))}
                {accounts && accounts.items.length === 0 && (
                  <tr><td colSpan={canManage ? 10 : 9} className="px-4 py-10 text-center text-slate-500">Belum ada rekening bank. Administrator dapat menambahkannya.</td></tr>
                )}
              </tbody>
            </table>
          </div>
        )}
        {accounts && (
          <p className="mt-3 text-xs text-slate-500">
            {accounts.total} rekening · saldo per {tanggal(accounts.startDate)} – {tanggal(accounts.endDate)}
          </p>
        )}
      </div>
    </section>
  );
}
