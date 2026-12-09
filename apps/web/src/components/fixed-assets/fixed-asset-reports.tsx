"use client";

import Link from "next/link";
import { useCallback, useEffect, useState } from "react";
import { adminApi, type SessionUser } from "@/lib/api/auth";
import { rupiah, tanggal } from "@/components/journal/journal-types";
import {
  type AssetDisposalReport,
  type AssetMovementReport,
  type AssetMovementRow,
  type DepreciationReport,
  type DepreciationReportRow,
  type FixedAssetCategory,
  type FixedAssetListItem,
  type FixedAssetList,
  type FixedAssetRegisterReport,
  type FixedAssetRegisterRow,
  type FixedAssetStatus,
  disposalTypeLabel,
  gainLossLabel,
} from "./fixed-asset-types";
import { EmptyRow, FaError, FixedAssetNav, StatCard, StatusBadge } from "./fixed-asset-ui";

type CategoryList = { items: FixedAssetCategory[]; total: number };

const statusOptions: FixedAssetStatus[] = ["Active", "FullyDepreciated", "Disposed"];

export function FixedAssetRegisterReportPanel({ user }: { user: SessionUser }) {
  const [asOfDate, setAsOfDate] = useState(today());
  const [categoryId, setCategoryId] = useState("");
  const [status, setStatus] = useState("");
  const [categories, setCategories] = useState<FixedAssetCategory[]>([]);
  const [report, setReport] = useState<FixedAssetRegisterReport | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  useEffect(() => {
    let active = true;
    void adminApi<CategoryList>("fixed-assets/categories?active=true&page=1&pageSize=100")
      .then(data => { if (active) setCategories(data.items); })
      .catch(() => { /* daftar kategori hanya pelengkap filter */ });
    return () => { active = false; };
  }, []);

  const load = useCallback(async () => {
    try {
      setError("");
      const params = new URLSearchParams({ asOfDate });
      if (categoryId) params.set("categoryId", categoryId);
      if (status) params.set("status", status);
      setReport(await adminApi<FixedAssetRegisterReport>(`reports/fixed-assets?${params.toString()}`));
      setLoading(false);
    } catch (cause) {
      setLoading(false);
      setError(cause instanceof Error ? cause.message : "Gagal memuat laporan register aset.");
    }
  }, [asOfDate, categoryId, status]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  return <ReportPage active="report-register" title="Laporan register aset"
    description="Posisi aset terkapitalisasi pada tanggal tertentu, termasuk akumulasi dari jadwal yang sudah diposting.">
    <FaError message={error} />
    <ReportFilters>
      <Field label="Per tanggal">
        <input type="date" value={asOfDate} onChange={event => setAsOfDate(event.target.value)} className={inputClass} />
      </Field>
      <Field label="Kategori">
        <select value={categoryId} onChange={event => setCategoryId(event.target.value)} className={inputClass}>
          <option value="">Semua kategori</option>
          {categories.map(category => <option key={category.id} value={category.id}>{category.categoryCode} — {category.categoryName}</option>)}
        </select>
      </Field>
      <Field label="Status">
        <select value={status} onChange={event => setStatus(event.target.value)} className={inputClass}>
          <option value="">Semua status</option>
          {statusOptions.map(item => <option key={item} value={item}>{item}</option>)}
        </select>
      </Field>
    </ReportFilters>
    {report ? <section className="mb-4 grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
      <StatCard label="Jumlah aset" value={String(report.totals.assetCount)} note={tanggal(report.asOfDate)} />
      <StatCard label="Harga perolehan" value={rupiah(report.totals.acquisitionCost)} />
      <StatCard label="Akumulasi" value={rupiah(report.totals.accumulatedDepreciation)} tone="amber" />
      <StatCard label="Nilai buku" value={rupiah(report.totals.netBookValue)} tone="teal" />
    </section> : null}
    <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
      <div className="overflow-x-auto">
        <table className="w-full min-w-[1120px] text-left text-sm">
          <thead className="border-b border-slate-200 bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
            <tr>
              <th className="px-4 py-3">Aset</th>
              <th className="px-4 py-3">Kategori</th>
              <th className="px-4 py-3">Perolehan</th>
              <th className="px-4 py-3">Kapitalisasi</th>
              <th className="px-4 py-3 text-right">Harga</th>
              <th className="px-4 py-3 text-right">Residu</th>
              <th className="px-4 py-3 text-right">Akumulasi</th>
              <th className="px-4 py-3 text-right">Nilai buku</th>
              <th className="px-4 py-3">Umur</th>
              <th className="px-4 py-3">Status</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {loading ? <EmptyRow colSpan={10}>Memuat register…</EmptyRow>
              : report && report.items.length > 0 ? report.items.map(row => <RegisterRow key={row.assetId} row={row} />)
              : <EmptyRow colSpan={10}>Tidak ada aset terkapitalisasi pada filter ini.</EmptyRow>}
          </tbody>
        </table>
      </div>
    </section>
    <p className="mt-3 text-xs text-slate-500">Akun ini hanya membaca data. Perubahan status dan disposal dilakukan dari halaman detail aset oleh pengguna berwenang.</p>
    <span className="sr-only">{user.roles.join(", ")}</span>
  </ReportPage>;
}

function RegisterRow({ row }: { row: FixedAssetRegisterRow }) {
  return <tr className="hover:bg-slate-50">
    <td className="px-4 py-3">
      <Link href={`/fixed-assets/${row.assetId}`} className="font-semibold text-slate-900 hover:underline">{row.assetCode}</Link>
      <p className="text-slate-700">{row.assetName}</p>
      {row.location ? <p className="text-xs text-slate-500">{row.location}</p> : null}
    </td>
    <td className="px-4 py-3 text-slate-700">{row.categoryCode}<p className="text-xs text-slate-500">{row.categoryName}</p></td>
    <td className="px-4 py-3 text-slate-700">{tanggal(row.acquisitionDate)}</td>
    <td className="px-4 py-3 text-slate-700">{row.capitalizationDate ? tanggal(row.capitalizationDate) : "—"}</td>
    <td className="px-4 py-3 text-right text-slate-800">{rupiah(row.acquisitionCost)}</td>
    <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.residualValue)}</td>
    <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.accumulatedDepreciation)}</td>
    <td className="px-4 py-3 text-right font-semibold text-slate-900">{rupiah(row.netBookValue)}</td>
    <td className="px-4 py-3 text-slate-700">{row.usefulLifeMonths} bln</td>
    <td className="px-4 py-3"><StatusBadge status={row.status} /></td>
  </tr>;
}

export function DepreciationReportPanel({ user }: { user: SessionUser }) {
  const now = new Date();
  const [startDate, setStartDate] = useState(`${now.getFullYear()}-01-01`);
  const [endDate, setEndDate] = useState(today());
  const [categoryId, setCategoryId] = useState("");
  const [assetId, setAssetId] = useState("");
  const [categories, setCategories] = useState<FixedAssetCategory[]>([]);
  const [assets, setAssets] = useState<FixedAssetListItem[]>([]);
  const [report, setReport] = useState<DepreciationReport | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  useEffect(() => {
    let active = true;
    void Promise.all([
      adminApi<CategoryList>("fixed-assets/categories?active=true&page=1&pageSize=100"),
      adminApi<FixedAssetList>("fixed-assets?page=1&pageSize=100"),
    ]).then(([categoryData, assetData]) => {
      if (!active) return;
      setCategories(categoryData.items);
      setAssets(assetData.items);
    }).catch(() => { /* filter pelengkap */ });
    return () => { active = false; };
  }, []);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      setError("");
      const params = new URLSearchParams({ startDate, endDate });
      if (categoryId) params.set("categoryId", categoryId);
      if (assetId) params.set("assetId", assetId);
      setReport(await adminApi<DepreciationReport>(`reports/depreciation?${params.toString()}`));
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Gagal memuat laporan penyusutan.");
    } finally {
      setLoading(false);
    }
  }, [assetId, categoryId, endDate, startDate]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  return <ReportPage active="report-depreciation" title="Laporan penyusutan"
    description="Jadwal penyusutan per periode, termasuk yang belum diposting. Nilai posted dipakai untuk laporan akuntansi.">
    <FaError message={error} />
    <ReportFilters>
      <Field label="Dari tanggal">
        <input type="date" value={startDate} onChange={event => setStartDate(event.target.value)} className={inputClass} />
      </Field>
      <Field label="Sampai tanggal">
        <input type="date" value={endDate} onChange={event => setEndDate(event.target.value)} className={inputClass} />
      </Field>
      <Field label="Kategori">
        <select value={categoryId} onChange={event => setCategoryId(event.target.value)} className={inputClass}>
          <option value="">Semua kategori</option>
          {categories.map(category => <option key={category.id} value={category.id}>{category.categoryCode} — {category.categoryName}</option>)}
        </select>
      </Field>
      <Field label="Aset">
        <select value={assetId} onChange={event => setAssetId(event.target.value)} className={inputClass}>
          <option value="">Semua aset</option>
          {assets.map(asset => <option key={asset.id} value={asset.id}>{asset.assetCode} — {asset.assetName}</option>)}
        </select>
      </Field>
    </ReportFilters>
    {report ? <section className="mb-4 grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
      <StatCard label="Jadwal" value={String(report.totals.scheduleCount)}
        note={`${report.totals.postedCount} posted · ${report.totals.unpostedCount} belum`} />
      <StatCard label="Nilai dijadwalkan" value={rupiah(report.totals.scheduledDepreciation)} />
      <StatCard label="Nilai terposting" value={rupiah(report.totals.postedDepreciation)} tone="teal" />
      <StatCard label="Periode" value={`${tanggal(report.startDate)} — ${tanggal(report.endDate)}`} />
    </section> : null}
    <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
      <div className="overflow-x-auto">
        <table className="w-full min-w-[1080px] text-left text-sm">
          <thead className="border-b border-slate-200 bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
            <tr>
              <th className="px-4 py-3">Periode</th>
              <th className="px-4 py-3">Aset</th>
              <th className="px-4 py-3 text-right">Nilai awal</th>
              <th className="px-4 py-3 text-right">Penyusutan</th>
              <th className="px-4 py-3 text-right">Akumulasi</th>
              <th className="px-4 py-3 text-right">Nilai akhir</th>
              <th className="px-4 py-3">Status</th>
              <th className="px-4 py-3">Jurnal</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {loading ? <EmptyRow colSpan={8}>Memuat laporan…</EmptyRow>
              : report && report.items.length > 0 ? report.items.map(row => <DepreciationRow key={row.scheduleId} row={row} />)
              : <EmptyRow colSpan={8}>Tidak ada jadwal pada rentang tanggal ini.</EmptyRow>}
          </tbody>
        </table>
      </div>
    </section>
    <span className="sr-only">{user.roles.join(", ")}</span>
  </ReportPage>;
}

function DepreciationRow({ row }: { row: DepreciationReportRow }) {
  return <tr className="hover:bg-slate-50">
    <td className="px-4 py-3 font-medium text-slate-800">{row.periodYear}-{String(row.periodMonth).padStart(2, "0")}
      <p className="text-xs text-slate-500">{tanggal(row.periodDate)}</p></td>
    <td className="px-4 py-3">
      <Link href={`/fixed-assets/${row.assetId}`} className="font-semibold text-slate-900 hover:underline">{row.assetCode}</Link>
      <p className="text-slate-700">{row.assetName}</p>
      <p className="text-xs text-slate-500">{row.categoryCode} · {row.categoryName}</p>
    </td>
    <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.openingBookValue)}</td>
    <td className="px-4 py-3 text-right font-medium text-slate-900">{rupiah(row.depreciationAmount)}</td>
    <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.accumulatedDepreciation)}</td>
    <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.closingBookValue)}</td>
    <td className="px-4 py-3"><span className={`inline-flex rounded-full px-2 py-1 text-xs font-medium ${row.status === "Posted" ? "bg-emerald-50 text-emerald-800" : "bg-slate-100 text-slate-600"}`}>
      {row.status === "Posted" ? "Terposting" : "Belum diposting"}
    </span></td>
    <td className="px-4 py-3">{row.journalEntryId ? <Link href={`/accounting/general-journal/${row.journalEntryId}`}
      className="font-medium text-teal-800 hover:underline">{row.journalNumber}</Link> : <span className="text-slate-400">—</span>}</td>
  </tr>;
}

export function AssetMovementReportPanel({ user }: { user: SessionUser }) {
  const now = new Date();
  const [startDate, setStartDate] = useState(`${now.getFullYear()}-01-01`);
  const [endDate, setEndDate] = useState(today());
  const [categoryId, setCategoryId] = useState("");
  const [categories, setCategories] = useState<FixedAssetCategory[]>([]);
  const [report, setReport] = useState<AssetMovementReport | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  useEffect(() => {
    let active = true;
    void adminApi<CategoryList>("fixed-assets/categories?active=true&page=1&pageSize=100")
      .then(data => { if (active) setCategories(data.items); })
      .catch(() => { /* filter pelengkap */ });
    return () => { active = false; };
  }, []);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      setError("");
      const params = new URLSearchParams({ startDate, endDate });
      if (categoryId) params.set("categoryId", categoryId);
      setReport(await adminApi<AssetMovementReport>(`reports/asset-movements?${params.toString()}`));
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Gagal memuat laporan mutasi aset.");
    } finally {
      setLoading(false);
    }
  }, [categoryId, endDate, startDate]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  return <ReportPage active="report-movements" title="Mutasi aset tetap"
    description="Perubahan harga perolehan, akumulasi penyusutan, dan pelepasan per kategori dalam satu periode.">
    <FaError message={error} />
    <ReportFilters>
      <Field label="Dari tanggal">
        <input type="date" value={startDate} onChange={event => setStartDate(event.target.value)} className={inputClass} />
      </Field>
      <Field label="Sampai tanggal">
        <input type="date" value={endDate} onChange={event => setEndDate(event.target.value)} className={inputClass} />
      </Field>
      <Field label="Kategori">
        <select value={categoryId} onChange={event => setCategoryId(event.target.value)} className={inputClass}>
          <option value="">Semua kategori</option>
          {categories.map(category => <option key={category.id} value={category.id}>{category.categoryCode} — {category.categoryName}</option>)}
        </select>
      </Field>
    </ReportFilters>
    {report ? <section className="mb-4 grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
      <StatCard label="Harga awal" value={rupiah(report.totals.openingCost)}
        note={`+ ${rupiah(report.totals.additions)} · − ${rupiah(report.totals.disposals)}`} />
      <StatCard label="Harga akhir" value={rupiah(report.totals.closingCost)} />
      <StatCard label="Penyusutan periode" value={rupiah(report.totals.depreciation)}
        note={`Dihapus ${rupiah(report.totals.depreciationRemoved)}`} tone="amber" />
      <StatCard label="Nilai buku akhir" value={rupiah(report.totals.netBookValue)} tone="teal" />
    </section> : null}
    <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
      <div className="overflow-x-auto">
        <table className="w-full min-w-[1100px] text-left text-sm">
          <thead className="border-b border-slate-200 bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
            <tr>
              <th className="px-4 py-3">Kategori</th>
              <th className="px-4 py-3 text-right">Harga awal</th>
              <th className="px-4 py-3 text-right">Penambahan</th>
              <th className="px-4 py-3 text-right">Pelepasan</th>
              <th className="px-4 py-3 text-right">Harga akhir</th>
              <th className="px-4 py-3 text-right">Akum. awal</th>
              <th className="px-4 py-3 text-right">Penyusutan</th>
              <th className="px-4 py-3 text-right">Akum. dihapus</th>
              <th className="px-4 py-3 text-right">Akum. akhir</th>
              <th className="px-4 py-3 text-right">Nilai buku</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {loading ? <EmptyRow colSpan={10}>Memuat mutasi…</EmptyRow>
              : report && report.items.length > 0 ? report.items.map(row => <MovementRow key={row.categoryId} row={row} />)
              : <EmptyRow colSpan={10}>Tidak ada mutasi pada rentang ini.</EmptyRow>}
          </tbody>
        </table>
      </div>
    </section>
    <span className="sr-only">{user.roles.join(", ")}</span>
  </ReportPage>;
}

function MovementRow({ row }: { row: AssetMovementRow }) {
  return <tr className="hover:bg-slate-50">
    <td className="px-4 py-3"><p className="font-mono text-xs text-slate-500">{row.categoryCode}</p>
      <p className="font-semibold text-slate-900">{row.categoryName}</p></td>
    <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.openingCost)}</td>
    <td className="px-4 py-3 text-right text-emerald-700">{rupiah(row.additions)}</td>
    <td className="px-4 py-3 text-right text-rose-700">{rupiah(row.disposals)}</td>
    <td className="px-4 py-3 text-right font-medium text-slate-900">{rupiah(row.closingCost)}</td>
    <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.openingAccumulatedDepreciation)}</td>
    <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.depreciation)}</td>
    <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.depreciationRemoved)}</td>
    <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.closingAccumulatedDepreciation)}</td>
    <td className="px-4 py-3 text-right font-semibold text-slate-900">{rupiah(row.netBookValue)}</td>
  </tr>;
}

export function AssetDisposalReportPanel({ user }: { user: SessionUser }) {
  const now = new Date();
  const [startDate, setStartDate] = useState(`${now.getFullYear()}-01-01`);
  const [endDate, setEndDate] = useState(today());
  const [categoryId, setCategoryId] = useState("");
  const [categories, setCategories] = useState<FixedAssetCategory[]>([]);
  const [report, setReport] = useState<AssetDisposalReport | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  useEffect(() => {
    let active = true;
    void adminApi<CategoryList>("fixed-assets/categories?active=true&page=1&pageSize=100")
      .then(data => { if (active) setCategories(data.items); })
      .catch(() => { /* filter pelengkap */ });
    return () => { active = false; };
  }, []);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      setError("");
      const params = new URLSearchParams({ startDate, endDate });
      if (categoryId) params.set("categoryId", categoryId);
      setReport(await adminApi<AssetDisposalReport>(`reports/asset-disposals?${params.toString()}`));
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Gagal memuat laporan pelepasan aset.");
    } finally {
      setLoading(false);
    }
  }, [categoryId, endDate, startDate]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  return <ReportPage active="report-disposals" title="Laporan pelepasan aset"
    description="Proceeds, nilai buku, dan gain/loss seluruh pelepasan pada periode. Setiap baris tertaut ke jurnal disposal.">
    <FaError message={error} />
    <ReportFilters>
      <Field label="Dari tanggal">
        <input type="date" value={startDate} onChange={event => setStartDate(event.target.value)} className={inputClass} />
      </Field>
      <Field label="Sampai tanggal">
        <input type="date" value={endDate} onChange={event => setEndDate(event.target.value)} className={inputClass} />
      </Field>
      <Field label="Kategori">
        <select value={categoryId} onChange={event => setCategoryId(event.target.value)} className={inputClass}>
          <option value="">Semua kategori</option>
          {categories.map(category => <option key={category.id} value={category.id}>{category.categoryCode} — {category.categoryName}</option>)}
        </select>
      </Field>
    </ReportFilters>
    {report ? <section className="mb-4 grid gap-3 sm:grid-cols-3">
      <StatCard label="Jumlah pelepasan" value={String(report.count)} />
      <StatCard label="Total proceeds" value={rupiah(report.totalProceeds)} tone="teal" />
      <StatCard label="Total gain/loss" value={rupiah(report.totalGainLoss)}
        tone={report.totalGainLoss < 0 ? "rose" : "slate"} />
    </section> : null}
    <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
      <div className="overflow-x-auto">
        <table className="w-full min-w-[1040px] text-left text-sm">
          <thead className="border-b border-slate-200 bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
            <tr>
              <th className="px-4 py-3">Aset</th>
              <th className="px-4 py-3">Tanggal</th>
              <th className="px-4 py-3">Tipe</th>
              <th className="px-4 py-3 text-right">Proceeds</th>
              <th className="px-4 py-3 text-right">Akumulasi</th>
              <th className="px-4 py-3 text-right">Nilai buku</th>
              <th className="px-4 py-3 text-right">Gain/loss</th>
              <th className="px-4 py-3">Jurnal</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {loading ? <EmptyRow colSpan={8}>Memuat laporan…</EmptyRow>
              : report && report.items.length > 0 ? report.items.map(row => <tr key={row.id} className="hover:bg-slate-50">
                <td className="px-4 py-3">
                  <Link href={`/fixed-assets/${row.assetId}`} className="font-semibold text-slate-900 hover:underline">{row.assetCode}</Link>
                  <p className="text-slate-700">{row.assetName}</p>
                  <p className="text-xs text-slate-500">{row.categoryCode} · {row.categoryName}</p>
                </td>
                <td className="px-4 py-3 text-slate-700">{tanggal(row.disposalDate)}</td>
                <td className="px-4 py-3 text-slate-700">{disposalTypeLabel(row.disposalType)}</td>
                <td className="px-4 py-3 text-right text-slate-800">{rupiah(row.proceeds)}</td>
                <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.accumulatedDepreciation)}</td>
                <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.netBookValue)}</td>
                <td className={`px-4 py-3 text-right font-semibold ${row.gainLoss < 0 ? "text-rose-700" : row.gainLoss > 0 ? "text-emerald-700" : "text-slate-700"}`}>
                  {rupiah(row.gainLoss)}<p className="text-xs font-normal">{gainLossLabel(row.gainLoss)}</p>
                </td>
                <td className="px-4 py-3"><Link href={`/accounting/general-journal/${row.journalEntryId}`}
                  className="font-medium text-teal-800 hover:underline">{row.journalNumber}</Link></td>
              </tr>) : <EmptyRow colSpan={8}>Tidak ada pelepasan pada rentang ini.</EmptyRow>}
          </tbody>
        </table>
      </div>
    </section>
    <span className="sr-only">{user.roles.join(", ")}</span>
  </ReportPage>;
}

const inputClass = "rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900";

function ReportPage({ active, title, description, children }: {
  active: string;
  title: string;
  description: string;
  children: React.ReactNode;
}) {
  return <div>
    <FixedAssetNav active={active} />
    <div className="mb-5">
      <h1 className="text-2xl font-semibold text-slate-900">{title}</h1>
      <p className="mt-1 max-w-3xl text-sm text-slate-600">{description}</p>
    </div>
    {children}
  </div>;
}

function ReportFilters({ children }: { children: React.ReactNode }) {
  return <section className="mb-4 grid gap-3 rounded-xl border border-slate-200 bg-white p-4 shadow-sm md:grid-cols-2 xl:grid-cols-4">
    {children}
  </section>;
}

function Field({ label, children }: { label: string; children: React.ReactNode }) {
  return <label className="grid gap-1 text-xs font-semibold uppercase tracking-wide text-slate-500">
    {label}{children}
  </label>;
}

function today(): string {
  const now = new Date();
  return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, "0")}-${String(now.getDate()).padStart(2, "0")}`;
}
