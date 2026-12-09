"use client";

import { useCallback, useEffect, useState, type FormEvent } from "react";
import { accountingApi, ApiError, type SessionUser } from "@/lib/api/auth";

type Company = { id: string; companyName: string; businessName: string | null; businessType: string | null; businessField: string | null; taxIdentificationNumber: string | null; address: string | null; city: string | null; province: string | null; postalCode: string | null; country: string; phoneNumber: string | null; email: string | null; website: string | null; currencyCode: string; timeZone: string; fiscalYearStartMonth: number };
const fields: Array<[keyof Company, string]> = [["companyName","Nama perusahaan"],["businessName","Nama usaha"],["businessType","Bentuk usaha"],["businessField","Bidang usaha"],["taxIdentificationNumber","NPWP"],["address","Alamat"],["city","Kota"],["province","Provinsi"],["postalCode","Kode pos"],["country","Negara"],["phoneNumber","Nomor telepon"],["email","Email perusahaan"],["website","Website"]];

export function CompanyPanel({ user }: { user: SessionUser }) {
  const canEdit = user.roles.includes("Administrator");
  const [company, setCompany] = useState<Company | null>(null);
  const [loading, setLoading] = useState(true);
  const [editing, setEditing] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const load = useCallback(async () => {
    setLoading(true); setError("");
    try { setCompany(await accountingApi<Company>("company")); }
    catch (cause) { if (cause instanceof ApiError && cause.status === 404) setCompany(null); else setError(cause instanceof Error ? cause.message : "Profil gagal dimuat."); }
    finally { setLoading(false); }
  }, []);
  useEffect(() => { const timer = window.setTimeout(() => { void load(); }, 0); return () => window.clearTimeout(timer); }, [load]);
  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); setBusy(true); setError(""); setNotice("");
    const data = new FormData(event.currentTarget);
    const body = Object.fromEntries(fields.map(([key]) => [key, data.get(key)?.toString().trim() || null]));
    const fiscalYearStartMonth = Number(data.get("fiscalYearStartMonth"));
    try {
      const saved = await accountingApi<Company>("company", { method: company ? "PUT" : "POST", body: { ...body, currencyCode: "IDR", timeZone: "Asia/Jakarta", fiscalYearStartMonth } });
      setCompany(saved); setEditing(false); setNotice("Profil perusahaan berhasil disimpan.");
    } catch (cause) { setError(cause instanceof Error ? cause.message : "Profil gagal disimpan."); }
    finally { setBusy(false); }
  }
  if (loading) return <p className="rounded-xl border bg-white p-6 text-slate-600">Memuat profil perusahaan…</p>;
  return <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
    <header className="flex flex-wrap items-center justify-between gap-3 border-b p-5"><div><h1 className="text-xl font-bold text-[#102a43]">Profil perusahaan</h1><p className="mt-1 text-sm text-slate-500">Konfigurasi perusahaan tunggal Finora.</p></div>{canEdit && company && !editing && <button onClick={() => setEditing(true)} className="rounded-lg bg-[#102a43] px-4 py-2 text-sm font-semibold text-white">Ubah profil</button>}</header>
    {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}{notice && <p role="status" className="m-5 rounded-lg bg-emerald-50 p-3 text-sm text-emerald-800">{notice}</p>}
    {!company && !canEdit && <p className="p-6 text-slate-600">Profil perusahaan belum dibuat.</p>}
    {company && !editing && <dl className="grid gap-4 p-5 sm:grid-cols-2">{fields.map(([key,label]) => <div key={key}><dt className="text-xs font-semibold uppercase tracking-wide text-slate-500">{label}</dt><dd className="mt-1 break-words text-sm">{company[key] || "—"}</dd></div>)}<div><dt className="text-xs font-semibold uppercase tracking-wide text-slate-500">Mata uang</dt><dd className="mt-1">{company.currencyCode}</dd></div><div><dt className="text-xs font-semibold uppercase tracking-wide text-slate-500">Zona waktu</dt><dd className="mt-1">{company.timeZone}</dd></div><div><dt className="text-xs font-semibold uppercase tracking-wide text-slate-500">Awal tahun fiskal</dt><dd className="mt-1">Bulan {company.fiscalYearStartMonth}</dd></div></dl>}
    {canEdit && (editing || !company) && <form onSubmit={save} className="grid gap-4 p-5 sm:grid-cols-2"><div className="grid gap-4 sm:col-span-2 sm:grid-cols-2">{fields.map(([key,label]) => <label key={key} className="grid gap-1 text-sm font-medium text-slate-700">{label}{key === "address" ? <textarea name={key} defaultValue={company?.[key] ?? ""} rows={2} className="rounded-lg border border-slate-300 px-3 py-2"/> : <input name={key} type={key === "email" ? "email" : key === "website" ? "url" : "text"} required={key === "companyName"} maxLength={key === "companyName" ? 200 : undefined} defaultValue={company?.[key] ?? ""} className="rounded-lg border border-slate-300 px-3 py-2"/>}</label>)}</div><label className="grid gap-1 text-sm font-medium text-slate-700">Mata uang<input value="IDR" readOnly className="rounded-lg border bg-slate-50 px-3 py-2"/></label><label className="grid gap-1 text-sm font-medium text-slate-700">Zona waktu<input value="Asia/Jakarta" readOnly className="rounded-lg border bg-slate-50 px-3 py-2"/></label><label className="grid gap-1 text-sm font-medium text-slate-700">Bulan awal tahun fiskal<select name="fiscalYearStartMonth" defaultValue={company?.fiscalYearStartMonth ?? 1} className="rounded-lg border border-slate-300 px-3 py-2">{Array.from({length:12},(_,i)=><option key={i+1} value={i+1}>{new Intl.DateTimeFormat("id-ID",{month:"long"}).format(new Date(2026,i,1))}</option>)}</select></label><div className="flex gap-2 sm:col-span-2"><button disabled={busy} className="rounded-lg bg-teal-800 px-4 py-2 font-semibold text-white disabled:opacity-50">{busy ? "Menyimpan…" : "Simpan profil"}</button>{company && <button type="button" onClick={() => setEditing(false)} className="rounded-lg border px-4 py-2 font-semibold">Batal</button>}</div></form>}
  </section>;
}
