"use client";

import { useCallback, useEffect, useState } from "react";
import { adminApi } from "@/lib/api/auth";

type Audit = { id: string; userId: string | null; action: string; entityName: string; entityId: string | null; description: string; ipAddress: string | null; createdAt: string };
type Page = { items: Audit[]; total: number; page: number; pageSize: number };

export function AuditPanel() {
  const [data, setData] = useState<Page | null>(null);
  const [action, setAction] = useState("");
  const [page, setPage] = useState(1);
  const [error, setError] = useState("");
  const load = useCallback(async () => {
    try { setError(""); setData(await adminApi<Page>(`audit-logs?page=${page}&pageSize=25${action ? `&action=${encodeURIComponent(action)}` : ""}`)); }
    catch (cause) { setError(cause instanceof Error ? cause.message : "Gagal memuat audit log."); }
  }, [page, action]);
  useEffect(() => { const timer = window.setTimeout(() => { void load(); }, 0); return () => window.clearTimeout(timer); }, [load]);
  return <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
    <div className="flex flex-col gap-4 border-b border-slate-200 p-5 sm:flex-row sm:items-center sm:justify-between"><div><h1 className="text-xl font-bold text-[#102a43]">Audit log</h1><p className="mt-1 text-sm text-slate-500">Riwayat aktivitas keamanan dan pengelolaan akun.</p></div><select aria-label="Filter aktivitas" value={action} onChange={event => { setPage(1); setAction(event.target.value); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm"><option value="">Semua aktivitas</option>{["LoginSucceeded", "LoginFailed", "Logout", "UserCreated", "UserUpdated", "UserStatusChanged", "UserRolesChanged"].map(value => <option key={value}>{value}</option>)}</select></div>
    {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}
    <div className="overflow-x-auto"><table className="w-full text-left text-sm"><thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500"><tr><th className="px-5 py-3">Waktu</th><th className="px-5 py-3">Aktivitas</th><th className="px-5 py-3">Pengguna</th><th className="px-5 py-3">Detail</th><th className="px-5 py-3">IP</th></tr></thead><tbody className="divide-y divide-slate-100">{data?.items.map(item => <tr key={item.id}><td className="whitespace-nowrap px-5 py-4 text-slate-600">{new Date(item.createdAt).toLocaleString("id-ID")}</td><td className="px-5 py-4"><span className="rounded-full bg-slate-100 px-2.5 py-1 text-xs font-semibold text-slate-700">{item.action}</span></td><td className="px-5 py-4 font-mono text-xs text-slate-600">{item.userId ?? "Sistem/anonim"}</td><td className="px-5 py-4 text-slate-700">{item.description}<p className="mt-1 text-xs text-slate-400">{item.entityName}{item.entityId ? ` · ${item.entityId}` : ""}</p></td><td className="px-5 py-4 font-mono text-xs text-slate-500">{item.ipAddress ?? "—"}</td></tr>)}{data?.items.length === 0 && <tr><td colSpan={5} className="px-5 py-10 text-center text-slate-500">Belum ada aktivitas.</td></tr>}</tbody></table></div>
    <footer className="flex items-center justify-between border-t border-slate-100 px-5 py-3 text-sm text-slate-600"><span>{data?.total ?? 0} aktivitas</span><div className="flex gap-2"><button disabled={page <= 1} onClick={() => setPage(value => value - 1)} className="rounded-lg border px-3 py-1.5 disabled:opacity-40">Sebelumnya</button><span className="px-2 py-1.5">{page}</span><button disabled={!data || page * data.pageSize >= data.total} onClick={() => setPage(value => value + 1)} className="rounded-lg border px-3 py-1.5 disabled:opacity-40">Berikutnya</button></div></footer>
  </section>;
}
