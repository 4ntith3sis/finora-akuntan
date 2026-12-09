"use client";

import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import Link from "next/link";
import { adminApi, adminApiMessage, type SessionUser } from "@/lib/api/auth";
import { type Paged, rupiah } from "@/components/journal/journal-types";
import {
  type AccountLite,
  type CustomerDto,
  type PartyKind,
  type PartyRow,
  type SupplierDto,
  partyNoun,
  toPartyRow,
} from "./ar-ap-types";

const message = (cause: unknown, fallback: string): string => (cause instanceof Error ? cause.message : fallback);

/** Panel bersama Pelanggan (§4) dan Pemasok (§5): daftar, filter, detail, CRUD, status. */
export function PartiesPanel({ kind, user }: { kind: PartyKind; user: SessionUser }) {
  // Mutasi pelanggan/pemasok khusus Administrator (§4/§5), bukan AccountingWriter.
  const canWrite = user.roles.includes("Administrator");
  const isCustomer = kind === "customer";
  const basePath = isCustomer ? "customers" : "suppliers";
  const title = isCustomer ? "Pelanggan" : "Pemasok";
  const noun = partyNoun(kind);
  const accountLabel = isCustomer ? "Akun piutang" : "Akun utang";
  const accountType = isCustomer ? "Asset" : "Liability";
  const historyLabel = isCustomer ? "Riwayat piutang" : "Riwayat utang";
  const historyHref = (id: string) => (isCustomer ? `/receivables?customerId=${id}` : `/payables?supplierId=${id}`);

  // ---------- Daftar ----------
  const [list, setList] = useState<Paged<PartyRow> | null>(null);
  const [loading, setLoading] = useState(true);
  const [search, setSearch] = useState("");
  const [active, setActive] = useState("");
  const [page, setPage] = useState(1);
  const reqRef = useRef(0);

  // ---------- Detail & form ----------
  const [detail, setDetail] = useState<PartyRow | null>(null);
  const [formMode, setFormMode] = useState<null | "create" | "edit">(null);
  const [editing, setEditing] = useState<PartyRow | null>(null);
  const [accounts, setAccounts] = useState<AccountLite[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const load = useCallback(async () => {
    const requestId = ++reqRef.current;
    const params = new URLSearchParams({ page: String(page), pageSize: "20" });
    if (search) params.set("search", search);
    if (active) params.set("active", active);
    try {
      const data = await adminApi<Paged<CustomerDto | SupplierDto>>(`${basePath}?${params.toString()}`);
      if (requestId === reqRef.current) {
        setList({ ...data, items: data.items.map(dto => toPartyRow(kind, dto)) });
        setLoading(false);
      }
    } catch (cause) {
      if (requestId === reqRef.current) {
        setLoading(false);
        setError(message(cause, `Gagal memuat ${noun}.`));
      }
    }
  }, [active, basePath, kind, noun, page, search]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  useEffect(() => {
    let isMounted = true;
    void adminApi<Paged<AccountLite>>(`accounts?type=${accountType}&active=true&header=false&page=1&pageSize=100`)
      .then(data => { if (isMounted) setAccounts(data.items); })
      .catch(cause => { if (isMounted) setError(message(cause, "Gagal memuat pilihan akun.")); });
    return () => { isMounted = false; };
  }, [accountType]);

  // ---------- Aksi ----------

  function bodyFrom(form: FormData) {
    const code = String(form.get("code"));
    const name = String(form.get("name"));
    const common = {
      name,
      contactPerson: String(form.get("contactPerson") ?? "").trim() || null,
      email: String(form.get("email") ?? "").trim() || null,
      phone: String(form.get("phone") ?? "").trim() || null,
      address: String(form.get("address") ?? "").trim() || null,
      taxIdentificationNumber: String(form.get("taxIdentificationNumber") ?? "").trim() || null,
      paymentTermsDays: Number(form.get("paymentTermsDays") || 0),
    };
    return isCustomer
      ? { ...common, customerCode: code, receivableAccountId: String(form.get("accountId") ?? "") || null }
      : { ...common, supplierCode: code, payableAccountId: String(form.get("accountId") ?? "") || null };
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true); setError(""); setNotice("");
    const body = bodyFrom(new FormData(event.currentTarget));
    try {
      if (formMode === "create") {
        const dto = await adminApi<CustomerDto | SupplierDto>(basePath, { method: "POST", body });
        setNotice(`${title} ${dto.name} dibuat.`);
        setDetail(toPartyRow(kind, dto));
      } else if (editing) {
        const msg = await adminApiMessage(`${basePath}/${editing.id}`, { method: "PUT", body });
        setNotice(msg);
        const fresh = await adminApi<CustomerDto | SupplierDto>(`${basePath}/${editing.id}`);
        setDetail(toPartyRow(kind, fresh));
      }
      setFormMode(null);
      setEditing(null);
      await load();
    } catch (cause) {
      setError(message(cause, `${title} gagal disimpan.`));
    } finally {
      setBusy(false);
    }
  }

  async function openDetail(row: PartyRow) {
    setBusy(true); setError("");
    try {
      const dto = await adminApi<CustomerDto | SupplierDto>(`${basePath}/${row.id}`);
      setDetail(toPartyRow(kind, dto));
    } catch (cause) {
      setError(message(cause, "Detail gagal dimuat."));
    } finally {
      setBusy(false);
    }
  }

  async function toggleStatus(row: PartyRow) {
    const next = !row.isActive;
    if (!window.confirm(`${next ? "Aktifkan" : "Nonaktifkan"} ${noun} ${row.code}?`)) return;
    setBusy(true); setError(""); setNotice("");
    try {
      await adminApi<{ id: string; isActive: boolean }>(`${basePath}/${row.id}/status`, {
        method: "PATCH",
        body: { isActive: next },
      });
      setNotice(next ? `${title} ${row.code} diaktifkan.` : `${title} ${row.code} dinonaktifkan.`);
      if (detail && detail.id === row.id) setDetail({ ...row, isActive: next });
      await load();
    } catch (cause) {
      setError(message(cause, "Status gagal diperbarui."));
    } finally {
      setBusy(false);
    }
  }

  function startCreate() {
    setEditing(null);
    setFormMode(formMode === "create" ? null : "create");
    setError(""); setNotice("");
  }

  function startEdit(row: PartyRow) {
    setEditing(row);
    setFormMode("edit");
    setError(""); setNotice("");
  }

  const totalPages = Math.max(1, Math.ceil((list?.total ?? 0) / 20));

  return (
    <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
      <div className="flex flex-col gap-4 border-b border-slate-200 p-5 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h1 className="text-xl font-bold text-[#102a43]">{title}</h1>
          <p className="mt-1 text-sm text-slate-500">
            {isCustomer
              ? "Data pihak penerima piutang, syarat bayar, dan pemetaan akun."
              : "Data pihak pemasok utang, syarat bayar, dan pemetaan akun."}
          </p>
        </div>
        {canWrite && (
          <button onClick={startCreate} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white">
            {formMode === "create" ? "Tutup formulir" : `Tambah ${noun}`}
          </button>
        )}
      </div>

      {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}
      {notice && <p role="status" className="m-5 rounded-lg bg-emerald-50 p-3 text-sm text-emerald-800">{notice}</p>}

      {formMode && (
        <form onSubmit={submit} className="grid gap-3 border-b border-slate-200 bg-slate-50 p-5 sm:grid-cols-2 lg:grid-cols-3">
          <label className="grid gap-1 text-sm">
            Kode {noun}
            <input name="code" required maxLength={30} defaultValue={editing?.code ?? ""} placeholder={isCustomer ? "CUS-001" : "SUP-001"} className="rounded-lg border border-slate-300 px-3 py-2" />
          </label>
          <label className="grid gap-1 text-sm">
            Nama
            <input name="name" required maxLength={200} defaultValue={editing?.name ?? ""} className="rounded-lg border border-slate-300 px-3 py-2" />
          </label>
          <label className="grid gap-1 text-sm">
            Kontak person
            <input name="contactPerson" maxLength={100} defaultValue={editing?.contactPerson ?? ""} className="rounded-lg border border-slate-300 px-3 py-2" />
          </label>
          <label className="grid gap-1 text-sm">
            Email
            <input name="email" type="email" maxLength={100} defaultValue={editing?.email ?? ""} className="rounded-lg border border-slate-300 px-3 py-2" />
          </label>
          <label className="grid gap-1 text-sm">
            Telepon
            <input name="phone" maxLength={30} defaultValue={editing?.phone ?? ""} className="rounded-lg border border-slate-300 px-3 py-2" />
          </label>
          <label className="grid gap-1 text-sm">
            NPWP
            <input name="taxIdentificationNumber" maxLength={30} defaultValue={editing?.taxIdentificationNumber ?? ""} className="rounded-lg border border-slate-300 px-3 py-2" />
          </label>
          <label className="grid gap-1 text-sm sm:col-span-2">
            Alamat
            <input name="address" maxLength={500} defaultValue={editing?.address ?? ""} className="rounded-lg border border-slate-300 px-3 py-2" />
          </label>
          <label className="grid gap-1 text-sm">
            {accountLabel}
            <select name="accountId" defaultValue={editing?.accountId ?? ""} className="rounded-lg border border-slate-300 px-3 py-2">
              <option value="">— tanpa pemetaan (default sistem) —</option>
              {accounts.map(item => (
                <option key={item.id} value={item.id}>{item.accountCode} — {item.accountName}</option>
              ))}
            </select>
          </label>
          <label className="grid gap-1 text-sm">
            Syarat bayar (hari)
            <input name="paymentTermsDays" type="number" min={0} max={365} defaultValue={editing?.paymentTermsDays ?? 0} className="rounded-lg border border-slate-300 px-3 py-2" />
          </label>
          <div className="flex items-end gap-2">
            <button disabled={busy} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">
              {busy ? "Menyimpan…" : "Simpan"}
            </button>
            <button type="button" onClick={() => { setFormMode(null); setEditing(null); }} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Batal</button>
          </div>
        </form>
      )}

      {detail && (
        <article className="m-5 rounded-xl border border-teal-200 bg-teal-50/50 p-5">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="flex items-center gap-3">
              <h3 className="font-mono text-sm font-bold text-teal-900">{detail.code}</h3>
              <span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${detail.isActive ? "bg-emerald-50 text-emerald-800" : "bg-slate-100 text-slate-600"}`}>
                {detail.isActive ? "Aktif" : "Nonaktif"}
              </span>
            </div>
            <button onClick={() => setDetail(null)} className="text-sm font-semibold text-slate-600">Tutup</button>
          </div>
          <p className="mt-2 text-base font-semibold text-slate-900">{detail.name}</p>
          <dl className="mt-3 grid gap-x-6 gap-y-2 text-sm sm:grid-cols-2 lg:grid-cols-3">
            <div><dt className="text-xs text-slate-500">Kontak person</dt><dd className="text-slate-900">{detail.contactPerson ?? "—"}</dd></div>
            <div><dt className="text-xs text-slate-500">Email</dt><dd className="text-slate-900">{detail.email ?? "—"}</dd></div>
            <div><dt className="text-xs text-slate-500">Telepon</dt><dd className="text-slate-900">{detail.phone ?? "—"}</dd></div>
            <div><dt className="text-xs text-slate-500">NPWP</dt><dd className="text-slate-900">{detail.taxIdentificationNumber ?? "—"}</dd></div>
            <div className="sm:col-span-2"><dt className="text-xs text-slate-500">Alamat</dt><dd className="text-slate-900">{detail.address ?? "—"}</dd></div>
            <div><dt className="text-xs text-slate-500">{accountLabel}</dt><dd className="text-slate-900">{detail.accountCode ? `${detail.accountCode} — ${detail.accountName}` : "Default sistem"}</dd></div>
            <div><dt className="text-xs text-slate-500">Syarat bayar</dt><dd className="text-slate-900">{detail.paymentTermsDays} hari</dd></div>
            <div><dt className="text-xs text-slate-500">Transaksi terbuka</dt><dd className="text-slate-900">{detail.openCount}</dd></div>
            <div><dt className="text-xs text-slate-500">Outstanding</dt><dd className="font-semibold text-slate-900">{rupiah(detail.outstanding)}</dd></div>
            <div><dt className="text-xs text-slate-500">Diperbarui</dt><dd className="text-slate-900">{new Date(detail.updatedAt).toLocaleString("id-ID")}</dd></div>
          </dl>
          <div className="mt-4 flex flex-wrap items-center gap-2">
            <Link href={historyHref(detail.id)} className="rounded-lg border border-teal-800 px-3 py-1.5 text-sm font-semibold text-teal-900">{historyLabel}</Link>
            {canWrite && (
              <>
                <button disabled={busy} onClick={() => startEdit(detail)} className="rounded-lg border border-slate-300 px-3 py-1.5 text-sm font-semibold text-slate-700 disabled:opacity-50">Ubah</button>
                <button disabled={busy} onClick={() => void toggleStatus(detail)} className="rounded-lg border border-slate-300 px-3 py-1.5 text-sm font-semibold text-rose-700 disabled:opacity-50">
                  {detail.isActive ? "Nonaktifkan" : "Aktifkan"}
                </button>
              </>
            )}
          </div>
        </article>
      )}

      <div className="flex flex-wrap gap-3 p-5 pb-0">
        <label className="grid gap-1 text-xs text-slate-500">
          Cari
          <input value={search} onChange={event => { setSearch(event.target.value); setPage(1); }} placeholder={`Kode / nama ${noun}`} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
        </label>
        <label className="grid gap-1 text-xs text-slate-500">
          Status
          <select value={active} onChange={event => { setActive(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
            <option value="">Semua</option>
            <option value="true">Aktif</option>
            <option value="false">Nonaktif</option>
          </select>
        </label>
      </div>

      <div className="p-5">
        {loading ? (
          <p className="p-8 text-center text-sm text-slate-500">Memuat {noun}…</p>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full min-w-[980px] text-left text-sm">
              <thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                <tr>
                  <th className="px-4 py-3">Kode</th>
                  <th className="px-4 py-3">Nama</th>
                  <th className="px-4 py-3">Kontak</th>
                  <th className="px-4 py-3">{accountLabel}</th>
                  <th className="px-4 py-3 text-right">Syarat</th>
                  <th className="px-4 py-3 text-right">Terbuka</th>
                  <th className="px-4 py-3 text-right">Outstanding</th>
                  <th className="px-4 py-3">Status</th>
                  <th className="px-4 py-3">Tindakan</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100">
                {(list?.items ?? []).map(row => (
                  <tr key={row.id} className={detail && detail.id === row.id ? "bg-teal-50/40" : undefined}>
                    <td className="px-4 py-3 font-mono text-xs font-semibold text-slate-700">{row.code}</td>
                    <td className="px-4 py-3 font-medium text-slate-900">{row.name}</td>
                    <td className="px-4 py-3 text-slate-600">{row.contactPerson ?? "—"}</td>
                    <td className="px-4 py-3 text-slate-600">{row.accountCode ? <span className="font-mono text-xs">{row.accountCode}</span> : <span className="text-slate-400">Default</span>}</td>
                    <td className="px-4 py-3 text-right text-slate-600">{row.paymentTermsDays} hr</td>
                    <td className="px-4 py-3 text-right text-slate-600">{row.openCount}</td>
                    <td className="px-4 py-3 text-right font-semibold text-slate-900">{rupiah(row.outstanding)}</td>
                    <td className="px-4 py-3">
                      <span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${row.isActive ? "bg-emerald-50 text-emerald-800" : "bg-slate-100 text-slate-600"}`}>
                        {row.isActive ? "Aktif" : "Nonaktif"}
                      </span>
                    </td>
                    <td className="px-4 py-3">
                      <button disabled={busy} onClick={() => void openDetail(row)} className="font-semibold text-teal-800 disabled:opacity-50">Detail</button>
                    </td>
                  </tr>
                ))}
                {list && list.items.length === 0 && (
                  <tr><td colSpan={9} className="px-4 py-10 text-center text-slate-500">Tidak ada {noun} pada filter ini.</td></tr>
                )}
              </tbody>
            </table>
          </div>
        )}

        <div className="mt-4 flex items-center justify-between text-sm text-slate-600">
          <span>{list?.total ?? 0} {noun} · halaman {page} dari {totalPages}</span>
          <div className="flex gap-2">
            <button disabled={busy || page <= 1} onClick={() => setPage(page - 1)} className="rounded-lg border border-slate-300 px-3 py-1.5 font-semibold disabled:opacity-40">Sebelumnya</button>
            <button disabled={busy || page >= totalPages} onClick={() => setPage(page + 1)} className="rounded-lg border border-slate-300 px-3 py-1.5 font-semibold disabled:opacity-40">Berikutnya</button>
          </div>
        </div>
      </div>
    </section>
  );
}
