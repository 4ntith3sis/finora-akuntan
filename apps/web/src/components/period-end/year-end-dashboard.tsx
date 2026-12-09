"use client";

import Link from "next/link";
import { useCallback, useEffect, useMemo, useState } from "react";
import type { SessionUser } from "@/lib/api/auth";
import { yearEndApi } from "@/lib/api/period-end";
import {
  canWrite,
  type YearEndDashboardItem,
  type YearEndDashboardResponse,
  rupiah,
  staleLabel,
  tanggal,
  waktu,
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

export function YearEndDashboardPage() {
  return <PeriodEndPage loadingLabel="Memuat tutup tahun…">
    {user => <YearEndDashboard user={user} />}
  </PeriodEndPage>;
}

function YearEndDashboard({ user }: { user: SessionUser }) {
  const [data, setData] = useState<YearEndDashboardResponse | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [year, setYear] = useState("");
  const [search, setSearch] = useState("");

  const load = useCallback(async () => {
    setLoading(true); setError("");
    try {
      setData(await yearEndApi.dashboard({ year: year ? Number(year) : null, search: search.trim() || undefined }));
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Dashboard tutup tahun gagal dimuat.");
    } finally {
      setLoading(false);
    }
  }, [search, year]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  const stats = useMemo(() => {
    const rows = data?.items ?? [];
    return {
      total: rows.length,
      closed: rows.filter(x => x.isClosed).length,
      active: rows.filter(x => x.hasActiveClosing).length,
      profit: rows.reduce((sum, item) => sum + item.profit.netProfit, 0),
    };
  }, [data]);

  const nowYear = new Date().getFullYear();
  const years = Array.from({ length: 4 }, (_, index) => nowYear - 1 + index);

  return <section>
    <PeriodEndNav active="year-end" />
    <PageTitle
      eyebrow="Phase 10 · tutup tahun"
      title="Tutup tahun fiskal"
      description="Tutup tahun terpisah dari tutup bulanan. Hanya di sini akun pendapatan dan beban ditutup ke akun laba ditahan yang dikonfigurasi, dengan satu jurnal penutup yang seimbang."
      actions={canWrite(user) ? <Link href="/period-end/history" className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Riwayat penutupan</Link> : null}
    />
    <ErrorNotice message={error} />

    <section className={`mb-5 rounded-xl border p-4 ${data?.setting.isConfigured ? "border-emerald-200 bg-emerald-50" : "border-amber-300 bg-amber-50"}`}>
      <p className="text-sm font-semibold text-slate-900">Akun penutup laba ditahan</p>
      {data?.setting.isConfigured
        ? <p className="mt-1 text-sm text-slate-700"><strong>{data.setting.accountCode} — {data.setting.accountName}</strong> · konfigurasi aktif divalidasi backend.</p>
        : <p className="mt-1 text-sm text-slate-700">{data?.setting.error ?? "Belum dikonfigurasi. Administrator harus memilih akun Equity yang aktif dan bukan header sebelum tutup tahun."}</p>}
      {!data?.setting.isConfigured && canWrite(user) ? <p className="mt-2 text-xs text-slate-600">Buka detail tahun fiskal untuk mengatur akun penutup.</p> : null}
    </section>

    <div className="mb-5 grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
      <SummaryCard label="Tahun fiskal" value={String(stats.total)} note="Sesuai filter" />
      <SummaryCard label="Ditutup" value={String(stats.closed)} tone="emerald" />
      <SummaryCard label="Penutupan aktif" value={String(stats.active)} tone="teal" />
      <SummaryCard label="Akumulasi laba/rugi" value={rupiah(stats.profit)} note="Tidak termasuk jurnal penutup" tone={stats.profit >= 0 ? "emerald" : "rose"} />
    </div>

    <div className="mb-4 flex flex-wrap gap-2 rounded-xl border border-slate-200 bg-white p-4">
      <input aria-label="Cari tahun fiskal" value={search} onChange={event => setSearch(event.target.value)} placeholder="Cari nama tahun fiskal" className="min-w-56 flex-1 rounded-lg border px-3 py-2 text-sm" />
      <select aria-label="Filter tahun" value={year} onChange={event => setYear(event.target.value)} className="rounded-lg border px-3 py-2 text-sm">
        <option value="">Semua tahun</option>
        {years.map(value => <option key={value} value={value}>{value}</option>)}
      </select>
    </div>

    {loading && !data ? <p className="rounded-xl border bg-white p-8 text-center text-slate-500">Memuat tahun fiskal…</p> : <div className="overflow-x-auto rounded-xl border border-slate-200 bg-white shadow-sm">
      <table className="w-full min-w-[980px] text-left text-sm">
        <thead className="border-b bg-slate-50 text-xs text-slate-500"><tr>
          <th className="p-3">Tahun fiskal</th><th className="p-3">Fiscal Period</th><th className="p-3">Workflow</th><th className="p-3">Laba/rugi</th><th className="p-3">Validasi</th><th className="p-3">Penutupan</th><th className="p-3">Aksi</th>
        </tr></thead>
        <tbody className="divide-y">
          {(data?.items ?? []).map(item => <YearEndRow key={item.period.id} item={item} />)}
          {data?.items.length === 0 ? <tr><td colSpan={7} className="p-10 text-center text-slate-500">Tidak ada tahun fiskal yang cocok.</td></tr> : null}
        </tbody>
      </table>
    </div>}
    <p className="mt-3 text-xs text-slate-500">{staleLabel}</p>
  </section>;
}

function YearEndRow({ item }: { item: YearEndDashboardItem }) {
  return <tr className="hover:bg-slate-50">
    <td className="p-3"><Link href={`/year-end/${item.period.id}`} className="font-semibold text-teal-800">{item.period.name}</Link><p className="mt-1 text-xs text-slate-500">{tanggal(item.period.startDate)} – {tanggal(item.period.endDate)}</p></td>
    <td className="p-3"><span className={`rounded-full px-2 py-1 text-xs font-semibold ${item.isClosed ? "bg-slate-100 text-slate-700" : "bg-emerald-50 text-emerald-800"}`}>{item.isClosed ? "Closed" : "Open"}</span></td>
    <td className="p-3"><WorkflowBadge status={item.workflowStatus} /></td>
    <td className={`p-3 font-mono text-xs font-semibold ${item.profit.netProfit >= 0 ? "text-emerald-800" : "text-rose-800"}`}>{rupiah(item.profit.netProfit)}<p className="mt-1 font-sans text-[11px] font-normal text-slate-500">Pendapatan {rupiah(item.profit.revenue)} · Beban {rupiah(item.profit.expense)}</p></td>
    <td className="p-3"><div className="flex flex-wrap items-center gap-1">{item.lastValidationOverall ? <ValidationBadge status={item.lastValidationOverall} /> : <span className="text-xs text-slate-500">Belum ada</span>}{item.isValidationStale ? <span className="rounded-full bg-amber-100 px-2 py-1 text-[11px] font-bold text-amber-900">Basi</span> : null}</div></td>
    <td className="p-3 text-xs text-slate-600">{item.hasActiveClosing ? <><p className="font-semibold text-emerald-700">Penutupan aktif</p><p>{waktu(item.closedAt)}</p></> : "Belum ditutup"}</td>
    <td className="p-3"><Link href={`/year-end/${item.period.id}`} className="rounded-lg border border-slate-300 px-3 py-1.5 text-xs font-semibold text-slate-700">Buka</Link></td>
  </tr>;
}
