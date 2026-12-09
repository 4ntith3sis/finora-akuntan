"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, useState, type FormEvent } from "react";
import { adminApi } from "@/lib/api/auth";
import { rupiah } from "@/components/journal/journal-types";
import {
  type AccountOption,
  type FixedAssetCategory,
  type FixedAssetDetail,
  type FixedAssetPurchaseLine,
  type FixedAssetSourceType,
  todayIso,
} from "./fixed-asset-types";
import { FaError, FixedAssetNav, canWriteAssets } from "./fixed-asset-ui";
import type { SessionUser } from "@/lib/api/auth";

type CategoryList = { items: FixedAssetCategory[]; total: number };
type AccountList = { items: AccountOption[]; total: number };
type PurchaseLineList = { items: FixedAssetPurchaseLine[]; total: number };

export function FixedAssetFormPanel({ user }: { user: SessionUser }) {
  const router = useRouter();
  const canWrite = canWriteAssets(user);
  const [categories, setCategories] = useState<FixedAssetCategory[]>([]);
  const [accounts, setAccounts] = useState<AccountOption[]>([]);
  const [purchaseLines, setPurchaseLines] = useState<FixedAssetPurchaseLine[]>([]);
  const [sourceType, setSourceType] = useState<FixedAssetSourceType>("Manual");
  const [purchaseLineId, setPurchaseLineId] = useState("");
  const [categoryId, setCategoryId] = useState("");
  const [assetName, setAssetName] = useState("");
  const [description, setDescription] = useState("");
  const [acquisitionDate, setAcquisitionDate] = useState(todayIso());
  const [acquisitionCost, setAcquisitionCost] = useState("");
  const [residualValue, setResidualValue] = useState("0");
  const [usefulLifeMonths, setUsefulLifeMonths] = useState("12");
  const [location, setLocation] = useState("");
  const [serialNumber, setSerialNumber] = useState("");
  const [supplierReference, setSupplierReference] = useState("");
  const [counterpartAccountId, setCounterpartAccountId] = useState("");
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  useEffect(() => {
    let active = true;
    void Promise.all([
      adminApi<CategoryList>("fixed-assets/categories?active=true&page=1&pageSize=100"),
      adminApi<AccountList>("accounts?active=true&page=1&pageSize=100"),
      adminApi<PurchaseLineList>("fixed-assets/purchase-lines?page=1&pageSize=100"),
    ]).then(([categoryData, accountData, lineData]) => {
      if (!active) return;
      setCategories(categoryData.items);
      setAccounts(accountData.items.filter(item => item.isActive && !item.isHeader));
      setPurchaseLines(lineData.items);
    }).catch(cause => { if (active) setError(cause instanceof Error ? cause.message : "Gagal memuat pilihan form."); })
      .finally(() => { if (active) setLoading(false); });
    return () => { active = false; };
  }, []);

  const selectedCategory = categories.find(item => item.id === categoryId) ?? null;
  const selectedLine = purchaseLines.find(item => item.lineId === purchaseLineId) ?? null;

  function selectCategory(value: string) {
    setCategoryId(value);
    const category = categories.find(item => item.id === value);
    if (category) setUsefulLifeMonths(String(category.defaultUsefulLifeMonths));
  }

  function selectPurchaseLine(value: string) {
    setPurchaseLineId(value);
    const line = purchaseLines.find(item => item.lineId === value);
    if (!line) return;
    if (!assetName) setAssetName(line.description);
    if (!acquisitionDate) setAcquisitionDate(line.invoiceDate);
    setAcquisitionCost(String(line.remainingAmount));
    setSupplierReference(line.invoiceNumber);
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setError("");
    const cost = Number(acquisitionCost || 0);
    const residual = Number(residualValue || 0);
    const life = Number(usefulLifeMonths || 0);
    if (!assetName.trim()) { setError("Nama aset wajib diisi."); return; }
    if (!categoryId) { setError("Kategori aset wajib dipilih."); return; }
    if (!acquisitionDate) { setError("Tanggal perolehan wajib diisi."); return; }
    if (!Number.isFinite(cost) || cost <= 0) { setError("Harga perolehan harus lebih besar dari nol."); return; }
    if (!Number.isFinite(residual) || residual < 0 || residual > cost) {
      setError("Nilai residu harus antara nol dan harga perolehan."); return;
    }
    if (!Number.isInteger(life) || life < 1 || life > 1200) {
      setError("Masa manfaat harus bilangan bulat 1 sampai 1200 bulan."); return;
    }
    if (sourceType === "PurchaseInvoice" && !selectedLine) {
      setError("Pilih baris faktur pembelian sebagai sumber aset."); return;
    }
    if (sourceType === "Manual" && !counterpartAccountId) {
      setError("Akun lawan kapitalisasi manual wajib dipilih."); return;
    }
    setBusy(true);
    try {
      const created = await adminApi<FixedAssetDetail>("fixed-assets", {
        method: "POST",
        body: {
          assetName: assetName.trim(),
          categoryId,
          description: description.trim() || null,
          acquisitionDate,
          acquisitionCost: cost,
          residualValue: residual,
          usefulLifeMonths: life,
          depreciationMethod: "StraightLine",
          assetAccountId: selectedLine?.accountId ?? null,
          accumulatedDepreciationAccountId: null,
          depreciationExpenseAccountId: null,
          gainOnDisposalAccountId: null,
          lossOnDisposalAccountId: null,
          location: location.trim() || null,
          serialNumber: serialNumber.trim() || null,
          supplierReference: supplierReference.trim() || null,
          sourceType,
          purchaseInvoiceLineId: sourceType === "PurchaseInvoice" ? selectedLine?.lineId ?? null : null,
          capitalizationCounterpartAccountId: sourceType === "Manual" ? counterpartAccountId : null,
        },
      });
      router.push(`/fixed-assets/${created.id}`);
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Aset tetap gagal dibuat.");
      setBusy(false);
    }
  }

  if (!canWrite) {
    return <div>
      <FixedAssetNav active="register" />
      <section className="rounded-xl border border-amber-200 bg-amber-50 p-6 text-amber-900">
        Akun ini hanya dapat melihat aset tetap. Penambahan aset memerlukan peran Administrator atau Accountant.
      </section>
    </div>;
  }

  return <div>
    <FixedAssetNav active="register" />
    <div className="mb-5 flex flex-wrap items-start justify-between gap-3">
      <div>
        <h1 className="text-2xl font-semibold text-slate-900">Tambah aset tetap</h1>
        <p className="mt-1 text-sm text-slate-600">
          Simpan sebagai Draft dahulu. Kapitalisasi dilakukan dari halaman detail agar jurnal dan
          jadwal penyusutan dibuat atomik oleh backend.
        </p>
      </div>
      <Link href="/fixed-assets" className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700 hover:bg-slate-50">
        Kembali ke register
      </Link>
    </div>

    <FaError message={error} />
    {loading ? <p className="text-sm text-slate-500">Memuat form…</p> : null}

    <form onSubmit={submit} className="grid gap-5">
      <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
        <h2 className="mb-4 font-semibold text-slate-900">Sumber perolehan</h2>
        <div className="flex flex-wrap gap-3">
          <label className={`cursor-pointer rounded-lg border px-4 py-3 text-sm ${sourceType === "Manual" ? "border-teal-700 bg-teal-50 font-semibold text-teal-900" : "border-slate-300 text-slate-700"}`}>
            <input type="radio" className="mr-2" checked={sourceType === "Manual"}
              onChange={() => { setSourceType("Manual"); setPurchaseLineId(""); }} />
            Manual / saldo awal
          </label>
          <label className={`cursor-pointer rounded-lg border px-4 py-3 text-sm ${sourceType === "PurchaseInvoice" ? "border-teal-700 bg-teal-50 font-semibold text-teal-900" : "border-slate-300 text-slate-700"}`}>
            <input type="radio" className="mr-2" checked={sourceType === "PurchaseInvoice"}
              onChange={() => { setSourceType("PurchaseInvoice"); setCounterpartAccountId(""); }} />
            Faktur pembelian Posted
          </label>
        </div>
        {sourceType === "Manual" ? <div className="mt-4">
          <label className="grid max-w-xl gap-1 text-sm font-medium text-slate-700">
            Akun lawan kapitalisasi
            <select required value={counterpartAccountId} onChange={event => setCounterpartAccountId(event.target.value)}
              className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900">
              <option value="">Pilih akun lawan debit/kredit</option>
              {accounts.map(account => <option key={account.id} value={account.id}>
                {account.accountCode} — {account.accountName} ({account.accountType})
              </option>)}
            </select>
            <span className="text-xs font-normal text-slate-500">Jurnal manual: Debit akun aset / Kredit akun lawan ini.</span>
          </label>
        </div> : <div className="mt-4">
          <label className="grid max-w-2xl gap-1 text-sm font-medium text-slate-700">
            Baris faktur pembelian
            <select required value={purchaseLineId} onChange={event => selectPurchaseLine(event.target.value)}
              className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900">
              <option value="">Pilih baris aset dari faktur Posted</option>
              {purchaseLines.map(line => <option key={line.lineId} value={line.lineId}>
                {line.invoiceNumber} · {line.supplierName} · {line.description} · sisa {rupiah(line.remainingAmount)}
              </option>)}
            </select>
          </label>
          {selectedLine ? <div className="mt-3 rounded-lg bg-slate-50 p-3 text-sm text-slate-700">
            <p>Akun aset: <strong>{selectedLine.accountCode} — {selectedLine.accountName}</strong></p>
            <p>Nilai bersih dialokasikan: {rupiah(selectedLine.allocatedNetAmount)} · sudah dikapitalisasi {rupiah(selectedLine.capitalizedAmount)}</p>
            <p>Maksimum harga perolehan aset ini: <strong>{rupiah(selectedLine.remainingAmount)}</strong></p>
          </div> : null}
          {!loading && purchaseLines.length === 0 ? <p className="mt-3 rounded-lg border border-amber-200 bg-amber-50 p-3 text-sm text-amber-900">
            Tidak ada baris faktur pembelian Posted dengan akun Aset yang masih memiliki sisa nilai.
          </p> : null}
        </div>}
      </section>

      <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
        <h2 className="mb-4 font-semibold text-slate-900">Identitas & perolehan</h2>
        <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
          <label className="grid gap-1 text-sm font-medium text-slate-700">Nama aset
            <input required maxLength={200} value={assetName} onChange={event => setAssetName(event.target.value)}
              className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
          </label>
          <label className="grid gap-1 text-sm font-medium text-slate-700">Kategori
            <select required value={categoryId} onChange={event => selectCategory(event.target.value)}
              className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900">
              <option value="">Pilih kategori aktif</option>
              {categories.map(category => <option key={category.id} value={category.id}>
                {category.categoryCode} — {category.categoryName}
              </option>)}
            </select>
            {categories.length === 0 && !loading ? <span className="text-xs font-normal text-rose-700">
              Buat kategori terlebih dahulu di menu Kategori.
            </span> : null}
          </label>
          <label className="grid gap-1 text-sm font-medium text-slate-700">Tanggal perolehan
            <input required type="date" value={acquisitionDate} onChange={event => setAcquisitionDate(event.target.value)}
              className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
          </label>
          <label className="grid gap-1 text-sm font-medium text-slate-700">Harga perolehan (IDR)
            <input required type="number" min="0.01" step="0.01" value={acquisitionCost}
              onChange={event => setAcquisitionCost(event.target.value)}
              className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
          </label>
          <label className="grid gap-1 text-sm font-medium text-slate-700">Nilai residu (IDR)
            <input required type="number" min="0" step="0.01" value={residualValue}
              onChange={event => setResidualValue(event.target.value)}
              className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
          </label>
          <label className="grid gap-1 text-sm font-medium text-slate-700">Masa manfaat (bulan)
            <input required type="number" min="1" max="1200" step="1" value={usefulLifeMonths}
              onChange={event => setUsefulLifeMonths(event.target.value)}
              className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
          </label>
          <label className="grid gap-1 text-sm font-medium text-slate-700">Metode
            <input disabled value="Straight-line (penuh bulan)"
              className="rounded-lg border border-slate-200 bg-slate-50 px-3 py-2 text-slate-600" />
          </label>
          <label className="grid gap-1 text-sm font-medium text-slate-700">Lokasi
            <input maxLength={200} value={location} onChange={event => setLocation(event.target.value)}
              className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
          </label>
          <label className="grid gap-1 text-sm font-medium text-slate-700">Nomor seri
            <input maxLength={100} value={serialNumber} onChange={event => setSerialNumber(event.target.value)}
              className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
          </label>
          <label className="grid gap-1 text-sm font-medium text-slate-700">Referensi pemasok
            <input maxLength={100} value={supplierReference} onChange={event => setSupplierReference(event.target.value)}
              className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
          </label>
          <label className="grid gap-1 text-sm font-medium text-slate-700 md:col-span-2 xl:col-span-3">Deskripsi
            <textarea maxLength={1000} value={description} onChange={event => setDescription(event.target.value)}
              className="min-h-24 rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
          </label>
        </div>
      </section>

      <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
        <h2 className="mb-2 font-semibold text-slate-900">Akun & kebijakan dari kategori</h2>
        {selectedCategory ? <div className="grid gap-3 text-sm text-slate-700 md:grid-cols-2 xl:grid-cols-4">
          <p><span className="block text-xs uppercase tracking-wide text-slate-500">Akun aset</span>
            {selectedLine ? `${selectedLine.accountCode} — ${selectedLine.accountName}` :
              `${selectedCategory.assetAccount.accountCode} — ${selectedCategory.assetAccount.accountName}`}</p>
          <p><span className="block text-xs uppercase tracking-wide text-slate-500">Akumulasi penyusutan</span>
            {selectedCategory.accumulatedDepreciationAccount.accountCode} — {selectedCategory.accumulatedDepreciationAccount.accountName}</p>
          <p><span className="block text-xs uppercase tracking-wide text-slate-500">Beban penyusutan</span>
            {selectedCategory.depreciationExpenseAccount.accountCode} — {selectedCategory.depreciationExpenseAccount.accountName}</p>
          <p><span className="block text-xs uppercase tracking-wide text-slate-500">Gain / loss pelepasan</span>
            {selectedCategory.gainOnDisposalAccount ? `${selectedCategory.gainOnDisposalAccount.accountCode} / ` : "— / "}
            {selectedCategory.lossOnDisposalAccount?.accountCode ?? "—"}</p>
        </div> : <p className="text-sm text-slate-500">Pilih kategori untuk melihat akun default.</p>}
        <p className="mt-3 text-xs text-slate-500">
          Penyusutan straight-line penuh bulan. Penyusutan pertama dimulai pada bulan kalender setelah
          tanggal kapitalisasi; backend menghitung dan menyimpan jadwal.
        </p>
      </section>

      <div className="flex flex-wrap gap-3">
        <button disabled={busy} className="rounded-lg bg-slate-900 px-5 py-2.5 text-sm font-semibold text-white hover:bg-slate-700 disabled:opacity-50">
          {busy ? "Menyimpan…" : "Simpan sebagai Draft"}
        </button>
        <Link href="/fixed-assets" className="rounded-lg border border-slate-300 px-5 py-2.5 text-sm font-semibold text-slate-700 hover:bg-slate-50">
          Batal
        </Link>
      </div>
    </form>
  </div>;
}
