"use client";

import Link from "next/link";
import { useCallback, useEffect, useState } from "react";
import { adminApi, type SessionUser } from "@/lib/api/auth";
import { rupiah, tanggal } from "@/components/journal/journal-types";
import {
  type AssetDisposalType,
  type FixedAssetCategory,
  type FixedAssetDisposal,
  type FixedAssetDisposalList,
  disposalTypeLabel,
  gainLossLabel,
} from "./fixed-asset-types";
import { EmptyRow, FaError, FixedAssetNav, StatCard, canWriteAssets } from "./fixed-asset-ui";

type CategoryList = { items: FixedAssetCategory[]; total: number };

export function DisposalsPanel({ user }: { user: SessionUser }) {
  const canWrite = canWriteAssets(user);
  const [data, setData] = useState<FixedAssetDisposalList | null>(null);
  const [categories, setCategories] = useState<FixedAssetCategory[]>([]);
  const [search, setSearch] = useState("");
  const [categoryId, setCategoryId] = useState("");
  const [disposalType, setDisposalType] = useState("");
  const [startDate, setStartDate] = useState("");
  const [endDate, setEndDate] = useState("");
  const [page, setPage] = useState(1);
  const [detail, setDetail] = useState<FixedAssetDisposal | null>(null);
  const [loading, setLoading] = useState(true);
  const [detailLoading, setDetailLoading] = useState(false);
  const [error, setError] = useState("");

  const load = useCallback(async () => {
    try {
      setError("");
      const params = new URLSearchParams({ page: String(page), pageSize: "20" });
      if (search) params.set("search", search);
      if (categoryId) params.set("categoryId", categoryId);
      if (disposalType) params.set("disposalType", disposalType);
      if (startDate) params.set("startDate", startDate);
      if (endDate) params.set("endDate", endDate);
      const [list, categoryData] = await Promise.all([
        adminApi<FixedAssetDisposalList>(`fixed-assets/disposals?${params.toString()}`),
        adminApi<CategoryList>("fixed-assets/categories?active=true&page=1&pageSize=100"),
      ]);
      setData(list);
      setCategories(categoryData.items);
      setLoading(false);
    } catch (cause) {
      setLoading(false);
      setError(cause instanceof Error ? cause.message : "Gagal memuat pelepasan aset.");
    }
  }, [categoryId, disposalType, endDate, page, search, startDate]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  async function openDetail(id: string) {
    setDetailLoading(true);
    setError("");
    try {
      setDetail(await adminApi<FixedAssetDisposal>(`fixed-assets/disposals/${id}`));
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Gagal memuat detail pelepasan.");
    } finally {
      setDetailLoading(false);
    }
  }

  function reset<T>(setter: (value: T) => void) {
    return (value: T) => { setter(value); setPage(1); };
  }

  const totalPages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1;

  return <div>
    <FixedAssetNav active="disposals" />
    <div className="mb-5">
      <h1 className="text-2xl font-semibold text-slate-900">Pelepasan aset</h1>
      <p className="mt-1 max-w-3xl text-sm text-slate-600">
        Pelepasan dibuat dari halaman detail aset. Setiap pelepasan menghasilkan satu jurnal
        seimbang berisi proceeds, akumulasi, nilai buku, dan gain/loss.
      </p>
      {!canWrite ? <p className="mt-2 text-sm text-amber-800">Mode lihat saja: pembuatan pelepasan memerlukan peran Administrator atau Accountant.</p> : null}
    </div>

    <FaError message={error} />

    {data ? <section className="mb-5 grid gap-3 sm:grid-cols-3">
      <StatCard label="Jumlah pelepasan" value={String(data.total)} />
      <StatCard label="Total proceeds" value={rupiah(data.totalProceeds)} tone="teal" />
      <StatCard label="Total gain/loss" value={rupiah(data.totalGainLoss)}
        tone={data.totalGainLoss < 0 ? "rose" : "slate"} />
    </section> : null}

    <section className="mb-4 grid gap-3 rounded-xl border border-slate-200 bg-white p-4 shadow-sm md:grid-cols-2 xl:grid-cols-6">
      <input aria-label="Cari pelepasan" value={search} onChange={event => reset(setSearch)(event.target.value)}
        placeholder="Cari kode aset, nama, kategori"
        className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900 xl:col-span-2" />
      <select aria-label="Filter kategori" value={categoryId} onChange={event => reset(setCategoryId)(event.target.value)}
        className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
        <option value="">Semua kategori</option>
        {categories.map(category => <option key={category.id} value={category.id}>
          {category.categoryCode} — {category.categoryName}
        </option>)}
      </select>
      <select aria-label="Filter tipe pelepasan" value={disposalType} onChange={event => reset(setDisposalType)(event.target.value)}
        className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
        <option value="">Semua tipe</option>
        {(["Sale", "WriteOff", "Retirement"] as AssetDisposalType[]).map(type =>
          <option key={type} value={type}>{disposalTypeLabel(type)}</option>)}
      </select>
      <label className="text-xs font-medium text-slate-500">Dari
        <input type="date" value={startDate} onChange={event => reset(setStartDate)(event.target.value)}
          className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
      </label>
      <label className="text-xs font-medium text-slate-500">Sampai
        <input type="date" value={endDate} onChange={event => reset(setEndDate)(event.target.value)}
          className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
      </label>
    </section>

    <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
      <div className="overflow-x-auto">
        <table className="w-full min-w-[1040px] text-left text-sm">
          <thead className="border-b border-slate-200 bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
            <tr>
              <th className="px-4 py-3">Aset</th>
              <th className="px-4 py-3">Tanggal</th>
              <th className="px-4 py-3">Tipe</th>
              <th className="px-4 py-3 text-right">Proceeds</th>
              <th className="px-4 py-3 text-right">Nilai buku</th>
              <th className="px-4 py-3 text-right">Gain/loss</th>
              <th className="px-4 py-3">Jurnal</th>
              <th className="px-4 py-3">Detail</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {loading ? <EmptyRow colSpan={8}>Memuat pelepasan…</EmptyRow>
              : data && data.items.length > 0 ? data.items.map(row => <tr key={row.id} className="hover:bg-slate-50">
                <td className="px-4 py-3">
                  <Link href={`/fixed-assets/${row.assetId}`}
                    className="font-semibold text-slate-900 underline-offset-2 hover:underline">{row.assetCode}</Link>
                  <p className="text-slate-700">{row.assetName}</p>
                  <p className="text-xs text-slate-500">{row.categoryCode} · {row.categoryName}</p>
                </td>
                <td className="px-4 py-3 text-slate-700">{tanggal(row.disposalDate)}</td>
                <td className="px-4 py-3 text-slate-700">{disposalTypeLabel(row.disposalType)}</td>
                <td className="px-4 py-3 text-right text-slate-800">{rupiah(row.proceeds)}</td>
                <td className="px-4 py-3 text-right text-slate-700">{rupiah(row.netBookValue)}</td>
                <td className={`px-4 py-3 text-right font-semibold ${row.gainLoss < 0 ? "text-rose-700" : row.gainLoss > 0 ? "text-emerald-700" : "text-slate-700"}`}>
                  {rupiah(row.gainLoss)}
                  <p className="text-xs font-normal">{gainLossLabel(row.gainLoss)}</p>
                </td>
                <td className="px-4 py-3">
                  <Link href={`/accounting/general-journal/${row.journalEntryId}`}
                    className="font-medium text-teal-800 underline-offset-2 hover:underline">{row.journalNumber}</Link>
                </td>
                <td className="px-4 py-3">
                  <button type="button" onClick={() => void openDetail(row.id)} disabled={detailLoading}
                    className="text-sm font-semibold text-slate-700 hover:underline disabled:opacity-50">Lihat</button>
                </td>
              </tr>) : <EmptyRow colSpan={8}>Belum ada pelepasan yang cocok.</EmptyRow>}
          </tbody>
        </table>
      </div>
      <div className="flex flex-wrap items-center justify-between gap-3 border-t border-slate-200 px-4 py-3 text-sm text-slate-600">
        <span>{data ? `${data.total} pelepasan · halaman ${data.page} dari ${totalPages}` : "—"}</span>
        <div className="flex gap-2">
          <button type="button" disabled={page <= 1} onClick={() => setPage(value => Math.max(1, value - 1))}
            className="rounded-lg border border-slate-300 px-3 py-2 font-medium disabled:opacity-40">Sebelumnya</button>
          <button type="button" disabled={page >= totalPages} onClick={() => setPage(value => value + 1)}
            className="rounded-lg border border-slate-300 px-3 py-2 font-medium disabled:opacity-40">Berikutnya</button>
        </div>
      </div>
    </section>

    {detail ? <section className="mt-5 rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h2 className="text-lg font-semibold text-slate-900">Detail pelepasan {detail.assetCode}</h2>
          <p className="text-sm text-slate-500">{detail.assetName} · {tanggal(detail.disposalDate)} · {disposalTypeLabel(detail.disposalType)}</p>
        </div>
        <button type="button" onClick={() => setDetail(null)} className="text-sm font-semibold text-slate-600">Tutup</button>
      </div>
      <dl className="grid gap-4 text-sm sm:grid-cols-2 xl:grid-cols-4">
        <DetailItem label="Proceeds" value={rupiah(detail.proceeds)} />
        <DetailItem label="Akumulasi penyusutan" value={rupiah(detail.accumulatedDepreciation)} />
        <DetailItem label="Nilai buku" value={rupiah(detail.netBookValue)} />
        <DetailItem label={`${gainLossLabel(detail.gainLoss)} (gain/loss)`} value={rupiah(detail.gainLoss)} />
        <DetailItem label="Akun proceeds" value={detail.proceedsAccount ? `${detail.proceedsAccount.accountCode} — ${detail.proceedsAccount.accountName}` : "—"} />
        <DetailItem label="Akun gain" value={detail.gainOnDisposalAccount ? `${detail.gainOnDisposalAccount.accountCode} — ${detail.gainOnDisposalAccount.accountName}` : "—"} />
        <DetailItem label="Akun loss" value={detail.lossOnDisposalAccount ? `${detail.lossOnDisposalAccount.accountCode} — ${detail.lossOnDisposalAccount.accountName}` : "—"} />
        <DetailItem label="Alasan" value={detail.reason ?? "—"} />
        <DetailItem label="Dicatat oleh" value={detail.disposedByName ?? "—"} />
        <DetailItem label="Waktu" value={detail.disposedAt ? new Date(detail.disposedAt).toLocaleString("id-ID") : "—"} />
        <div>
          <dt className="text-xs font-semibold uppercase tracking-wide text-slate-500">Jurnal</dt>
          <dd className="mt-1"><Link href={`/accounting/general-journal/${detail.journalEntryId}`}
            className="font-semibold text-teal-800 underline">{detail.journalNumber}</Link></dd>
        </div>
      </dl>
    </section> : null}
  </div>;
}

function DetailItem({ label, value }: { label: string; value: string }) {
  return <div>
    <dt className="text-xs font-semibold uppercase tracking-wide text-slate-500">{label}</dt>
    <dd className="mt-1 text-slate-800">{value}</dd>
  </div>;
}
