"use client";

import { useEffect, useMemo, useState, type FormEvent } from "react";
import { useRouter } from "next/navigation";
import { adminApi, type SessionUser } from "@/lib/api/auth";
import { type Paged, rupiah } from "@/components/journal/journal-types";
import { InvoiceNav } from "./invoice-nav";
import {
  type AccountOption,
  type InvoiceDetailDto,
  type InvoiceFormInput,
  type InvoiceKind,
  type InvoiceLineInput,
  type InvoicePartyOption,
  type InvoiceRecord,
  invoiceApiPath,
  invoiceLabel,
  invoicePagePath,
  normalizeInvoiceDetail,
  partyLabel,
  previewTotals,
  roundMoney,
} from "./invoice-types";

type DraftLine = {
  key: string;
  description: string;
  quantity: string;
  unit: string;
  unitPrice: string;
  discountAmount: string;
  accountId: string;
};

type PartyDto = {
  id: string;
  name: string;
  paymentTermsDays: number;
  customerCode?: string;
  supplierCode?: string;
};

const message = (cause: unknown, fallback: string): string =>
  cause instanceof Error ? cause.message : fallback;

const today = (): string => new Date().toISOString().slice(0, 10);

const newLine = (accountId = ""): DraftLine => ({
  key: crypto.randomUUID(),
  description: "",
  quantity: "1",
  unit: "",
  unitPrice: "0",
  discountAmount: "0",
  accountId,
});

const numberValue = (value: string): number => {
  const parsed = Number(value.replace(",", "."));
  return Number.isFinite(parsed) ? parsed : 0;
};

const lineInputs = (lines: DraftLine[]): InvoiceLineInput[] => lines.map(line => ({
  description: line.description.trim(),
  quantity: numberValue(line.quantity),
  unit: line.unit.trim() || null,
  unitPrice: numberValue(line.unitPrice),
  discountAmount: numberValue(line.discountAmount),
  accountId: line.accountId,
}));

function initialLines(record?: InvoiceRecord): DraftLine[] {
  if (!record || record.lines.length === 0) return [newLine()];
  return record.lines.map(line => ({
    key: crypto.randomUUID(),
    description: line.description,
    quantity: String(line.quantity),
    unit: line.unit ?? "",
    unitPrice: String(line.unitPrice),
    discountAmount: String(line.discountAmount),
    accountId: line.accountId,
  }));
}

/** Form create/edit draft dengan pratinjau total. Total otoritatif tetap dari respons backend. */
export function InvoiceEditor({
  kind,
  user,
  initial,
  onSaved,
  onCancel,
}: {
  kind: InvoiceKind;
  user: SessionUser;
  initial?: InvoiceRecord;
  onSaved: (record: InvoiceRecord) => void;
  onCancel?: () => void;
}) {
  const canWrite = user.roles.includes("Administrator") || user.roles.includes("Accountant");
  const [parties, setParties] = useState<InvoicePartyOption[]>([]);
  const [lineAccounts, setLineAccounts] = useState<AccountOption[]>([]);
  const [subledgerAccounts, setSubledgerAccounts] = useState<AccountOption[]>([]);
  const [partyId, setPartyId] = useState(initial?.partyId ?? "");
  const [supplierReference, setSupplierReference] = useState(initial?.supplierInvoiceReference ?? "");
  const [invoiceDate, setInvoiceDate] = useState(initial?.invoiceDate ?? today());
  const [dueDate, setDueDate] = useState(initial?.dueDate ?? "");
  const [description, setDescription] = useState(initial?.description ?? "");
  const [referenceNumber, setReferenceNumber] = useState(initial?.referenceNumber ?? "");
  const [discountAmount, setDiscountAmount] = useState(String(initial?.discountAmount ?? 0));
  const [subledgerAccountId, setSubledgerAccountId] = useState(initial?.subledgerAccountId ?? "");
  const [lines, setLines] = useState<DraftLine[]>(() => initialLines(initial));
  const [loadingOptions, setLoadingOptions] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  useEffect(() => {
    let active = true;
    const partyPath = kind === "sales"
      ? "customers?active=true&page=1&pageSize=100"
      : "suppliers?active=true&page=1&pageSize=100";
    const accountPaths = kind === "sales"
      ? ["accounts?type=Revenue&active=true&header=false&page=1&pageSize=100",
         "accounts?type=Asset&active=true&header=false&page=1&pageSize=100"]
      : ["accounts?type=Expense&active=true&header=false&page=1&pageSize=100",
         "accounts?type=Asset&active=true&header=false&page=1&pageSize=100",
         "accounts?type=Liability&active=true&header=false&page=1&pageSize=100"];
    void Promise.all([
      adminApi<Paged<PartyDto>>(partyPath),
      ...accountPaths.map(path => adminApi<Paged<AccountOption>>(path)),
    ]).then(([partyResult, ...accountResults]) => {
      if (!active) return;
      setParties(partyResult.items.map(party => ({
        id: party.id,
        code: party.customerCode ?? party.supplierCode ?? "",
        name: party.name,
        paymentTermsDays: party.paymentTermsDays,
      })));
      const nextLineAccounts = kind === "sales"
        ? (accountResults[0]?.items ?? [])
        : [...(accountResults[0]?.items ?? []), ...(accountResults[1]?.items ?? [])];
      setLineAccounts(nextLineAccounts);
      setSubledgerAccounts(kind === "sales"
        ? (accountResults[1]?.items ?? [])
        : (accountResults[2]?.items ?? []));
      setLines(current => current.map(line => line.accountId
        ? line
        : { ...line, accountId: nextLineAccounts[0]?.id ?? "" }));
      setLoadingOptions(false);
    }).catch(cause => {
      if (active) { setLoadingOptions(false); setError(message(cause, "Gagal memuat pilihan data.")); }
    });
    return () => { active = false; };
  }, [kind]);

  const inputs = useMemo(() => lineInputs(lines), [lines]);
  const totals = useMemo(() => previewTotals(inputs, numberValue(discountAmount)), [inputs, discountAmount]);

  if (!canWrite) {
    return (
      <div className="rounded-xl border border-amber-200 bg-amber-50 p-5 text-sm text-amber-900">
        Peran Anda hanya dapat membaca data. Hanya Administrator dan Accountant yang dapat
        membuat atau mengubah draft faktur.
      </div>
    );
  }

  function updateLine(key: string, patch: Partial<DraftLine>) {
    setLines(current => current.map(line => line.key === key ? { ...line, ...patch } : line));
  }

  function removeLine(key: string) {
    setLines(current => current.length === 1 ? current : current.filter(line => line.key !== key));
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setError("");
    if (!partyId) { setError(`${partyLabel(kind)} wajib dipilih.`); return; }
    if (!description.trim()) { setError("Keterangan wajib diisi."); return; }
    if (inputs.length === 0) { setError("Minimal satu baris faktur."); return; }
    if (inputs.some(line => !line.description || line.quantity <= 0 || line.unitPrice < 0
      || line.discountAmount < 0 || !line.accountId)) {
      setError("Periksa kembali baris: keterangan, kuantitas, harga, diskon, dan akun wajib valid.");
      return;
    }
    const body = buildRequest(kind, {
      partyId,
      supplierInvoiceReference: supplierReference.trim() || null,
      invoiceDate,
      dueDate: dueDate || null,
      description: description.trim(),
      referenceNumber: referenceNumber.trim() || null,
      discountAmount: roundMoney(numberValue(discountAmount)),
      subledgerAccountId: subledgerAccountId || null,
      lines: inputs,
    });
    setBusy(true);
    try {
      const path = initial ? `${invoiceApiPath(kind)}/${initial.id}` : invoiceApiPath(kind);
      const dto = await adminApi<InvoiceDetailDto>(path, {
        method: initial ? "PUT" : "POST",
        body,
      });
      onSaved(normalizeInvoiceDetail(kind, dto));
    } catch (cause) {
      setError(message(cause, initial ? "Draft faktur gagal diperbarui." : "Draft faktur gagal dibuat."));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form onSubmit={submit} className="space-y-5">
      {error ? <div className="rounded-lg border border-rose-200 bg-rose-50 p-3 text-sm text-rose-800">{error}</div> : null}
      <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
        <h2 className="mb-4 text-lg font-semibold text-slate-900">Informasi dokumen</h2>
        <div className="grid gap-4 md:grid-cols-2">
          <label className="text-sm font-medium text-slate-700">
            {partyLabel(kind)} *
            <select required value={partyId} onChange={event => setPartyId(event.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
              <option value="">Pilih {partyLabel(kind).toLowerCase()}</option>
              {parties.map(party => (
                <option key={party.id} value={party.id}>{party.code} — {party.name}</option>
              ))}
            </select>
          </label>
          {kind === "purchase" ? (
            <label className="text-sm font-medium text-slate-700">
              Referensi faktur pemasok
              <input maxLength={100} value={supplierReference}
                onChange={event => setSupplierReference(event.target.value)}
                placeholder="Nomor dokumen dari pemasok (opsional)"
                className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
            </label>
          ) : (
            <label className="text-sm font-medium text-slate-700">
              Nomor referensi
              <input maxLength={100} value={referenceNumber}
                onChange={event => setReferenceNumber(event.target.value)}
                placeholder="Referensi internal (opsional)"
                className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
            </label>
          )}
          <label className="text-sm font-medium text-slate-700">
            Tanggal faktur *
            <input required type="date" value={invoiceDate}
              onChange={event => setInvoiceDate(event.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
          </label>
          <label className="text-sm font-medium text-slate-700">
            Jatuh tempo
            <input type="date" value={dueDate} min={invoiceDate}
              onChange={event => setDueDate(event.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
            <span className="mt-1 block text-xs font-normal text-slate-500">
              Kosongkan untuk memakai termin {partyLabel(kind).toLowerCase()} dari backend.
            </span>
          </label>
          <label className="text-sm font-medium text-slate-700 md:col-span-2">
            Keterangan *
            <input required maxLength={500} value={description}
              onChange={event => setDescription(event.target.value)}
              placeholder="Uraian faktur"
              className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
          </label>
          {kind === "purchase" ? (
            <label className="text-sm font-medium text-slate-700 md:col-span-2">
              Nomor referensi internal
              <input maxLength={100} value={referenceNumber}
                onChange={event => setReferenceNumber(event.target.value)}
                placeholder="Referensi internal (opsional)"
                className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
            </label>
          ) : null}
          <label className="text-sm font-medium text-slate-700">
            {kind === "sales" ? "Akun piutang (opsional)" : "Akun utang (opsional)"}
            <select value={subledgerAccountId} onChange={event => setSubledgerAccountId(event.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900">
              <option value="">Gunakan akun bawaan backend</option>
              {subledgerAccounts.map(account => (
                <option key={account.id} value={account.id}>{account.accountCode} — {account.accountName}</option>
              ))}
            </select>
          </label>
          <label className="text-sm font-medium text-slate-700">
            Diskon header
            <input type="number" min="0" step="0.01" value={discountAmount}
              onChange={event => setDiscountAmount(event.target.value)}
              className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900" />
          </label>
        </div>
      </section>

      <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
        <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
          <h2 className="text-lg font-semibold text-slate-900">Baris faktur</h2>
          <button type="button" onClick={() => setLines(current => [...current, newLine(lineAccounts[0]?.id ?? "")])}
            className="rounded-lg border border-slate-300 px-3 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50">
            Tambah baris
          </button>
        </div>
        <div className="overflow-x-auto">
          <table className="w-full min-w-[980px] text-left text-sm">
            <thead className="border-b border-slate-200 text-xs uppercase tracking-wide text-slate-500">
              <tr>
                <th className="px-2 py-2">Keterangan</th>
                <th className="px-2 py-2">Akun</th>
                <th className="px-2 py-2">Qty</th>
                <th className="px-2 py-2">Satuan</th>
                <th className="px-2 py-2">Harga</th>
                <th className="px-2 py-2">Diskon</th>
                <th className="px-2 py-2 text-right">Jumlah</th>
                <th className="px-2 py-2" />
              </tr>
            </thead>
            <tbody>
              {lines.map((line, index) => {
                const preview = lineInputs([line])[0];
                const amount = previewTotals([preview], 0).subtotal;
                return (
                  <tr key={line.key} className="border-b border-slate-100 align-top">
                    <td className="px-2 py-2">
                      <input required value={line.description}
                        onChange={event => updateLine(line.key, { description: event.target.value })}
                        aria-label={`Keterangan baris ${index + 1}`}
                        className="w-full rounded-lg border border-slate-300 px-2 py-1.5 text-sm" />
                    </td>
                    <td className="px-2 py-2">
                      <select required value={line.accountId}
                        onChange={event => updateLine(line.key, { accountId: event.target.value })}
                        aria-label={`Akun baris ${index + 1}`}
                        className="w-full rounded-lg border border-slate-300 px-2 py-1.5 text-sm">
                        <option value="">Pilih akun</option>
                        {lineAccounts.map(account => (
                          <option key={account.id} value={account.id}>
                            {account.accountCode} — {account.accountName}
                          </option>
                        ))}
                      </select>
                    </td>
                    <td className="px-2 py-2">
                      <input required type="number" min="0.0001" step="0.0001" value={line.quantity}
                        onChange={event => updateLine(line.key, { quantity: event.target.value })}
                        aria-label={`Kuantitas baris ${index + 1}`}
                        className="w-24 rounded-lg border border-slate-300 px-2 py-1.5 text-sm" />
                    </td>
                    <td className="px-2 py-2">
                      <input value={line.unit} maxLength={20}
                        onChange={event => updateLine(line.key, { unit: event.target.value })}
                        aria-label={`Satuan baris ${index + 1}`}
                        className="w-20 rounded-lg border border-slate-300 px-2 py-1.5 text-sm" />
                    </td>
                    <td className="px-2 py-2">
                      <input required type="number" min="0" step="0.01" value={line.unitPrice}
                        onChange={event => updateLine(line.key, { unitPrice: event.target.value })}
                        aria-label={`Harga baris ${index + 1}`}
                        className="w-32 rounded-lg border border-slate-300 px-2 py-1.5 text-sm" />
                    </td>
                    <td className="px-2 py-2">
                      <input type="number" min="0" step="0.01" value={line.discountAmount}
                        onChange={event => updateLine(line.key, { discountAmount: event.target.value })}
                        aria-label={`Diskon baris ${index + 1}`}
                        className="w-28 rounded-lg border border-slate-300 px-2 py-1.5 text-sm" />
                    </td>
                    <td className="px-2 py-2 text-right font-medium text-slate-800">{rupiah(amount)}</td>
                    <td className="px-2 py-2">
                      <button type="button" disabled={lines.length === 1}
                        onClick={() => removeLine(line.key)}
                        className="rounded-lg border border-rose-200 px-2 py-1.5 text-xs font-medium text-rose-700 disabled:opacity-40">
                        Hapus
                      </button>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
        <div className="mt-5 grid gap-3 sm:grid-cols-3 sm:justify-items-end">
          <div className="text-sm text-slate-600">Subtotal</div>
          <div className="text-sm text-slate-600">Diskon header</div>
          <div className="text-sm font-semibold text-slate-900">Total</div>
          <div className="sm:col-start-1 sm:text-right">{rupiah(totals.subtotal)}</div>
          <div className="sm:text-right">{rupiah(totals.discountAmount)}</div>
          <div className="text-lg font-semibold text-slate-900 sm:text-right">{rupiah(totals.totalAmount)}</div>
        </div>
        <p className="mt-2 text-xs text-slate-500">
          Pratinjau mengikuti rumus backend. Saat disimpan, backend menghitung ulang dan
          menyimpan total otoritatif pada draft.
        </p>
      </section>

      <div className="flex flex-wrap items-center gap-3">
        <button type="submit" disabled={busy || loadingOptions}
          className="rounded-lg bg-slate-900 px-4 py-2.5 text-sm font-semibold text-white hover:bg-slate-700 disabled:opacity-50">
          {busy ? "Menyimpan…" : initial ? "Simpan perubahan draft" : "Simpan draft"}
        </button>
        {onCancel ? (
          <button type="button" onClick={onCancel} disabled={busy}
            className="rounded-lg border border-slate-300 px-4 py-2.5 text-sm font-medium text-slate-700 hover:bg-slate-50">
            Batal
          </button>
        ) : null}
        <span className="text-sm text-slate-500">{invoiceLabel(kind)} baru selalu tersimpan sebagai Draft.</span>
      </div>
    </form>
  );
}

function buildRequest(kind: InvoiceKind, input: InvoiceFormInput): unknown {
  const common = {
    invoiceDate: input.invoiceDate,
    dueDate: input.dueDate,
    description: input.description,
    referenceNumber: input.referenceNumber,
    discountAmount: input.discountAmount,
  };
  if (kind === "sales") {
    return {
      ...common,
      customerId: input.partyId,
      receivableAccountId: input.subledgerAccountId,
      lines: input.lines.map(line => ({
        description: line.description,
        quantity: line.quantity,
        unit: line.unit,
        unitPrice: line.unitPrice,
        discountAmount: line.discountAmount,
        revenueAccountId: line.accountId,
      })),
    };
  }
  return {
    ...common,
    supplierId: input.partyId,
    supplierInvoiceReference: input.supplierInvoiceReference,
    payableAccountId: input.subledgerAccountId,
    lines: input.lines.map(line => ({
      description: line.description,
      quantity: line.quantity,
      unit: line.unit,
      unitPrice: line.unitPrice,
      discountAmount: line.discountAmount,
      accountId: line.accountId,
    })),
  };
}

/** Halaman create faktur: form penuh lalu arahkan ke detail draft. */
export function InvoiceCreatePanel({ kind, user }: { kind: InvoiceKind; user: SessionUser }) {
  const router = useRouter();
  return (
    <div>
      <InvoiceNav kind={kind} active="new" />
      <div className="mb-5">
        <h1 className="text-2xl font-semibold text-slate-900">Buat {invoiceLabel(kind).toLowerCase()}</h1>
        <p className="mt-1 text-sm text-slate-600">
          Draft belum menyentuh jurnal. Nomor faktur dibuat backend saat draft disimpan.
        </p>
      </div>
      <InvoiceEditor kind={kind} user={user}
        onSaved={record => router.push(`${invoicePagePath(kind)}/${record.id}`)} />
    </div>
  );
}
