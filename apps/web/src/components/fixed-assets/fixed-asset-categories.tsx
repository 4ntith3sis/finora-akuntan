"use client";

import { useCallback, useEffect, useState, type FormEvent } from "react";
import { adminApi, type SessionUser } from "@/lib/api/auth";
import {
  type AccountOption,
  type FixedAssetCategory,
} from "./fixed-asset-types";
import { EmptyRow, FaError, FaNotice, FixedAssetNav, canWriteAssets } from "./fixed-asset-ui";

type CategoryList = { items: FixedAssetCategory[]; total: number };
type AccountList = { items: AccountOption[]; total: number };

type CategoryForm = {
  categoryCode: string;
  categoryName: string;
  description: string;
  assetAccountId: string;
  accumulatedDepreciationAccountId: string;
  depreciationExpenseAccountId: string;
  gainOnDisposalAccountId: string;
  lossOnDisposalAccountId: string;
  defaultUsefulLifeMonths: string;
};

const emptyForm: CategoryForm = {
  categoryCode: "",
  categoryName: "",
  description: "",
  assetAccountId: "",
  accumulatedDepreciationAccountId: "",
  depreciationExpenseAccountId: "",
  gainOnDisposalAccountId: "",
  lossOnDisposalAccountId: "",
  defaultUsefulLifeMonths: "12",
};

export function FixedAssetCategoriesPanel({ user }: { user: SessionUser }) {
  const canWrite = canWriteAssets(user);
  const [categories, setCategories] = useState<FixedAssetCategory[]>([]);
  const [accounts, setAccounts] = useState<AccountOption[]>([]);
  const [search, setSearch] = useState("");
  const [active, setActive] = useState("");
  const [editing, setEditing] = useState<FixedAssetCategory | null>(null);
  const [form, setForm] = useState<CategoryForm>(emptyForm);
  const [showForm, setShowForm] = useState(false);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const load = useCallback(async () => {
    try {
      setError("");
      const params = new URLSearchParams({ page: "1", pageSize: "100" });
      if (search) params.set("search", search);
      if (active) params.set("active", active);
      const [categoryData, accountData] = await Promise.all([
        adminApi<CategoryList>(`fixed-assets/categories?${params.toString()}`),
        adminApi<AccountList>("accounts?active=true&page=1&pageSize=100"),
      ]);
      setCategories(categoryData.items);
      setAccounts(accountData.items.filter(item => item.isActive && !item.isHeader));
      setLoading(false);
    } catch (cause) {
      setLoading(false);
      setError(cause instanceof Error ? cause.message : "Gagal memuat kategori aset.");
    }
  }, [active, search]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  function beginCreate() {
    setEditing(null);
    setForm(emptyForm);
    setError("");
    setNotice("");
    setShowForm(true);
  }

  function beginEdit(category: FixedAssetCategory) {
    setEditing(category);
    setForm({
      categoryCode: category.categoryCode,
      categoryName: category.categoryName,
      description: category.description ?? "",
      assetAccountId: category.assetAccount.id,
      accumulatedDepreciationAccountId: category.accumulatedDepreciationAccount.id,
      depreciationExpenseAccountId: category.depreciationExpenseAccount.id,
      gainOnDisposalAccountId: category.gainOnDisposalAccount?.id ?? "",
      lossOnDisposalAccountId: category.lossOnDisposalAccount?.id ?? "",
      defaultUsefulLifeMonths: String(category.defaultUsefulLifeMonths),
    });
    setError("");
    setNotice("");
    setShowForm(true);
  }

  function update<K extends keyof CategoryForm>(key: K, value: CategoryForm[K]) {
    setForm(current => ({ ...current, [key]: value }));
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setError("");
    setNotice("");
    const life = Number(form.defaultUsefulLifeMonths || 0);
    if (!form.categoryCode.trim()) { setError("Kode kategori wajib diisi."); return; }
    if (!form.categoryName.trim()) { setError("Nama kategori wajib diisi."); return; }
    if (!form.assetAccountId || !form.accumulatedDepreciationAccountId || !form.depreciationExpenseAccountId) {
      setError("Akun aset, akumulasi penyusutan, dan beban penyusutan wajib dipilih."); return;
    }
    if (form.assetAccountId === form.accumulatedDepreciationAccountId) {
      setError("Akun aset dan akumulasi penyusutan tidak boleh sama."); return;
    }
    if (!Number.isInteger(life) || life < 1 || life > 1200) {
      setError("Masa manfaat default harus bilangan bulat 1 sampai 1200 bulan."); return;
    }
    setBusy(true);
    try {
      const body = {
        categoryCode: form.categoryCode.trim(),
        categoryName: form.categoryName.trim(),
        description: form.description.trim() || null,
        assetAccountId: form.assetAccountId,
        accumulatedDepreciationAccountId: form.accumulatedDepreciationAccountId,
        depreciationExpenseAccountId: form.depreciationExpenseAccountId,
        gainOnDisposalAccountId: form.gainOnDisposalAccountId || null,
        lossOnDisposalAccountId: form.lossOnDisposalAccountId || null,
        defaultUsefulLifeMonths: life,
        defaultDepreciationMethod: "StraightLine",
      };
      await adminApi(editing ? `fixed-assets/categories/${editing.id}` : "fixed-assets/categories", {
        method: editing ? "PUT" : "POST",
        body,
      });
      setNotice(editing ? "Kategori aset diperbarui." : "Kategori aset dibuat.");
      setShowForm(false);
      setEditing(null);
      await load();
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Kategori aset gagal disimpan.");
    } finally {
      setBusy(false);
    }
  }

  async function toggle(category: FixedAssetCategory) {
    setBusy(true);
    setError("");
    setNotice("");
    try {
      await adminApi(`fixed-assets/categories/${category.id}/status`, {
        method: "PATCH",
        body: { isActive: !category.isActive },
      });
      setNotice(`Kategori ${category.categoryCode} ${category.isActive ? "dinonaktifkan" : "diaktifkan"}.`);
      await load();
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Status kategori gagal diubah.");
    } finally {
      setBusy(false);
    }
  }

  const assetAccounts = accounts.filter(item => item.accountType === "Asset");
  const expenseAccounts = accounts.filter(item => item.accountType === "Expense");
  const revenueAccounts = accounts.filter(item => item.accountType === "Revenue");

  return <div>
    <FixedAssetNav active="categories" />
    <div className="mb-5 flex flex-wrap items-start justify-between gap-3">
      <div>
        <h1 className="text-2xl font-semibold text-slate-900">Kategori aset tetap</h1>
        <p className="mt-1 max-w-3xl text-sm text-slate-600">
          Kategori menyimpan akun default dan masa manfaat. Nilai disalin ke aset saat dibuat sehingga
          perubahan kategori tidak mengubah histori.
        </p>
      </div>
      {canWrite ? <button type="button" onClick={beginCreate}
        className="rounded-lg bg-slate-900 px-4 py-2.5 text-sm font-semibold text-white hover:bg-slate-700">
        Tambah kategori
      </button> : null}
    </div>

    <FaError message={error} />
    <FaNotice message={notice} />

    {showForm && canWrite ? <form onSubmit={submit} className="mb-5 rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
      <div className="mb-4 flex items-center justify-between gap-3">
        <h2 className="font-semibold text-slate-900">{editing ? `Ubah ${editing.categoryCode}` : "Kategori baru"}</h2>
        <button type="button" onClick={() => { setShowForm(false); setEditing(null); }}
          className="text-sm font-medium text-slate-600 hover:text-slate-900">Tutup</button>
      </div>
      <div className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
        <label className="grid gap-1 text-sm font-medium text-slate-700">Kode kategori
          <input required maxLength={32} value={form.categoryCode}
            onChange={event => update("categoryCode", event.target.value.toUpperCase())}
            placeholder="ELK"
            className="rounded-lg border border-slate-300 px-3 py-2 font-mono text-slate-900" />
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700">Nama kategori
          <input required maxLength={150} value={form.categoryName}
            onChange={event => update("categoryName", event.target.value)}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700">Masa manfaat default (bulan)
          <input required type="number" min="1" max="1200" step="1" value={form.defaultUsefulLifeMonths}
            onChange={event => update("defaultUsefulLifeMonths", event.target.value)}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700">Akun aset
          <select required value={form.assetAccountId} onChange={event => update("assetAccountId", event.target.value)}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900">
            <option value="">Pilih akun aset</option>
            {assetAccounts.map(account => <option key={account.id} value={account.id}>
              {account.accountCode} — {account.accountName}
            </option>)}
          </select>
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700">Akun akumulasi penyusutan
          <select required value={form.accumulatedDepreciationAccountId}
            onChange={event => update("accumulatedDepreciationAccountId", event.target.value)}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900">
            <option value="">Pilih akun akumulasi</option>
            {assetAccounts.map(account => <option key={account.id} value={account.id}>
              {account.accountCode} — {account.accountName}
            </option>)}
          </select>
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700">Akun beban penyusutan
          <select required value={form.depreciationExpenseAccountId}
            onChange={event => update("depreciationExpenseAccountId", event.target.value)}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900">
            <option value="">Pilih akun beban</option>
            {expenseAccounts.map(account => <option key={account.id} value={account.id}>
              {account.accountCode} — {account.accountName}
            </option>)}
          </select>
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700">Akun gain pelepasan (opsional)
          <select value={form.gainOnDisposalAccountId}
            onChange={event => update("gainOnDisposalAccountId", event.target.value)}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900">
            <option value="">Tidak ada / pilih saat pelepasan</option>
            {revenueAccounts.map(account => <option key={account.id} value={account.id}>
              {account.accountCode} — {account.accountName}
            </option>)}
          </select>
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700">Akun loss pelepasan (opsional)
          <select value={form.lossOnDisposalAccountId}
            onChange={event => update("lossOnDisposalAccountId", event.target.value)}
            className="rounded-lg border border-slate-300 px-3 py-2 text-slate-900">
            <option value="">Tidak ada / pilih saat pelepasan</option>
            {expenseAccounts.map(account => <option key={account.id} value={account.id}>
              {account.accountCode} — {account.accountName}
            </option>)}
          </select>
        </label>
        <label className="grid gap-1 text-sm font-medium text-slate-700 md:col-span-2 xl:col-span-3">Deskripsi
          <textarea maxLength={500} value={form.description}
            onChange={event => update("description", event.target.value)}
            className="min-h-20 rounded-lg border border-slate-300 px-3 py-2 text-slate-900" />
        </label>
      </div>
      <div className="mt-4 flex gap-2">
        <button disabled={busy} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">
          {busy ? "Menyimpan…" : "Simpan kategori"}
        </button>
        <button type="button" onClick={() => { setShowForm(false); setEditing(null); }}
          className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Batal</button>
      </div>
      <p className="mt-3 text-xs text-slate-500">
        Akun gain harus bertipe Revenue dan akun loss bertipe Expense. Backend memvalidasi tipe akun,
        bukan nama akun.
      </p>
    </form> : null}

    <section className="mb-4 flex flex-wrap gap-3 rounded-xl border border-slate-200 bg-white p-4 shadow-sm">
      <input aria-label="Cari kategori" value={search} onChange={event => setSearch(event.target.value)}
        placeholder="Cari kode atau nama kategori"
        className="min-w-52 flex-1 rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
      <select aria-label="Filter status kategori" value={active} onChange={event => setActive(event.target.value)}
        className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
        <option value="">Semua status</option>
        <option value="true">Aktif</option>
        <option value="false">Nonaktif</option>
      </select>
    </section>

    <section className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
      <div className="overflow-x-auto">
        <table className="w-full min-w-[1050px] text-left text-sm">
          <thead className="border-b border-slate-200 bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
            <tr>
              <th className="px-4 py-3">Kategori</th>
              <th className="px-4 py-3">Akun default</th>
              <th className="px-4 py-3">Umur</th>
              <th className="px-4 py-3 text-right">Aset</th>
              <th className="px-4 py-3">Status</th>
              {canWrite ? <th className="px-4 py-3">Tindakan</th> : null}
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {loading ? <EmptyRow colSpan={canWrite ? 6 : 5}>Memuat kategori…</EmptyRow>
              : categories.length > 0 ? categories.map(category => <tr key={category.id} className="hover:bg-slate-50">
                <td className="px-4 py-3">
                  <p className="font-mono text-xs text-slate-500">{category.categoryCode}</p>
                  <p className="font-semibold text-slate-900">{category.categoryName}</p>
                  {category.description ? <p className="text-xs text-slate-500">{category.description}</p> : null}
                </td>
                <td className="px-4 py-3 text-slate-700">
                  <p><span className="text-xs text-slate-500">Aset:</span> {category.assetAccount.accountCode} — {category.assetAccount.accountName}</p>
                  <p><span className="text-xs text-slate-500">Akumulasi:</span> {category.accumulatedDepreciationAccount.accountCode}</p>
                  <p><span className="text-xs text-slate-500">Beban:</span> {category.depreciationExpenseAccount.accountCode}</p>
                </td>
                <td className="px-4 py-3 text-slate-700">{category.defaultUsefulLifeMonths} bulan<p className="text-xs text-slate-500">Straight-line</p></td>
                <td className="px-4 py-3 text-right text-slate-700">{category.assetCount}</td>
                <td className="px-4 py-3">
                  <span className={`inline-flex rounded-full px-2 py-1 text-xs font-medium ${category.isActive ? "bg-emerald-50 text-emerald-800" : "bg-slate-100 text-slate-600"}`}>
                    {category.isActive ? "Aktif" : "Nonaktif"}
                  </span>
                </td>
                {canWrite ? <td className="px-4 py-3">
                  <div className="flex flex-wrap gap-2">
                    <button type="button" disabled={busy} onClick={() => beginEdit(category)}
                      className="text-sm font-medium text-teal-800 hover:underline">Ubah</button>
                    <button type="button" disabled={busy} onClick={() => void toggle(category)}
                      className="text-sm font-medium text-slate-600 hover:underline">
                      {category.isActive ? "Nonaktifkan" : "Aktifkan"}
                    </button>
                  </div>
                </td> : null}
              </tr>) : <EmptyRow colSpan={canWrite ? 6 : 5}>Belum ada kategori aset.</EmptyRow>}
          </tbody>
        </table>
      </div>
    </section>
  </div>;
}
