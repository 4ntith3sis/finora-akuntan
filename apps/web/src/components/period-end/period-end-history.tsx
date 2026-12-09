"use client";

import Link from "next/link";
import { useCallback, useEffect, useMemo, useState } from "react";
import type { SessionUser } from "@/lib/api/auth";
import { periodEndApi } from "@/lib/api/period-end";
import {
  type ClosingRecordStatus,
  type ClosingType,
  closingBadgeClass,
  closingLabel,
  type PeriodEndHistoryResponse,
  typeLabel,
  validationBadgeClass,
  validationLabel,
  waktu,
} from "./period-end-types";
import {
  ErrorNotice,
  PageTitle,
  PeriodEndNav,
  PeriodEndPage,
  SummaryCard,
} from "./period-end-ui";

export function PeriodEndHistoryPage() {
  return <PeriodEndPage loadingLabel="Memuat riwayat penutupan…">
    {user => <PeriodEndHistory user={user} />}
  </PeriodEndPage>;
}

function PeriodEndHistory({ user }: { user: SessionUser }) {
  const [data, setData] = useState<PeriodEndHistoryResponse | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [type, setType] = useState<"" | ClosingType>("PeriodEnd");
  const [status, setStatus] = useState<"" | ClosingRecordStatus>("");
  const [year, setYear] = useState("");
  const [page, setPage] = useState(1);

  const load = useCallback(async () => {
    setLoading(true); setError("");
    try {
      setData(await periodEndApi.history({ type, status, year: year ? Number(year) : null, page, pageSize: 25 }));
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Riwayat penutupan gagal dimuat.");
    } finally {
      setLoading(false);
    }
  }, [page, status, type, year]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  const stats = useMemo(() => {
    const rows = data?.items ?? [];
    return {
      total: data?.total ?? 0,
      active: rows.filter(x => x.isActive).length,
      reopened: rows.filter(x => x.status === "Reopened").length,
      stale: rows.filter(x => x.finalStatus === "Failed").length,
    };
  }, [data]);

  const pages = Math.max(1, Math.ceil((data?.total ?? 0) / 25));
  const nowYear = new Date().getFullYear();
  const years = Array.from({ length: 4 }, (_, index) => nowYear - 1 + index);

  return <section>
    <PeriodEndNav active="history" />
    <PageTitle
      eyebrow="Tutup buku · audit trail"
      title="Riwayat penutupan & pembukaan kembali"
      description="Riwayat penutupan tidak pernah dihapus. Pembukaan kembali mempertahankan catatan penutupan lama, aktor, waktu, alasan, dan referensi jurnal penutup/reversal."
      actions={<Link href="/period-end" className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Tutup bulanan</Link>}
    />
    <p className="mb-4 rounded-lg border border-sky-200 bg-sky-50 p-3 text-sm text-sky-900">
      {user.roles.includes("Viewer") && !user.roles.some(role => role === "Administrator" || role === "Accountant")
        ? "Mode baca saja: Viewer dapat melihat seluruh riwayat tanpa dapat membuka kembali periode."
        : "Halaman ini read-only. Tindakan buka kembali dilakukan dari detail periode oleh Administrator dengan alasan wajib."}
    </p>
    <ErrorNotice message={error} />
    <div className="mb-5 grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
      <SummaryCard label="Total riwayat" value={String(stats.total)} note="Sesuai filter" />
      <SummaryCard label="Aktif" value={String(stats.active)} note="Menutup saat ini" tone="emerald" />
      <SummaryCard label="Pernah dibuka" value={String(stats.reopened)} note="Audit tetap tersimpan" tone="amber" />
      <SummaryCard label="Validasi final gagal" value={String(stats.stale)} note="Tidak boleh terjadi pada penutupan sah" tone={stats.stale ? "rose" : "slate"} />
    </div>
    <div className="mb-4 flex flex-wrap gap-2 rounded-xl border border-slate-200 bg-white p-4">
      <select aria-label="Jenis penutupan" value={type} onChange={event => { setType(event.target.value as "" | ClosingType); setPage(1); }} className="rounded-lg border px-3 py-2 text-sm">
        <option value="PeriodEnd">Tutup bulanan</option>
        <option value="YearEnd">Tutup tahun</option>
        <option value="">Semua jenis</option>
      </select>
      <select aria-label="Status penutupan" value={status} onChange={event => { setStatus(event.target.value as "" | ClosingRecordStatus); setPage(1); }} className="rounded-lg border px-3 py-2 text-sm">
        <option value="">Semua status</option>
        <option value="Closed">Ditutup</option>
        <option value="Reopened">Dibuka kembali</option>
      </select>
      <select aria-label="Tahun" value={year} onChange={event => { setYear(event.target.value); setPage(1); }} className="rounded-lg border px-3 py-2 text-sm">
        <option value="">Semua tahun</option>
        {years.map(value => <option key={value} value={value}>{value}</option>)}
      </select>
    </div>
    {loading && !data ? <p className="rounded-xl border bg-white p-8 text-center text-slate-500">Memuat riwayat…</p> : <div className="overflow-x-auto rounded-xl border border-slate-200 bg-white shadow-sm">
      <table className="w-full min-w-[1100px] text-left text-sm">
        <thead className="border-b bg-slate-50 text-xs text-slate-500"><tr>
          <th className="p-3">Periode</th><th className="p-3">Jenis</th><th className="p-3">Status</th><th className="p-3">Validasi final</th><th className="p-3">Ditutup</th><th className="p-3">Dibuka kembali</th><th className="p-3">Jurnal</th><th className="p-3">Aksi</th>
        </tr></thead>
        <tbody className="divide-y">
          {(data?.items ?? []).map(row => <tr key={row.id} className="align-top hover:bg-slate-50">
            <td className="p-3"><p className="font-semibold text-slate-900">{row.fiscalPeriodName}</p>{row.isActive ? <span className="text-xs font-semibold text-emerald-700">Penutupan aktif</span> : null}</td>
            <td className="p-3 text-xs">{typeLabel(row.closingType)}</td>
            <td className="p-3"><span className={`rounded-full px-2 py-1 text-xs font-semibold ${closingBadgeClass(row.status)}`}>{closingLabel(row.status)}</span></td>
            <td className="p-3">{row.finalStatus ? <span className={`rounded-full px-2 py-1 text-xs font-semibold ${validationBadgeClass(row.finalStatus)}`}>{validationLabel(row.finalStatus)}</span> : <span className="text-xs text-slate-500">—</span>}</td>
            <td className="p-3 text-xs text-slate-600">{waktu(row.closedAt)}<br />{row.closedByName ?? "—"}</td>
            <td className="p-3 text-xs text-slate-600">{waktu(row.reopenedAt)}<br />{row.reopenedByName ?? "—"}{row.reopenReason ? <p className="mt-1 max-w-56 text-slate-500">{row.reopenReason}</p> : null}</td>
            <td className="p-3 text-xs">{row.closingJournal ? <Link className="font-mono font-semibold text-teal-800" href={`/accounting/general-journal/${row.closingJournal.id}`}>{row.closingJournal.journalNumber}</Link> : "—"}{row.reversalJournal ? <p className="mt-1 font-mono text-slate-500">Reversal: {row.reversalJournal.journalNumber}</p> : null}</td>
            <td className="p-3"><Link href={`/period-end/history/${row.id}`} className="rounded-lg border border-slate-300 px-3 py-1.5 text-xs font-semibold text-slate-700">Laporan</Link></td>
          </tr>)}
          {data?.items.length === 0 ? <tr><td colSpan={8} className="p-10 text-center text-slate-500">Belum ada riwayat penutupan yang cocok.</td></tr> : null}
        </tbody>
      </table>
    </div>}
    <div className="mt-3 flex items-center justify-between text-xs text-slate-500">
      <span>{data?.total ?? 0} baris · halaman {page} dari {pages}</span>
      <div className="flex gap-2">
        <button type="button" onClick={() => setPage(value => Math.max(1, value - 1))} disabled={page <= 1} className="rounded-lg border px-3 py-1.5 font-semibold disabled:opacity-40">Sebelumnya</button>
        <button type="button" onClick={() => setPage(value => Math.min(pages, value + 1))} disabled={page >= pages} className="rounded-lg border px-3 py-1.5 font-semibold disabled:opacity-40">Berikutnya</button>
      </div>
    </div>
  </section>;
}
