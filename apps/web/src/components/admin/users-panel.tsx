"use client";

import { useCallback, useEffect, useState, type FormEvent } from "react";
import { adminApi } from "@/lib/api/auth";

type UserRow = { id: string; fullName: string; email: string; isActive: boolean; createdAt: string; lastLoginAt: string | null };
type PageData = { items: UserRow[]; total: number; page: number; pageSize: number };
const roles = ["Accountant", "Viewer", "Administrator"];

export function UsersPanel() {
  const [page, setPage] = useState<PageData | null>(null);
  const [search, setSearch] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [showCreate, setShowCreate] = useState(false);
  const load = useCallback(async () => {
    try { setError(""); setPage(await adminApi<PageData>(`users?page=1&pageSize=50${search ? `&search=${encodeURIComponent(search)}` : ""}`)); }
    catch (cause) { setError(cause instanceof Error ? cause.message : "Gagal memuat pengguna."); }
  }, [search]);
  useEffect(() => { const timer = window.setTimeout(() => { void load(); }, 0); return () => window.clearTimeout(timer); }, [load]);

  async function toggle(user: UserRow) {
    setBusy(true); setError("");
    try { await adminApi(`users/${user.id}/status`, { method: "PATCH", body: { isActive: !user.isActive } }); await load(); }
    catch (cause) { setError(cause instanceof Error ? cause.message : "Pembaruan gagal."); }
    finally { setBusy(false); }
  }

  async function changeRoles(user: UserRow) {
    const raw = window.prompt(`Role untuk ${user.email}, pisahkan dengan koma. Pilihan: ${roles.join(", ")}`, "Viewer");
    if (raw === null) return;
    const selected = raw.split(",").map(role => role.trim()).filter(Boolean);
    setBusy(true); setError("");
    try { await adminApi(`users/${user.id}/roles`, { method: "PUT", body: { roles: selected } }); await load(); }
    catch (cause) { setError(cause instanceof Error ? cause.message : "Perubahan role gagal."); }
    finally { setBusy(false); }
  }

  async function create(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); setBusy(true); setError("");
    const data = new FormData(event.currentTarget);
    try {
      await adminApi("users", { method: "POST", body: { fullName: data.get("fullName"), email: data.get("email"), password: data.get("password"), roles: [data.get("role")] } });
      setShowCreate(false); event.currentTarget.reset(); await load();
    } catch (cause) { setError(cause instanceof Error ? cause.message : "Pembuatan pengguna gagal."); }
    finally { setBusy(false); }
  }

  return <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
    <div className="flex flex-col gap-4 border-b border-slate-200 p-5 sm:flex-row sm:items-center sm:justify-between"><div><h1 className="text-xl font-bold text-[#102a43]">Pengguna</h1><p className="mt-1 text-sm text-slate-500">Kelola akun dan akses Finora.</p></div><div className="flex gap-2"><input aria-label="Cari pengguna" value={search} onChange={e => setSearch(e.target.value)} placeholder="Cari nama atau email" className="min-w-0 rounded-lg border border-slate-300 px-3 py-2 text-sm"/><button onClick={() => setShowCreate(!showCreate)} className="rounded-lg bg-[#102a43] px-4 py-2 text-sm font-semibold text-white">Tambah pengguna</button></div></div>
    {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}
    {showCreate && <form onSubmit={create} className="grid gap-3 border-b border-slate-200 bg-slate-50 p-5 sm:grid-cols-2"><input name="fullName" required placeholder="Nama lengkap" className="rounded-lg border px-3 py-2"/><input name="email" type="email" required placeholder="Email" className="rounded-lg border px-3 py-2"/><input name="password" type="password" required minLength={12} placeholder="Kata sandi awal (min. 12 karakter)" className="rounded-lg border px-3 py-2"/><select name="role" className="rounded-lg border px-3 py-2">{roles.slice(0, 2).map(role => <option key={role}>{role}</option>)}</select><button disabled={busy} className="rounded-lg bg-teal-800 px-4 py-2 font-semibold text-white disabled:opacity-50">Buat akun</button></form>}
    <div className="overflow-x-auto"><table className="w-full text-left text-sm"><thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500"><tr><th className="px-5 py-3">Pengguna</th><th className="px-5 py-3">Status</th><th className="px-5 py-3">Login terakhir</th><th className="px-5 py-3">Tindakan</th></tr></thead><tbody className="divide-y divide-slate-100">{page?.items.map(user => <tr key={user.id}><td className="px-5 py-4"><p className="font-semibold text-slate-900">{user.fullName}</p><p className="text-slate-500">{user.email}</p></td><td className="px-5 py-4"><span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${user.isActive ? "bg-emerald-50 text-emerald-800" : "bg-slate-100 text-slate-600"}`}>{user.isActive ? "Aktif" : "Nonaktif"}</span></td><td className="px-5 py-4 text-slate-600">{user.lastLoginAt ? new Date(user.lastLoginAt).toLocaleString("id-ID") : "Belum pernah"}</td><td className="flex gap-2 px-5 py-4"><button disabled={busy} onClick={() => void toggle(user)} className="font-semibold text-teal-800 disabled:opacity-50">{user.isActive ? "Nonaktifkan" : "Aktifkan"}</button><button disabled={busy} onClick={() => void changeRoles(user)} className="font-semibold text-slate-600 disabled:opacity-50">Ubah role</button></td></tr>)}{page?.items.length === 0 && <tr><td colSpan={4} className="px-5 py-10 text-center text-slate-500">Tidak ada pengguna.</td></tr>}</tbody></table></div><p className="border-t border-slate-100 px-5 py-3 text-xs text-slate-500">{page?.total ?? 0} akun · Maksimal 50 ditampilkan</p>
  </section>;
}
