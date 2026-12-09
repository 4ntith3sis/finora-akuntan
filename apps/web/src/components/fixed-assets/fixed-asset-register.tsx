"use client";

import Link from "next/link";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { adminApi, type SessionUser } from "@/lib/api/auth";
import { rupiah, tanggal, type Paged } from "@/components/journal/journal-types";
import {
  type FixedAssetDashboard,
  type FixedAssetListItem,
  type FixedAssetList,
  type FixedAssetStatus,
  sourceLabel,
} from "./fixed-asset-types";
import {
  EmptyRow,
  FaError,
  FixedAssetNav,
  StatCard,
  StatusBadge,
  canWriteAssets,
} from "./fixed-asset-ui";

const statusOptions: FixedAssetStatus[] = ["Draft", "Active", "FullyDepreciated", "Disposed", "Reversed"];

export function FixedAssetRegisterPanel({ user }: { user: SessionUser }) {
  const canWrite = canWriteAssets(user);
  const [list, setList] = useState<FixedAssetList | null>(null);
  const [dashboard, setDashboard] = useState<FixedAssetDashboard | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [search, setSearch] = useState("");
  const [status, setStatus] = useState("");
  const [categoryId, setCategoryId] = useState("");
  const [sourceType, setSourceType] = useState("");
  const [page, setPage] = useState(1);
  const requestRef = useRef(0);

  const load = useCallback(async () => {
    const requestId = ++requestRef.current;
    const params = new URLSearchParams({ page: String(page), pageSize: "20" });
    if (search) params.set("search", search);
    if (status) params.set("status", status);
    if (categoryId) params.set("categoryId", categoryId);
    if (sourceType) params.set("sourceType", sourceType);
    try {
      setError("");
      const [assets, summary] = await Promise.all([
        adminApi<FixedAssetList>(`fixed-assets?${params.toString()}`),
        adminApi<FixedAssetDashboard>("fixed-assets/dashboard"),
      ]);
      if (requestId !== requestRef.current) return;
      setList(assets);
      setDashboard(summary);
    } catch (cause) {
      if (requestId !== requestRef.current) return;
      setError(cause instanceof Error ? cause.message : "Gagal memuat register aset tetap.");
    } finally {
      if (requestId === requestRef.current) setLoading(false);
    }
  }, [categoryId, page, search, sourceType, status]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  const totalPages = useMemo(() => list ? Math.max(1, Math.ceil(list.total / list.pageSize)) : 1, [list]);
  const categories = dashboard?.byCategory ?? [];

  function reset<T>(setter: (value: T) => void) {
    return (value: T) => { setter(value); setPage(1); };
  }

  return <div>
    <FixedAssetNav active="register" />
    <div className="mb-5 flex flex-wrap items-start justify-between gap-3">
      <div>
        <h1 className="text-2xl font-semibold text-slate-900">Aset tetap</h1>
        <p className="mt-1 max-w-3xl text-sm text-slate-600">
          Register aset, nilai buku, penyusutan straight-line, dan pelepasan. Aset Draft belum
          menyentuh GL sampai dikapitalisasi.
        </p>
      </div>
      {canWrite ? <Link href="/fixed-assets/new"
        className="rounded-lg bg-slate-900 px-4 py-2.5 text-sm font-semibold text-white hover:bg-slate-700">
        Tambah aset
      </Link> : null}
    </div>

    <FaError message={error} />

    {dashboard ? <section aria-label="Ringkasan aset tetap" className="mb-5 grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
      <StatCard label="Total aset" value={String(dashboard.totalAssets)}
        note={`${dashboard.activeCount} aktif · ${dashboard.draftCount} draft`} tone="teal" />
      <StatCard label="Harga perolehan" value={rupiah(dashboard.totalAcquisitionCost)}
        note="Aset terkapitalisasi, tanpa yang dibalik" />
      <StatCard label="Nilai buku" value={rupiah(dashboard.totalNetBookValue)}
        note={`Akumulasi ${rupiah(dashboard.totalAccumulatedDepreciation)}`} />
      <StatCard label="Penyusutan tertunda" value={String(dashboard.pendingDepreciationCount)}
        note={`${dashboard.pendingDepreciationThisMonthCount} untuk bulan ini`}
        tone={dashboard.pendingDepreciationCount > 0 ? "amber" : "slate"} />
    </section> : loading ? <p className="mb-5 text-sm text-slate-500">Memuat ringkasan…</p> : null}

    {categories.length > 0 ? <section className="mb-5 overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
      <div className="border-b border-slate-200 px-4 py-3">
        <h2 className="font-semibold text-slate-900">Ringkasan per kategori</h2>
      </div>
      <div className="overflow-x-auto">
        <table className="w-full min-w-[680px] text-left text-sm">
          <thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
            <tr>
              <th className="px-4 py-3">Kategori</th>
              <th className="px-4 py-3 text-right">Jumlah</th>
              <th className="px-4 py-3 text-right">Perolehan</th>
              <th className="px-4 py-3 text-right">Akumulasi</th>
              <th className="px-4 py-3 text-right">Nilai buku</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {categories.map(row => <tr key={row.categoryId}>
              <td className="px-4 py-3"><span className="font-mono text-xs text-slate-500">{row.categoryCode}</span>
                <p className="font-medium text-slate-900">{row.categoryName}</p></td>
              <td className="px-4 py-3 text-right text-slate-700">{row.assetCount}</td>
              <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.acquisitionCost)}</td>
              <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.accumulatedDepreciation)}</td>
              <td className="px-4 py-3 text-right font-medium text-slate-900">{rupiah(row.netBookValue)}</td>
            </tr>)}
          </tbody>
        </table>
      </div>
    </section> : null}

    <section className="mb-4 grid gap-3 rounded-xl border border-slate-200 bg-white p-4 shadow-sm md:grid-cols-2 xl:grid-cols-5">
      <input aria-label="Cari aset" value={search} onChange={event => reset(setSearch)(event.target.value)}
        placeholder="Cari kode, nama, lokasi, seri, faktur"
        className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900 xl:col-span-2" />
      <select aria-label="Filter kategori" value={categoryId} onChange={event => reset(setCategoryId)(event.target.value)}
        className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
        <option value="">Semua kategori</option>
        {categories.map(item => <option key={item.categoryId} value={item.categoryId}>
          {item.categoryCode} — {item.categoryName}
        </option>)}
      </select>
      <select aria-label="Filter status" value={status} onChange={event => reset(setStatus)(event.target.value)}
        className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
        <option value="">Semua status</option>
        {statusOptions.map(item => <option key={item} value={item}>{item}</option>)}
      </select>
      <select aria-label="Filter sumber" value={sourceType} onChange={event => reset(setSourceType)(event.target.value)}
        className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
        <option value="">Semua sumber</option>
        <option value="Manual">Manual</option>
        <option value="PurchaseInvoice">Faktur pembelian</option>
      </select>
    </section>

    <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
      <div className="overflow-x-auto">
        <table className="w-full min-w-[1050px] text-left text-sm">
          <thead className="border-b border-slate-200 bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
            <tr>
              <th className="px-4 py-3">Aset</th>
              <th className="px-4 py-3">Kategori</th>
              <th className="px-4 py-3">Perolehan</th>
              <th className="px-4 py-3 text-right">Harga</th>
              <th className="px-4 py-3 text-right">Akumulasi</th>
              <th className="px-4 py-3 text-right">Nilai buku</th>
              <th className="px-4 py-3">Status</th>
              <th className="px-4 py-3">Sumber</th>
              <th className="px-4 py-3">Jurnal</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {loading ? <EmptyRow colSpan={9}>Memuat aset tetap…</EmptyRow>
              : list && list.items.length > 0 ? list.items.map(row => <AssetRow key={row.id} row={row} />)
              : <EmptyRow colSpan={9}>Belum ada aset yang cocok dengan filter.</EmptyRow>}
          </tbody>
        </table>
      </div>
      <div className="flex flex-wrap items-center justify-between gap-3 border-t border-slate-200 px-4 py-3 text-sm text-slate-600">
        <span>{list ? `${list.total} aset · halaman ${list.page} dari ${totalPages}` : "—"}</span>
        <div className="flex gap-2">
          <button type="button" disabled={page <= 1} onClick={() => setPage(value => Math.max(1, value - 1))}
            className="rounded-lg border border-slate-300 px-3 py-2 font-medium disabled:opacity-40">Sebelumnya</button>
          <button type="button" disabled={page >= totalPages} onClick={() => setPage(value => value + 1)}
            className="rounded-lg border border-slate-300 px-3 py-2 font-medium disabled:opacity-40">Berikutnya</button>
        </div>
      </div>
    </section>
  </div>;
}

function AssetRow({ row }: { row: FixedAssetListItem }) {
  return <tr className="hover:bg-slate-50">
    <td className="px-4 py-3">
      <Link href={`/fixed-assets/${row.id}`}
        className="font-semibold text-slate-900 underline-offset-2 hover:underline">{row.assetCode}</Link>
      <p className="text-slate-700">{row.assetName}</p>
      {row.location ? <p className="text-xs text-slate-500">{row.location}</p> : null}
    </td>
    <td className="px-4 py-3 text-slate-700">{row.categoryCode}<p className="text-xs text-slate-500">{row.categoryName}</p></td>
    <td className="px-4 py-3 text-slate-700">{tanggal(row.acquisitionDate)}
      <p className="text-xs text-slate-500">{row.capitalizationDate ? `Kap. ${tanggal(row.capitalizationDate)}` : "Belum kapitalisasi"}</p>
    </td>
    <td className="px-4 py-3 text-right font-medium text-slate-900">{rupiah(row.acquisitionCost)}</td>
    <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.accumulatedDepreciation)}</td>
    <td className="px-4 py-3 text-right font-semibold text-slate-900">{rupiah(row.netBookValue)}</td>
    <td className="px-4 py-3"><StatusBadge status={row.status} />
      {row.disposalDate ? <p className="mt-1 text-xs text-slate-500">{tanggal(row.disposalDate)}</p> : null}
    </td>
    <td className="px-4 py-3 text-slate-700">{sourceLabel(row.sourceType)}
      {row.purchaseInvoiceNumber ? <p className="text-xs text-slate-500">{row.purchaseInvoiceNumber}</p> : null}
    </td>
    <td className="px-4 py-3">{row.capitalizationJournalId ? <Link
      href={`/accounting/general-journal/${row.capitalizationJournalId}`}
      className="font-medium text-teal-800 underline-offset-2 hover:underline">{row.capitalizationJournalNumber}</Link>
      : <span className="text-slate-400">—</span>}
    </td>
  </tr>;
}

// Menjaga tipe Paged tetap terpakai oleh tooling lama yang mengimpor helper ini.
export type FixedAssetPageData = Paged<FixedAssetListItem>;
