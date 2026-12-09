"use client";

import Link from "next/link";
import { useCallback, useEffect, useMemo, useState } from "react";
import { adminApi, type SessionUser } from "@/lib/api/auth";
import { rupiah, tanggal } from "@/components/journal/journal-types";
import {
  type DepreciationBatchPostResult,
  type FixedAssetSchedule,
  type FixedAssetScheduleList,
  scheduleStatusLabel,
} from "./fixed-asset-types";
import { EmptyRow, FaError, FaNotice, FixedAssetNav, StatCard, canWriteAssets } from "./fixed-asset-ui";

export function DepreciationPanel({ user }: { user: SessionUser }) {
  const now = new Date();
  const canWrite = canWriteAssets(user);
  const [year, setYear] = useState(String(now.getFullYear()));
  const [month, setMonth] = useState(String(now.getMonth() + 1));
  const [status, setStatus] = useState("");
  const [data, setData] = useState<FixedAssetScheduleList | null>(null);
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const load = useCallback(async () => {
    try {
      setError("");
      const params = new URLSearchParams();
      if (year) params.set("year", year);
      if (month) params.set("month", month);
      if (status) params.set("status", status);
      const result = await adminApi<FixedAssetScheduleList>(`fixed-assets/depreciation?${params.toString()}`);
      setData(result);
      setSelected(current => {
        const valid = new Set(result.items.filter(item => item.status === "Unposted").map(item => item.id));
        return new Set([...current].filter(id => valid.has(id)));
      });
      setLoading(false);
    } catch (cause) {
      setLoading(false);
      setError(cause instanceof Error ? cause.message : "Gagal memuat jadwal penyusutan.");
    }
  }, [month, status, year]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  const unposted = useMemo(() => data?.items.filter(item => item.status === "Unposted") ?? [], [data]);
  const selectedAmount = useMemo(() => unposted.filter(item => selected.has(item.id))
    .reduce((sum, item) => sum + item.depreciationAmount, 0), [selected, unposted]);

  function toggle(id: string) {
    setSelected(current => {
      const next = new Set(current);
      if (next.has(id)) next.delete(id); else next.add(id);
      return next;
    });
  }

  function toggleAll() {
    setSelected(current => current.size === unposted.length
      ? new Set() : new Set(unposted.map(item => item.id)));
  }

  async function post(ids: string[] | null) {
    if (!year || !month) { setError("Tahun dan bulan wajib diisi."); return; }
    setBusy(true);
    setError("");
    setNotice("");
    try {
      const result = await adminApi<DepreciationBatchPostResult>("fixed-assets/depreciation/post", {
        method: "POST",
        body: { year: Number(year), month: Number(month), scheduleIds: ids },
      });
      setNotice(`${result.posted.length} jadwal diposting · total ${rupiah(result.totalAmount)}.`);
      setSelected(new Set());
      await load();
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Posting penyusutan gagal.");
    } finally {
      setBusy(false);
    }
  }

  return <div>
    <FixedAssetNav active="depreciation" />
    <div className="mb-5">
      <h1 className="text-2xl font-semibold text-slate-900">Penyusutan aset</h1>
      <p className="mt-1 max-w-3xl text-sm text-slate-600">
        Jadwal dibuat otomatis saat kapitalisasi. Posting membuat tepat satu jurnal debit beban
        penyusutan / kredit akumulasi per aset, dengan klaim optimistis anti-duplikasi.
      </p>
    </div>

    <FaError message={error} />
    <FaNotice message={notice} />

    {data ? <section className="mb-5 grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
      <StatCard label="Total jadwal" value={String(data.items.length)} note={`${data.postedCount} terposting · ${data.unpostedCount} tertunda`} />
      <StatCard label="Nilai jadwal" value={rupiah(data.totalDepreciation)} />
      <StatCard label="Periode" value={`${year || "—"}-${month ? String(month).padStart(2, "0") : "—"}`} />
      <StatCard label="Dipilih" value={rupiah(selectedAmount)} note={`${selected.size} jadwal`} tone="teal" />
    </section> : null}

    <section className="mb-4 grid gap-3 rounded-xl border border-slate-200 bg-white p-4 shadow-sm md:grid-cols-2 xl:grid-cols-4">
      <label className="grid gap-1 text-xs font-semibold uppercase tracking-wide text-slate-500">Tahun
        <input type="number" min="1900" max="9998" value={year} onChange={event => { setYear(event.target.value); setSelected(new Set()); }}
          className="rounded-lg border border-slate-300 px-3 py-2 text-sm font-normal text-slate-900" />
      </label>
      <label className="grid gap-1 text-xs font-semibold uppercase tracking-wide text-slate-500">Bulan
        <select value={month} onChange={event => { setMonth(event.target.value); setSelected(new Set()); }}
          className="rounded-lg border border-slate-300 px-3 py-2 text-sm font-normal text-slate-900">
          {Array.from({ length: 12 }, (_, index) => index + 1).map(value =>
            <option key={value} value={value}>{value}</option>)}
        </select>
      </label>
      <label className="grid gap-1 text-xs font-semibold uppercase tracking-wide text-slate-500">Status
        <select value={status} onChange={event => setStatus(event.target.value)}
          className="rounded-lg border border-slate-300 px-3 py-2 text-sm font-normal text-slate-900">
          <option value="">Semua</option>
          <option value="Unposted">Belum diposting</option>
          <option value="Posted">Terposting</option>
        </select>
      </label>
      <div className="flex flex-wrap items-end gap-2">
        {canWrite ? <>
          <button type="button" disabled={busy || selected.size === 0} onClick={() => void post([...selected])}
            className="rounded-lg bg-teal-800 px-3 py-2 text-sm font-semibold text-white disabled:opacity-40">
            Posting terpilih
          </button>
          <button type="button" disabled={busy || unposted.length === 0} onClick={() => void post(null)}
            className="rounded-lg border border-slate-300 px-3 py-2 text-sm font-semibold text-slate-700 disabled:opacity-40">
            Posting semua
          </button>
        </> : <p className="text-sm text-slate-500">Mode lihat saja.</p>}
      </div>
    </section>

    <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
      <div className="overflow-x-auto">
        <table className="w-full min-w-[1040px] text-left text-sm">
          <thead className="border-b border-slate-200 bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
            <tr>
              {canWrite ? <th className="px-4 py-3">
                <input type="checkbox" aria-label="Pilih semua jadwal belum diposting"
                  checked={unposted.length > 0 && selected.size === unposted.length}
                  onChange={toggleAll} disabled={unposted.length === 0} />
              </th> : null}
              <th className="px-4 py-3">Aset</th>
              <th className="px-4 py-3">Periode</th>
              <th className="px-4 py-3 text-right">Nilai awal</th>
              <th className="px-4 py-3 text-right">Penyusutan</th>
              <th className="px-4 py-3 text-right">Akumulasi</th>
              <th className="px-4 py-3 text-right">Nilai akhir</th>
              <th className="px-4 py-3">Status</th>
              <th className="px-4 py-3">Jurnal</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {loading ? <EmptyRow colSpan={canWrite ? 9 : 8}>Memuat jadwal…</EmptyRow>
              : data && data.items.length > 0 ? data.items.map(schedule => <ScheduleRow key={schedule.id}
                schedule={schedule} canWrite={canWrite} selected={selected.has(schedule.id)} toggle={toggle} />)
              : <EmptyRow colSpan={canWrite ? 9 : 8}>Tidak ada jadwal untuk filter ini.</EmptyRow>}
          </tbody>
        </table>
      </div>
    </section>
  </div>;
}

function ScheduleRow({ schedule, canWrite, selected, toggle }: {
  schedule: FixedAssetSchedule;
  canWrite: boolean;
  selected: boolean;
  toggle: (id: string) => void;
}) {
  return <tr className="hover:bg-slate-50">
    {canWrite ? <td className="px-4 py-3">
      {schedule.status === "Unposted" ? <input type="checkbox" checked={selected} onChange={() => toggle(schedule.id)}
        aria-label={`Pilih ${schedule.assetCode} ${schedule.periodYear}-${schedule.periodMonth}`} /> : null}
    </td> : null}
    <td className="px-4 py-3">
      <Link href={`/fixed-assets/${schedule.assetId}`}
        className="font-semibold text-slate-900 underline-offset-2 hover:underline">{schedule.assetCode}</Link>
      <p className="text-slate-700">{schedule.assetName}</p>
      <p className="text-xs text-slate-500">{schedule.categoryCode} · {schedule.categoryName}</p>
    </td>
    <td className="px-4 py-3 text-slate-700">{schedule.periodYear}-{String(schedule.periodMonth).padStart(2, "0")}
      <p className="text-xs text-slate-500">{tanggal(schedule.periodDate)}</p></td>
    <td className="px-4 py-3 text-right text-slate-700">{rupiah(schedule.openingBookValue)}</td>
    <td className="px-4 py-3 text-right font-medium text-slate-900">{rupiah(schedule.depreciationAmount)}</td>
    <td className="px-4 py-3 text-right text-slate-700">{rupiah(schedule.accumulatedDepreciation)}</td>
    <td className="px-4 py-3 text-right text-slate-700">{rupiah(schedule.closingBookValue)}</td>
    <td className="px-4 py-3"><span className={`inline-flex rounded-full px-2 py-1 text-xs font-medium ${schedule.status === "Posted" ? "bg-emerald-50 text-emerald-800" : "bg-slate-100 text-slate-600"}`}>
      {scheduleStatusLabel(schedule.status)}
    </span></td>
    <td className="px-4 py-3">{schedule.journalEntryId ? <Link href={`/accounting/general-journal/${schedule.journalEntryId}`}
      className="font-medium text-teal-800 underline-offset-2 hover:underline">{schedule.journalNumber}</Link>
      : <span className="text-slate-400">—</span>}</td>
  </tr>;
}
