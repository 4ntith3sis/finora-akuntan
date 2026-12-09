"use client";

import Link from "next/link";
import { useCallback, useEffect, useMemo, useState } from "react";
import type { SessionUser } from "@/lib/api/auth";
import { periodEndApi } from "@/lib/api/period-end";
import {
  canWrite,
  type PeriodEndDashboardItem,
  type PeriodEndStatus,
  staleLabel,
  tanggal,
  waktu,
  type PeriodEndDashboardResponse,
} from "./period-end-types";
import {
  ErrorNotice,
  PageTitle,
  PeriodEndNav,
  PeriodEndPage,
  SummaryCard,
  ValidationBadge,
  WorkflowBadge,
} from "./period-end-ui";

export function PeriodEndDashboardPage() {
  return <PeriodEndPage loadingLabel="Memuat tutup buku…">
    {user => <PeriodEndDashboard user={user} />}
  </PeriodEndPage>;
}

function PeriodEndDashboard({ user }: { user: SessionUser }) {
  const writable = canWrite(user);
  const [data, setData] = useState<PeriodEndDashboardResponse | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [search, setSearch] = useState("");
  const [status, setStatus] = useState<"" | PeriodEndStatus>("");
  const [year, setYear] = useState("");

  const load = useCallback(async () => {
    setLoading(true);
    setError("");
    try {
      setData(await periodEndApi.dashboard({
        search: search.trim() || undefined,
        status,
        year: year ? Number(year) : null,
      }));
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Dashboard tutup buku gagal dimuat.");
    } finally {
      setLoading(false);
    }
  }, [search, status, year]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  const stats = useMemo(() => {
    const rows = data?.items ?? [];
    return {
      total: data?.total ?? 0,
      running: rows.filter(x => x.workflowStatus === "InProgress" || x.workflowStatus === "Reopened").length,
      review: rows.filter(x => x.workflowStatus === "ReadyForReview" || x.workflowStatus === "ReadyToClose").length,
      closed: rows.filter(x => x.isClosed).length,
      stale: rows.filter(x => x.isValidationStale).length,
    };
  }, [data]);

  const nowYear = new Date().getFullYear();
  const years = Array.from({ length: 4 }, (_, index) => nowYear - 1 + index);

  return <section>
    <PeriodEndNav active="dashboard" />
    <PageTitle
      eyebrow="Phase 10 · tutup buku"
      title="Tutup buku bulanan"
      description="Validasi, review, persetujuan, dan penutupan periode dijalankan backend. Fiscal Period tetap menjadi sumber kebenaran; Viewer hanya dapat membaca."
      actions={writable ? <Link href="/period-end/history" className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Lihat riwayat</Link> : null}
    />
    {!writable ? <div className="mb-4 rounded-lg border border-sky-200 bg-sky-50 p-3 text-sm text-sky-900">
      Mode baca saja: peran Viewer tidak dapat memulai, memvalidasi, menyetujui, menutup, atau membuka periode.
    </div> : null}
    <ErrorNotice message={error} />

    <div className="mb-5 grid gap-3 sm:grid-cols-2 lg:grid-cols-5">
      <SummaryCard label="Periode" value={String(stats.total)} note="Sesuai filter" />
      <SummaryCard label="Berjalan" value={String(stats.running)} note="Perlu tindakan" tone="teal" />
      <SummaryCard label="Review" value={String(stats.review)} note="Siap persetujuan" tone="amber" />
      <SummaryCard label="Ditutup" value={String(stats.closed)} note="Terkunci dari posting" tone="emerald" />
      <SummaryCard label="Validasi basi" value={String(stats.stale)} note="Perlu validasi ulang" tone={stats.stale ? "rose" : "slate"} />
    </div>

    <div className="mb-4 flex flex-wrap gap-2 rounded-xl border border-slate-200 bg-white p-4">
      <input
        aria-label="Cari periode"
        value={search}
        onChange={event => setSearch(event.target.value)}
        placeholder="Cari nama periode"
        className="min-w-56 flex-1 rounded-lg border px-3 py-2 text-sm"
      />
      <select aria-label="Filter tahun" value={year} onChange={event => setYear(event.target.value)} className="rounded-lg border px-3 py-2 text-sm">
        <option value="">Semua tahun</option>
        {years.map(value => <option key={value} value={value}>{value}</option>)}
      </select>
      <select aria-label="Filter status workflow" value={status} onChange={event => setStatus(event.target.value as "" | PeriodEndStatus)} className="rounded-lg border px-3 py-2 text-sm">
        <option value="">Semua status</option>
        <option value="NotStarted">Belum dimulai</option>
        <option value="InProgress">Berjalan</option>
        <option value="ReadyForReview">Siap review</option>
        <option value="ReadyToClose">Siap ditutup</option>
        <option value="Closed">Ditutup</option>
        <option value="Reopened">Dibuka kembali</option>
      </select>
    </div>

    {loading && !data ? <p className="rounded-xl border border-slate-200 bg-white p-8 text-center text-slate-500">Memuat periode…</p> : (
      <div className="overflow-x-auto rounded-xl border border-slate-200 bg-white shadow-sm">
        <table className="w-full min-w-[980px] text-left text-sm">
          <thead className="border-b bg-slate-50 text-xs text-slate-500">
            <tr>
              <th className="p-3">Periode</th>
              <th className="p-3">Fiscal Period</th>
              <th className="p-3">Workflow</th>
              <th className="p-3">Validasi terakhir</th>
              <th className="p-3">Penutupan</th>
              <th className="p-3">Aksi</th>
            </tr>
          </thead>
          <tbody className="divide-y">
            {(data?.items ?? []).map(item => <DashboardRow key={item.period.id} item={item} />)}
            {data?.items.length === 0 ? <tr><td colSpan={6} className="p-10 text-center text-slate-500">Tidak ada periode yang cocok.</td></tr> : null}
          </tbody>
        </table>
      </div>
    )}
  </section>;
}

function DashboardRow({ item }: { item: PeriodEndDashboardItem }) {
  return <tr className="align-top hover:bg-slate-50">
    <td className="p-3">
      <Link href={`/period-end/${item.period.id}`} className="font-semibold text-teal-800 hover:underline">{item.period.name}</Link>
      <p className="mt-1 text-xs text-slate-500">{tanggal(item.period.startDate)} – {tanggal(item.period.endDate)}</p>
    </td>
    <td className="p-3">
      <span className={`rounded-full px-2 py-1 text-xs font-semibold ${item.isClosed ? "bg-slate-100 text-slate-700" : "bg-emerald-50 text-emerald-800"}`}>
        {item.isClosed ? "Closed" : "Open"}
      </span>
    </td>
    <td className="p-3"><WorkflowBadge status={item.workflowStatus} /></td>
    <td className="p-3">
      <div className="flex flex-wrap items-center gap-1">
        {item.lastValidationOverall ? <ValidationBadge status={item.lastValidationOverall} /> : <span className="text-xs text-slate-500">Belum ada</span>}
        {item.isValidationStale ? <span title={staleLabel} className="rounded-full bg-amber-100 px-2 py-1 text-[11px] font-bold text-amber-900">Basi</span> : null}
      </div>
      <p className="mt-1 text-xs text-slate-500">{waktu(item.lastValidatedAt)}</p>
    </td>
    <td className="p-3 text-xs text-slate-600">
      {item.activeClosingId
        ? <Link href={`/period-end/history/${item.activeClosingId}`} className="font-semibold text-teal-800 hover:underline">
            {item.activeClosingType === "YearEnd" ? "Tutup tahun" : "Tutup bulanan"} · {waktu(item.closedAt)}
          </Link>
        : <span>Belum ditutup</span>}
    </td>
    <td className="whitespace-nowrap p-3">
      <div className="flex flex-wrap gap-2">
        <Link href={`/period-end/${item.period.id}`} className="rounded-lg border border-slate-300 px-3 py-1.5 text-xs font-semibold text-slate-700">Buka</Link>
        <Link href={`/period-end/${item.period.id}/checklist`} className="rounded-lg border border-slate-300 px-3 py-1.5 text-xs font-semibold text-slate-700">Checklist</Link>
      </div>
    </td>
  </tr>;
}
