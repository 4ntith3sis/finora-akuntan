"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { useCallback, useEffect, useMemo, useState, type FormEvent } from "react";
import type { SessionUser } from "@/lib/api/auth";
import { periodEndApi, type AdjustmentInput } from "@/lib/api/period-end";
import {
  type AccountOption,
  canWrite,
  type PeriodEndDetailResponse,
  rupiah,
  tanggal,
  waktu,
} from "./period-end-types";
import {
  ErrorNotice,
  PageTitle,
  PeriodEndNav,
  PeriodEndPage,
  SuccessNotice,
  WorkflowBadge,
} from "./period-end-ui";

type DraftLine = { accountId: string; description: string; debit: string; credit: string };

const blankLine = (): DraftLine => ({ accountId: "", description: "", debit: "", credit: "" });

export function PeriodEndAdjustmentsPageClient() {
  const params = useParams<{ periodId: string }>();
  return <PeriodEndPage loadingLabel="Memuat jurnal penyesuaian…">
    {user => <PeriodEndAdjustmentsPanel user={user} periodId={params.periodId} />}
  </PeriodEndPage>;
}

function PeriodEndAdjustmentsPanel({ user, periodId }: { user: SessionUser; periodId: string }) {
  const writable = canWrite(user);
  const [data, setData] = useState<PeriodEndDetailResponse | null>(null);
  const [accounts, setAccounts] = useState<AccountOption[]>([]);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [journalDate, setJournalDate] = useState("");
  const [description, setDescription] = useState("");
  const [referenceNumber, setReferenceNumber] = useState("");
  const [notes, setNotes] = useState("");
  const [lines, setLines] = useState<DraftLine[]>([blankLine(), blankLine()]);

  const load = useCallback(async () => {
    setLoading(true);
    setError("");
    try {
      const [detail, accountList] = await Promise.all([
        periodEndApi.detail(periodId),
        writable ? periodEndApi.accounts() : Promise.resolve(null),
      ]);
      setData(detail);
      if (accountList) setAccounts(accountList.items);
      setJournalDate(current => current || detail.period.endDate);
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Data penyesuaian gagal dimuat.");
    } finally {
      setLoading(false);
    }
  }, [periodId, writable]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  const totals = useMemo(() => {
    const debit = lines.reduce((sum, line) => sum + (Number(line.debit) || 0), 0);
    const credit = lines.reduce((sum, line) => sum + (Number(line.credit) || 0), 0);
    return { debit, credit, difference: debit - credit };
  }, [lines]);

  function updateLine(index: number, patch: Partial<DraftLine>) {
    setLines(current => current.map((line, i) => i === index ? { ...line, ...patch } : line));
  }

  function removeLine(index: number) {
    setLines(current => current.length <= 2 ? current : current.filter((_, i) => i !== index));
  }

  async function createAdjustment(event: FormEvent) {
    event.preventDefault();
    if (!data) return;
    setError(""); setNotice("");
    if (!journalDate) { setError("Tanggal jurnal wajib diisi."); return; }
    if (journalDate < data.period.startDate || journalDate > data.period.endDate) {
      setError(`Tanggal jurnal harus berada dalam periode ${tanggal(data.period.startDate)} – ${tanggal(data.period.endDate)}.`);
      return;
    }
    if (description.trim().length < 3) { setError("Deskripsi minimal 3 karakter."); return; }
    if (!referenceNumber.trim()) { setError("Referensi jurnal penyesuaian wajib diisi."); return; }
    if (lines.length < 2) { setError("Jurnal penyesuaian memerlukan minimal dua baris."); return; }
    if (totals.debit <= 0 || totals.debit !== totals.credit) {
      setError(`Total debit dan kredit harus seimbang dan lebih dari nol. Selisih saat ini ${rupiah(totals.difference)}.`);
      return;
    }
    const invalid = lines.findIndex(line => !line.accountId || ((Number(line.debit) || 0) <= 0 && (Number(line.credit) || 0) <= 0));
    if (invalid >= 0) { setError(`Baris ${invalid + 1}: pilih akun dan isi tepat satu sisi debit/kredit.`); return; }
    const bothSides = lines.findIndex(line => (Number(line.debit) || 0) > 0 && (Number(line.credit) || 0) > 0);
    if (bothSides >= 0) { setError(`Baris ${bothSides + 1}: hanya satu sisi debit atau kredit yang boleh diisi.`); return; }

    const payload: AdjustmentInput = {
      journalDate,
      description: description.trim(),
      referenceNumber: referenceNumber.trim(),
      notes: notes.trim() || null,
      lines: lines.map(line => ({
        accountId: line.accountId,
        description: line.description.trim() || null,
        debit: Number(line.debit) || 0,
        credit: Number(line.credit) || 0,
      })),
    };
    setBusy(true);
    try {
      await periodEndApi.createAdjustment(periodId, payload);
      setNotice("Jurnal penyesuaian dibuat sebagai Draft. Posting dilakukan melalui halaman General Journal yang sudah ada.");
      setDescription(""); setReferenceNumber(""); setNotes(""); setLines([blankLine(), blankLine()]);
      await load();
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Jurnal penyesuaian gagal dibuat.");
    } finally {
      setBusy(false);
    }
  }

  if (loading && !data) return <p className="text-slate-600">Memuat jurnal penyesuaian…</p>;
  if (!data) return <ErrorNotice message={error || "Detail periode tidak tersedia."} />;

  const canCreate = writable && data.period.fiscalStatus !== "Closed" && data.workflow.status !== "Closed";

  return <section>
    <PeriodEndNav active="dashboard" />
    <PageTitle
      eyebrow="Tutup buku bulanan"
      title={`Jurnal penyesuaian — ${data.period.name}`}
      description="Penyesuaian memakai General Journal Phase 3: dibuat Draft, diperiksa, lalu diposting melalui alur Draft → Posted. Tidak ada pengakuan akrual otomatis."
      actions={<>
        <Link href={`/period-end/${periodId}`} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Detail</Link>
        <Link href={`/period-end/${periodId}/checklist`} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Checklist</Link>
      </>}
    />
    {!writable ? <p className="mb-4 rounded-lg border border-sky-200 bg-sky-50 p-3 text-sm text-sky-900">Mode baca saja: Viewer tidak dapat membuat atau memposting jurnal penyesuaian.</p> : null}
    <ErrorNotice message={error} />
    <SuccessNotice message={notice} />

    <div className="mb-5 flex flex-wrap items-center gap-3 rounded-xl border border-slate-200 bg-white p-4 text-sm text-slate-600">
      <WorkflowBadge status={data.workflow.status} />
      <span>Fiscal Period: <strong>{data.period.fiscalStatus}</strong></span>
      <span>{tanggal(data.period.startDate)} – {tanggal(data.period.endDate)}</span>
    </div>

    {canCreate ? <form onSubmit={createAdjustment} className="mb-6 rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
      <h2 className="text-lg font-bold text-slate-900">Buat penyesuaian baru</h2>
      <p className="mt-1 text-sm text-slate-500">Jurnal disimpan sebagai Draft dan belum mengubah laporan sampai diposting melalui General Journal.</p>
      <div className="mt-4 grid gap-3 sm:grid-cols-2">
        <label className="text-sm font-medium text-slate-700">Tanggal jurnal
          <input type="date" value={journalDate} min={data.period.startDate} max={data.period.endDate} onChange={event => setJournalDate(event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2" required />
        </label>
        <label className="text-sm font-medium text-slate-700">Referensi (wajib)
          <input value={referenceNumber} onChange={event => setReferenceNumber(event.target.value)} maxLength={100} className="mt-1 w-full rounded-lg border px-3 py-2" placeholder="Contoh: ADJ-2026-001" required />
        </label>
        <label className="text-sm font-medium text-slate-700 sm:col-span-2">Deskripsi
          <input value={description} onChange={event => setDescription(event.target.value)} maxLength={500} className="mt-1 w-full rounded-lg border px-3 py-2" placeholder="Contoh: Penyesuaian beban listrik akhir periode" required />
        </label>
        <label className="text-sm font-medium text-slate-700 sm:col-span-2">Catatan penutupan
          <textarea value={notes} onChange={event => setNotes(event.target.value)} rows={2} className="mt-1 w-full rounded-lg border px-3 py-2" placeholder="Konteks audit/operasional (opsional)" />
        </label>
      </div>

      <div className="mt-5 flex flex-wrap items-center justify-between gap-2">
        <h3 className="text-sm font-bold text-slate-900">Baris jurnal</h3>
        <button type="button" onClick={() => setLines(current => [...current, blankLine()])} className="rounded-lg border border-slate-300 px-3 py-1.5 text-xs font-semibold text-slate-700">Tambah baris</button>
      </div>
      <div className="mt-2 space-y-2">
        {lines.map((line, index) => <div key={index} className="grid gap-2 rounded-lg border border-slate-200 p-3 lg:grid-cols-[2fr_2fr_1fr_1fr_auto]">
          <label className="text-xs font-medium text-slate-600">Akun
            <select value={line.accountId} onChange={event => updateLine(index, { accountId: event.target.value })} className="mt-1 w-full rounded-lg border px-2 py-2 text-sm" required>
              <option value="">Pilih akun aktif</option>
              {accounts.map(account => <option key={account.id} value={account.id}>{account.accountCode} — {account.accountName}</option>)}
            </select>
          </label>
          <label className="text-xs font-medium text-slate-600">Keterangan baris
            <input value={line.description} onChange={event => updateLine(index, { description: event.target.value })} className="mt-1 w-full rounded-lg border px-2 py-2 text-sm" />
          </label>
          <label className="text-xs font-medium text-slate-600">Debit
            <input type="number" min="0" step="0.01" value={line.debit} onChange={event => updateLine(index, { debit: event.target.value, credit: event.target.value ? "" : line.credit })} className="mt-1 w-full rounded-lg border px-2 py-2 text-sm" />
          </label>
          <label className="text-xs font-medium text-slate-600">Kredit
            <input type="number" min="0" step="0.01" value={line.credit} onChange={event => updateLine(index, { credit: event.target.value, debit: event.target.value ? "" : line.debit })} className="mt-1 w-full rounded-lg border px-2 py-2 text-sm" />
          </label>
          <button type="button" onClick={() => removeLine(index)} disabled={lines.length <= 2} className="self-end rounded-lg border border-rose-300 px-3 py-2 text-xs font-semibold text-rose-700 disabled:opacity-40">Hapus</button>
        </div>)}
      </div>
      <div className="mt-4 flex flex-wrap items-center justify-between gap-3 rounded-lg bg-slate-50 p-3 text-sm">
        <span>Debit: <strong className="font-mono">{rupiah(totals.debit)}</strong> · Kredit: <strong className="font-mono">{rupiah(totals.credit)}</strong></span>
        <span className={totals.difference === 0 && totals.debit > 0 ? "font-semibold text-emerald-800" : "font-semibold text-rose-700"}>
          {totals.difference === 0 && totals.debit > 0 ? "Seimbang" : `Selisih ${rupiah(totals.difference)}`}
        </span>
      </div>
      <button type="submit" disabled={busy} className="mt-4 rounded-lg bg-[#102a43] px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy ? "Menyimpan…" : "Simpan sebagai Draft"}</button>
    </form> : <div className="mb-6 rounded-xl border border-slate-200 bg-slate-50 p-4 text-sm text-slate-600">
      {writable ? "Periode sudah ditutup; jurnal penyesuaian baru tidak dapat dibuat. Buka kembali periode melalui alur resmi Administrator." : "Viewer hanya dapat membaca daftar penyesuaian."}
    </div>}

    <div className="overflow-x-auto rounded-xl border border-slate-200 bg-white shadow-sm">
      <table className="w-full min-w-[880px] text-left text-sm">
        <thead className="border-b bg-slate-50 text-xs text-slate-500"><tr>
          <th className="p-3">Jurnal</th><th className="p-3">Tanggal</th><th className="p-3">Deskripsi</th><th className="p-3">Status</th><th className="p-3 text-right">Debit</th><th className="p-3 text-right">Kredit</th><th className="p-3">Dibuat</th><th className="p-3">Aksi</th>
        </tr></thead>
        <tbody className="divide-y">
          {data.adjustments.map(row => <tr key={row.id} className="hover:bg-slate-50">
            <td className="p-3 font-mono text-xs font-semibold text-slate-800">{row.journalNumber}</td>
            <td className="p-3 text-xs">{tanggal(row.journalDate)}</td>
            <td className="p-3"><p className="text-slate-800">{row.description}</p>{row.notes ? <p className="mt-1 text-xs text-slate-500">{row.notes}</p> : null}</td>
            <td className="p-3"><span className={`rounded-full px-2 py-1 text-xs font-semibold ${row.status === "Posted" ? "bg-emerald-50 text-emerald-800" : row.status === "Reversed" ? "bg-amber-50 text-amber-800" : "bg-slate-100 text-slate-600"}`}>{row.status}</span></td>
            <td className="p-3 text-right font-mono text-xs">{rupiah(row.totalDebit)}</td>
            <td className="p-3 text-right font-mono text-xs">{rupiah(row.totalCredit)}</td>
            <td className="p-3 text-xs text-slate-500">{row.createdByName ?? "—"}<br />{waktu(row.createdAt)}</td>
            <td className="p-3"><Link href={`/accounting/general-journal/${row.journalEntryId}`} className="text-xs font-semibold text-teal-800">Buka jurnal</Link></td>
          </tr>)}
          {data.adjustments.length === 0 ? <tr><td colSpan={8} className="p-10 text-center text-slate-500">Belum ada jurnal penyesuaian pada periode ini.</td></tr> : null}
        </tbody>
      </table>
    </div>
    {data.adjustments.some(row => row.status === "Draft") ? <p className="mt-3 text-xs text-slate-500">Jurnal Draft belum memengaruhi laporan. Posting hanya dapat dilakukan dari halaman General Journal dan tetap mengikuti validasi periode.</p> : null}
  </section>;
}
