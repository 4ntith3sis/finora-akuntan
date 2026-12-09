"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { useCallback, useEffect, useState, type FormEvent } from "react";
import { adminApi, type SessionUser } from "@/lib/api/auth";
import { rupiah, tanggal } from "@/components/journal/journal-types";
import {
  type AccountOption,
  type AssetDisposalType,
  type DepreciationPostResult,
  type FixedAssetCategory,
  type FixedAssetDetail,
  disposalTypeLabel,
  gainLossLabel,
  scheduleStatusLabel,
  sourceLabel,
  todayIso,
} from "./fixed-asset-types";
import {
  EmptyRow,
  FaError,
  FaNotice,
  FixedAssetNav,
  StatCard,
  StatusBadge,
  canWriteAssets,
} from "./fixed-asset-ui";

type AccountList = { items: AccountOption[]; total: number };
type CategoryList = { items: FixedAssetCategory[]; total: number };

type EditForm = {
  assetName: string;
  categoryId: string;
  description: string;
  acquisitionDate: string;
  acquisitionCost: string;
  residualValue: string;
  usefulLifeMonths: string;
  location: string;
  serialNumber: string;
  supplierReference: string;
  counterpartAccountId: string;
};

export function FixedAssetDetailPanel({ user }: { user: SessionUser }) {
  const params = useParams<{ id: string }>();
  const id = params.id;
  const canWrite = canWriteAssets(user);
  const [asset, setAsset] = useState<FixedAssetDetail | null>(null);
  const [accounts, setAccounts] = useState<AccountOption[]>([]);
  const [categories, setCategories] = useState<FixedAssetCategory[]>([]);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [capitalizationDate, setCapitalizationDate] = useState(todayIso());
  const [capitalizationCounterpart, setCapitalizationCounterpart] = useState("");
  const [reversalDate, setReversalDate] = useState(todayIso());
  const [disposalDate, setDisposalDate] = useState(todayIso());
  const [disposalType, setDisposalType] = useState<AssetDisposalType>("Sale");
  const [proceeds, setProceeds] = useState("0");
  const [proceedsAccountId, setProceedsAccountId] = useState("");
  const [gainAccountId, setGainAccountId] = useState("");
  const [lossAccountId, setLossAccountId] = useState("");
  const [reason, setReason] = useState("");
  const [showEdit, setShowEdit] = useState(false);
  const [edit, setEdit] = useState<EditForm | null>(null);

  const load = useCallback(async () => {
    try {
      setError("");
      const [detail, accountData, categoryData] = await Promise.all([
        adminApi<FixedAssetDetail>(`fixed-assets/${id}`),
        adminApi<AccountList>("accounts?active=true&page=1&pageSize=100"),
        adminApi<CategoryList>("fixed-assets/categories?active=true&page=1&pageSize=100"),
      ]);
      setAsset(detail);
      setAccounts(accountData.items.filter(item => item.isActive && !item.isHeader));
      setCategories(categoryData.items);
      setCapitalizationCounterpart(detail.capitalizationCounterpartAccountId ?? "");
      setGainAccountId(detail.gainOnDisposalAccount?.id ?? "");
      setLossAccountId(detail.lossOnDisposalAccount?.id ?? "");
      setLoading(false);
    } catch (cause) {
      setLoading(false);
      setError(cause instanceof Error ? cause.message : "Gagal memuat detail aset.");
    }
  }, [id]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  function beginEdit() {
    if (!asset) return;
    setEdit({
      assetName: asset.assetName,
      categoryId: asset.categoryId,
      description: asset.description ?? "",
      acquisitionDate: asset.acquisitionDate,
      acquisitionCost: String(asset.acquisitionCost),
      residualValue: String(asset.residualValue),
      usefulLifeMonths: String(asset.usefulLifeMonths),
      location: asset.location ?? "",
      serialNumber: asset.serialNumber ?? "",
      supplierReference: asset.supplierReference ?? "",
      counterpartAccountId: asset.capitalizationCounterpartAccountId ?? "",
    });
    setShowEdit(true);
    setError("");
    setNotice("");
  }

  async function capitalize(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!asset) return;
    if (asset.sourceType === "Manual" && !capitalizationCounterpart) {
      setError("Pilih akun lawan kapitalisasi manual."); return;
    }
    setBusy(true);
    setError("");
    setNotice("");
    try {
      await adminApi<FixedAssetDetail>(`fixed-assets/${asset.id}/capitalize`, {
        method: "POST",
        body: {
          capitalizationDate: capitalizationDate || null,
          counterpartAccountId: asset.sourceType === "Manual" ? capitalizationCounterpart : null,
        },
      });
      setNotice("Aset berhasil dikapitalisasi. Jadwal penyusutan dibuat oleh backend.");
      await load();
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Kapitalisasi gagal.");
    } finally {
      setBusy(false);
    }
  }

  async function saveEdit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!asset || !edit) return;
    const cost = Number(edit.acquisitionCost || 0);
    const residual = Number(edit.residualValue || 0);
    const life = Number(edit.usefulLifeMonths || 0);
    if (!Number.isFinite(cost) || cost <= 0) { setError("Harga perolehan tidak valid."); return; }
    if (!Number.isFinite(residual) || residual < 0 || residual > cost) { setError("Nilai residu tidak valid."); return; }
    if (!Number.isInteger(life) || life < 1 || life > 1200) { setError("Masa manfaat tidak valid."); return; }
    setBusy(true);
    setError("");
    setNotice("");
    try {
      await adminApi<FixedAssetDetail>(`fixed-assets/${asset.id}`, {
        method: "PUT",
        body: {
          assetName: edit.assetName.trim(),
          categoryId: edit.categoryId,
          description: edit.description.trim() || null,
          acquisitionDate: edit.acquisitionDate,
          acquisitionCost: cost,
          residualValue: residual,
          usefulLifeMonths: life,
          depreciationMethod: "StraightLine",
          assetAccountId: null,
          accumulatedDepreciationAccountId: null,
          depreciationExpenseAccountId: null,
          gainOnDisposalAccountId: null,
          lossOnDisposalAccountId: null,
          location: edit.location.trim() || null,
          serialNumber: edit.serialNumber.trim() || null,
          supplierReference: edit.supplierReference.trim() || null,
          capitalizationCounterpartAccountId: asset.sourceType === "Manual"
            ? edit.counterpartAccountId || null : null,
        },
      });
      setShowEdit(false);
      setEdit(null);
      setNotice("Draft aset diperbarui.");
      await load();
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Perubahan aset gagal disimpan.");
    } finally {
      setBusy(false);
    }
  }

  async function reverse() {
    if (!asset) return;
    setBusy(true);
    setError("");
    setNotice("");
    try {
      await adminApi<FixedAssetDetail>(`fixed-assets/${asset.id}/reverse`, {
        method: "POST",
        body: { reversalDate: reversalDate || null },
      });
      setNotice("Kapitalisasi manual dibalik melalui jurnal reversal.");
      await load();
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Reversal gagal.");
    } finally {
      setBusy(false);
    }
  }

  async function postSchedule(scheduleId: string) {
    setBusy(true);
    setError("");
    setNotice("");
    try {
      const result = await adminApi<DepreciationPostResult>(`fixed-assets/depreciation/${scheduleId}/post`, {
        method: "POST",
      });
      setNotice(`Penyusutan ${result.periodYear}-${String(result.periodMonth).padStart(2, "0")} diposting melalui ${result.journalNumber}.`);
      await load();
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Posting penyusutan gagal.");
    } finally {
      setBusy(false);
    }
  }

  async function dispose(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!asset) return;
    const proceedsValue = Number(proceeds || 0);
    if (!Number.isFinite(proceedsValue) || proceedsValue < 0) { setError("Proceeds tidak valid."); return; }
    if (disposalType !== "Sale" && proceedsValue !== 0) {
      setError("Proceeds hanya boleh diisi untuk penjualan."); return;
    }
    if (proceedsValue > 0 && !proceedsAccountId) {
      setError("Akun proceeds wajib dipilih bila proceeds lebih besar dari nol."); return;
    }
    setBusy(true);
    setError("");
    setNotice("");
    try {
      await adminApi(`fixed-assets/${asset.id}/dispose`, {
        method: "POST",
        body: {
          disposalDate,
          disposalType,
          proceeds: disposalType === "Sale" ? proceedsValue : 0,
          proceedsAccountId: proceedsValue > 0 ? proceedsAccountId : null,
          gainOnDisposalAccountId: gainAccountId || null,
          lossOnDisposalAccountId: lossAccountId || null,
          reason: reason.trim() || null,
        },
      });
      setNotice("Pelepasan aset dicatat dan jurnal disposal dibuat.");
      await load();
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Pelepasan aset gagal.");
    } finally {
      setBusy(false);
    }
  }

  if (loading) return <div><FixedAssetNav active="register" /><p className="text-sm text-slate-500">Memuat detail aset…</p></div>;
  if (!asset) return <div><FixedAssetNav active="register" /><FaError message={error || "Aset tidak ditemukan."} />
    <Link href="/fixed-assets" className="font-semibold text-teal-800">Kembali ke register</Link></div>;

  const assetAccounts = accounts.filter(item => item.accountType === "Asset");
  const revenueAccounts = accounts.filter(item => item.accountType === "Revenue");
  const expenseAccounts = accounts.filter(item => item.accountType === "Expense");
  const canCapitalize = canWrite && asset.status === "Draft";
  const canReverse = canWrite && asset.sourceType === "Manual" &&
    (asset.status === "Active" || asset.status === "FullyDepreciated") && asset.postedDepreciationCount === 0;
  const canDispose = canWrite && (asset.status === "Active" || asset.status === "FullyDepreciated");

  return <div>
    <FixedAssetNav active="register" />
    <div className="mb-5 flex flex-wrap items-start justify-between gap-3">
      <div>
        <p className="font-mono text-sm text-slate-500">{asset.assetCode}</p>
        <h1 className="text-2xl font-semibold text-slate-900">{asset.assetName}</h1>
        <div className="mt-2 flex flex-wrap items-center gap-2 text-sm text-slate-600">
          <StatusBadge status={asset.status} />
          <span>{asset.categoryCode} — {asset.categoryName}</span>
          <span>· {sourceLabel(asset.sourceType)}</span>
          {asset.purchaseInvoiceId ? <Link href={`/purchases/invoices/${asset.purchaseInvoiceId}`}
            className="font-medium text-teal-800 underline-offset-2 hover:underline">
            {asset.purchaseInvoiceNumber}
          </Link> : null}
        </div>
      </div>
      <div className="flex flex-wrap gap-2">
        <Link href="/fixed-assets" className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700 hover:bg-slate-50">
          Kembali
        </Link>
        {canWrite && asset.status === "Draft" ? <button type="button" onClick={beginEdit} disabled={busy}
          className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700 hover:bg-slate-50">
          Ubah Draft
        </button> : null}
      </div>
    </div>

    <FaError message={error} />
    <FaNotice message={notice} />

    <section className="mb-5 grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
      <StatCard label="Harga perolehan" value={rupiah(asset.acquisitionCost)} note={`Residu ${rupiah(asset.residualValue)}`} />
      <StatCard label="Akumulasi penyusutan" value={rupiah(asset.accumulatedDepreciation)}
        note={`${asset.postedDepreciationCount} periode terposting`} tone="amber" />
      <StatCard label="Nilai buku" value={rupiah(asset.netBookValue)}
        note={`${asset.unpostedDepreciationCount} periode tertunda`} tone="teal" />
      <StatCard label="Umur & metode" value={`${asset.usefulLifeMonths} bulan`}
        note={`${asset.depreciationMethod === "StraightLine" ? "Straight-line" : asset.depreciationMethod} · penuh bulan`} />
    </section>

    <div className="mb-5 grid gap-5 xl:grid-cols-[1.25fr_1fr]">
      <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
        <h2 className="mb-4 font-semibold text-slate-900">Informasi aset</h2>
        <dl className="grid gap-4 text-sm sm:grid-cols-2">
          <Info label="Tanggal perolehan" value={tanggal(asset.acquisitionDate)} />
          <Info label="Tanggal kapitalisasi" value={asset.capitalizationDate ? tanggal(asset.capitalizationDate) : "Belum dikapitalisasi"} />
          <Info label="Lokasi" value={asset.location ?? "—"} />
          <Info label="Nomor seri" value={asset.serialNumber ?? "—"} />
          <Info label="Referensi pemasok" value={asset.supplierReference ?? "—"} />
          <Info label="Dibuat oleh" value={`${asset.createdByName ?? "—"} · ${asset.createdAt.slice(0, 10)}`} />
          <Info label="Akun aset" value={`${asset.assetAccount.accountCode} — ${asset.assetAccount.accountName}`} />
          <Info label="Akun akumulasi" value={`${asset.accumulatedDepreciationAccount.accountCode} — ${asset.accumulatedDepreciationAccount.accountName}`} />
          <Info label="Akun beban" value={`${asset.depreciationExpenseAccount.accountCode} — ${asset.depreciationExpenseAccount.accountName}`} />
          <Info label="Gain / loss" value={`${asset.gainOnDisposalAccount?.accountCode ?? "—"} / ${asset.lossOnDisposalAccount?.accountCode ?? "—"}`} />
        </dl>
        {asset.description ? <p className="mt-4 rounded-lg bg-slate-50 p-3 text-sm text-slate-700">{asset.description}</p> : null}
        <div className="mt-4 flex flex-wrap gap-4 text-sm">
          {asset.capitalizationJournalId ? <Link href={`/accounting/general-journal/${asset.capitalizationJournalId}`}
            className="font-semibold text-teal-800 hover:underline">Jurnal kapitalisasi {asset.capitalizationJournalNumber}</Link> : null}
          {asset.reversalJournalId ? <Link href={`/accounting/general-journal/${asset.reversalJournalId}`}
            className="font-semibold text-rose-800 hover:underline">Jurnal reversal {asset.reversalJournalNumber}</Link> : null}
          {asset.disposal ? <Link href={`/accounting/general-journal/${asset.disposal.journalEntryId}`}
            className="font-semibold text-amber-800 hover:underline">Jurnal disposal {asset.disposal.journalNumber}</Link> : null}
        </div>
        {asset.purchaseInvoiceLineNetAmount !== null ? <p className="mt-3 rounded-lg border border-sky-200 bg-sky-50 p-3 text-sm text-sky-900">
          Sumber faktur {asset.purchaseInvoiceNumber}, baris #{asset.purchaseInvoiceLineNumber}. Nilai bersih baris: {rupiah(asset.purchaseInvoiceLineNetAmount)}.
          Kapitalisasi memakai jurnal faktur yang sudah Posted; tidak ada jurnal pembelian kedua.
        </p> : null}
      </section>

      <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
        <h2 className="mb-4 font-semibold text-slate-900">Tindakan</h2>
        {canCapitalize ? <form onSubmit={capitalize} className="space-y-3">
          <h3 className="text-sm font-semibold text-teal-900">Kapitalisasi</h3>
          <label className="grid gap-1 text-sm font-medium text-slate-700">Tanggal kapitalisasi
            <input type="date" value={capitalizationDate} onChange={event => setCapitalizationDate(event.target.value)}
              className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
          </label>
          {asset.sourceType === "Manual" ? <label className="grid gap-1 text-sm font-medium text-slate-700">Akun lawan
            <select value={capitalizationCounterpart} onChange={event => setCapitalizationCounterpart(event.target.value)}
              className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900">
              <option value="">Pilih akun lawan</option>
              {accounts.map(account => <option key={account.id} value={account.id}>
                {account.accountCode} — {account.accountName} ({account.accountType})
              </option>)}
            </select>
          </label> : <p className="rounded-lg bg-sky-50 p-3 text-sm text-sky-900">
            Aset ini memakai jurnal faktur pembelian yang sudah Posted. Tidak perlu akun lawan manual.
          </p>}
          <button disabled={busy} className="w-full rounded-lg bg-teal-800 px-4 py-2.5 text-sm font-semibold text-white disabled:opacity-50">
            {busy ? "Memproses…" : "Kapitalisasi aset"}
          </button>
        </form> : null}

        {asset.status === "Draft" && !canWrite ? <p className="text-sm text-slate-500">Aset Draft menunggu kapitalisasi oleh Administrator/Accountant.</p> : null}

        {canReverse ? <div className="mt-5 border-t border-slate-200 pt-4">
          <h3 className="text-sm font-semibold text-rose-900">Reversal kapitalisasi manual</h3>
          <p className="mt-1 text-xs text-slate-500">Hanya bila belum ada penyusutan terposting dan belum ada disposal.</p>
          <label className="mt-3 grid gap-1 text-sm font-medium text-slate-700">Tanggal reversal
            <input type="date" value={reversalDate} onChange={event => setReversalDate(event.target.value)}
              className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
          </label>
          <button type="button" disabled={busy} onClick={() => void reverse()}
            className="mt-3 w-full rounded-lg border border-rose-300 px-4 py-2.5 text-sm font-semibold text-rose-800 hover:bg-rose-50 disabled:opacity-50">
            {busy ? "Memproses…" : "Reverse kapitalisasi"}
          </button>
        </div> : null}

        {canDispose ? <form onSubmit={dispose} className="mt-5 space-y-3 border-t border-slate-200 pt-4">
          <h3 className="text-sm font-semibold text-amber-900">Pelepasan aset</h3>
          <div className="grid gap-3 sm:grid-cols-2">
            <label className="grid gap-1 text-sm font-medium text-slate-700">Tanggal
              <input type="date" required value={disposalDate} onChange={event => setDisposalDate(event.target.value)}
                className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
            </label>
            <label className="grid gap-1 text-sm font-medium text-slate-700">Tipe
              <select value={disposalType} onChange={event => {
                const value = event.target.value as AssetDisposalType;
                setDisposalType(value);
                if (value !== "Sale") { setProceeds("0"); setProceedsAccountId(""); }
              }} className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900">
                {(["Sale", "WriteOff", "Retirement"] as AssetDisposalType[]).map(type =>
                  <option key={type} value={type}>{disposalTypeLabel(type)}</option>)}
              </select>
            </label>
            {disposalType === "Sale" ? <>
              <label className="grid gap-1 text-sm font-medium text-slate-700">Proceeds
                <input type="number" min="0" step="0.01" value={proceeds}
                  onChange={event => setProceeds(event.target.value)}
                  className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
              </label>
              <label className="grid gap-1 text-sm font-medium text-slate-700">Akun proceeds
                <select value={proceedsAccountId} onChange={event => setProceedsAccountId(event.target.value)}
                  className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900">
                  <option value="">Pilih akun aset</option>
                  {assetAccounts.map(account => <option key={account.id} value={account.id}>
                    {account.accountCode} — {account.accountName}
                  </option>)}
                </select>
              </label>
            </> : null}
            <label className="grid gap-1 text-sm font-medium text-slate-700">Akun gain (opsional)
              <select value={gainAccountId} onChange={event => setGainAccountId(event.target.value)}
                className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900">
                <option value="">Gunakan default kategori</option>
                {revenueAccounts.map(account => <option key={account.id} value={account.id}>
                  {account.accountCode} — {account.accountName}
                </option>)}
              </select>
            </label>
            <label className="grid gap-1 text-sm font-medium text-slate-700">Akun loss (opsional)
              <select value={lossAccountId} onChange={event => setLossAccountId(event.target.value)}
                className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900">
                <option value="">Gunakan default kategori</option>
                {expenseAccounts.map(account => <option key={account.id} value={account.id}>
                  {account.accountCode} — {account.accountName}
                </option>)}
              </select>
            </label>
            <label className="grid gap-1 text-sm font-medium text-slate-700 sm:col-span-2">Alasan
              <input maxLength={500} value={reason} onChange={event => setReason(event.target.value)}
                className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
            </label>
          </div>
          <button disabled={busy} className="w-full rounded-lg bg-amber-700 px-4 py-2.5 text-sm font-semibold text-white disabled:opacity-50">
            {busy ? "Memproses…" : "Catat pelepasan"}
          </button>
          <p className="text-xs text-slate-500">Proceeds dicatat langsung pada jurnal disposal; tidak membuat transaksi kas/bank kedua.</p>
        </form> : null}

        {!canCapitalize && !canReverse && !canDispose && asset.status !== "Draft" ? <p className="text-sm text-slate-500">
          Tidak ada tindakan yang tersedia untuk status ini.
        </p> : null}
      </section>
    </div>

    {showEdit && edit ? <form onSubmit={saveEdit} className="mb-5 rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
      <div className="mb-4 flex items-center justify-between gap-3">
        <h2 className="font-semibold text-slate-900">Ubah Draft {asset.assetCode}</h2>
        <button type="button" onClick={() => { setShowEdit(false); setEdit(null); }}
          className="text-sm font-medium text-slate-600">Tutup</button>
      </div>
      <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
        <label className="grid gap-1 text-sm font-medium text-slate-700">Nama aset
          <input required value={edit.assetName} onChange={event => setEdit({ ...edit, assetName: event.target.value })}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700">Kategori
          <select value={edit.categoryId} onChange={event => setEdit({ ...edit, categoryId: event.target.value })}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900">
            {categories.map(category => <option key={category.id} value={category.id}>
              {category.categoryCode} — {category.categoryName}
            </option>)}
          </select>
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700">Tanggal perolehan
          <input required type="date" value={edit.acquisitionDate}
            onChange={event => setEdit({ ...edit, acquisitionDate: event.target.value })}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700">Harga perolehan
          <input required type="number" min="0.01" step="0.01" value={edit.acquisitionCost}
            onChange={event => setEdit({ ...edit, acquisitionCost: event.target.value })}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700">Nilai residu
          <input required type="number" min="0" step="0.01" value={edit.residualValue}
            onChange={event => setEdit({ ...edit, residualValue: event.target.value })}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700">Masa manfaat (bulan)
          <input required type="number" min="1" max="1200" step="1" value={edit.usefulLifeMonths}
            onChange={event => setEdit({ ...edit, usefulLifeMonths: event.target.value })}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700">Lokasi
          <input value={edit.location} onChange={event => setEdit({ ...edit, location: event.target.value })}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700">Nomor seri
          <input value={edit.serialNumber} onChange={event => setEdit({ ...edit, serialNumber: event.target.value })}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700">Referensi pemasok
          <input value={edit.supplierReference} onChange={event => setEdit({ ...edit, supplierReference: event.target.value })}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
        </label>
        {asset.sourceType === "Manual" ? <label className="grid gap-1 text-sm font-medium text-slate-700">Akun lawan kapitalisasi
          <select value={edit.counterpartAccountId}
            onChange={event => setEdit({ ...edit, counterpartAccountId: event.target.value })}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900">
            <option value="">Pilih akun lawan</option>
            {accounts.map(account => <option key={account.id} value={account.id}>
              {account.accountCode} — {account.accountName} ({account.accountType})
            </option>)}
          </select>
        </label> : null}
        <label className="grid gap-1 text-sm font-medium text-slate-700 md:col-span-2 xl:col-span-3">Deskripsi
          <textarea value={edit.description} onChange={event => setEdit({ ...edit, description: event.target.value })}
            className="min-h-20 rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
        </label>
      </div>
      <div className="mt-4 flex gap-2">
        <button disabled={busy} className="rounded-lg bg-slate-900 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">
          {busy ? "Menyimpan…" : "Simpan perubahan"}
        </button>
        <button type="button" onClick={() => { setShowEdit(false); setEdit(null); }}
          className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Batal</button>
      </div>
    </form> : null}

    {asset.disposal ? <section className="mb-5 rounded-xl border border-amber-200 bg-amber-50 p-5">
      <h2 className="font-semibold text-amber-950">Pelepasan</h2>
      <div className="mt-3 grid gap-3 text-sm text-amber-950 sm:grid-cols-2 xl:grid-cols-4">
        <p><span className="block text-xs uppercase tracking-wide text-amber-700">Tanggal</span>{tanggal(asset.disposal.disposalDate)}</p>
        <p><span className="block text-xs uppercase tracking-wide text-amber-700">Tipe</span>{disposalTypeLabel(asset.disposal.disposalType)}</p>
        <p><span className="block text-xs uppercase tracking-wide text-amber-700">Proceeds</span>{rupiah(asset.disposal.proceeds)}</p>
        <p><span className="block text-xs uppercase tracking-wide text-amber-700">{gainLossLabel(asset.disposal.gainLoss)}</span>{rupiah(asset.disposal.gainLoss)}</p>
        <p><span className="block text-xs uppercase tracking-wide text-amber-700">Nilai buku saat pelepasan</span>{rupiah(asset.disposal.netBookValue)}</p>
        <p><span className="block text-xs uppercase tracking-wide text-amber-700">Akumulasi</span>{rupiah(asset.disposal.accumulatedDepreciation)}</p>
        <p><span className="block text-xs uppercase tracking-wide text-amber-700">Alasan</span>{asset.disposal.reason ?? "—"}</p>
        <p><span className="block text-xs uppercase tracking-wide text-amber-700">Jurnal</span>
          <Link href={`/accounting/general-journal/${asset.disposal.journalEntryId}`}
            className="font-semibold text-amber-900 underline">{asset.disposal.journalNumber}</Link></p>
      </div>
    </section> : null}

    <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
      <div className="flex flex-wrap items-center justify-between gap-3 border-b border-slate-200 px-4 py-3">
        <div>
          <h2 className="font-semibold text-slate-900">Jadwal penyusutan</h2>
          <p className="text-xs text-slate-500">Backend menghitung straight-line; periode terakhir menyerap pembulatan.</p>
        </div>
        <span className="text-sm text-slate-600">{asset.schedules.length} periode · {asset.postedDepreciationCount} terposting</span>
      </div>
      <div className="overflow-x-auto">
        <table className="w-full min-w-[980px] text-left text-sm">
          <thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
            <tr>
              <th className="px-4 py-3">Periode</th>
              <th className="px-4 py-3 text-right">Nilai awal</th>
              <th className="px-4 py-3 text-right">Penyusutan</th>
              <th className="px-4 py-3 text-right">Akumulasi</th>
              <th className="px-4 py-3 text-right">Nilai akhir</th>
              <th className="px-4 py-3">Status</th>
              <th className="px-4 py-3">Jurnal</th>
              {canWrite ? <th className="px-4 py-3">Tindakan</th> : null}
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {asset.schedules.length === 0 ? <EmptyRow colSpan={canWrite ? 8 : 7}>
              Belum ada jadwal. Jadwal dibuat saat kapitalisasi.
            </EmptyRow> : asset.schedules.map(schedule => <tr key={schedule.id}>
              <td className="px-4 py-3 font-medium text-slate-800">{schedule.periodYear}-{String(schedule.periodMonth).padStart(2, "0")}
                <p className="text-xs text-slate-500">{tanggal(schedule.periodDate)}</p></td>
              <td className="px-4 py-3 text-right text-slate-700">{rupiah(schedule.openingBookValue)}</td>
              <td className="px-4 py-3 text-right font-medium text-slate-900">{rupiah(schedule.depreciationAmount)}</td>
              <td className="px-4 py-3 text-right text-slate-700">{rupiah(schedule.accumulatedDepreciation)}</td>
              <td className="px-4 py-3 text-right text-slate-700">{rupiah(schedule.closingBookValue)}</td>
              <td className="px-4 py-3">
                <span className={`inline-flex rounded-full px-2 py-1 text-xs font-medium ${schedule.status === "Posted" ? "bg-emerald-50 text-emerald-800" : "bg-slate-100 text-slate-600"}`}>
                  {scheduleStatusLabel(schedule.status)}
                </span>
              </td>
              <td className="px-4 py-3">{schedule.journalEntryId ? <Link
                href={`/accounting/general-journal/${schedule.journalEntryId}`}
                className="font-medium text-teal-800 underline-offset-2 hover:underline">{schedule.journalNumber}</Link>
                : <span className="text-slate-400">—</span>}</td>
              {canWrite ? <td className="px-4 py-3">{schedule.status === "Unposted" && asset.status === "Active" ?
                <button type="button" disabled={busy} onClick={() => void postSchedule(schedule.id)}
                  className="rounded-lg border border-slate-300 px-3 py-1.5 text-xs font-semibold text-slate-700 hover:bg-slate-50 disabled:opacity-50">
                  Posting
                </button> : <span className="text-xs text-slate-400">—</span>}</td> : null}
            </tr>)}
          </tbody>
        </table>
      </div>
    </section>
  </div>;
}

function Info({ label, value }: { label: string; value: string }) {
  return <div>
    <dt className="text-xs font-semibold uppercase tracking-wide text-slate-500">{label}</dt>
    <dd className="mt-1 text-slate-800">{value}</dd>
  </div>;
}
