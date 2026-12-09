"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { useCallback, useEffect, useState } from "react";
import type { SessionUser } from "@/lib/api/auth";
import { periodEndApi } from "@/lib/api/period-end";
import {
  canWrite,
  closingBadgeClass,
  closingLabel,
  isAdministrator,
  type PeriodEndDetailResponse,
  tanggal,
  validationBadgeClass,
  validationLabel,
  waktu,
  workflowLabel,
} from "./period-end-types";
import {
  ChecklistTable,
  ClosingSummary,
  ErrorNotice,
  PageTitle,
  PeriodEndNav,
  PeriodEndPage,
  ProgressSteps,
  SuccessNotice,
  SummaryCard,
  WorkflowBadge,
} from "./period-end-ui";

export function PeriodEndDetailPageClient() {
  const params = useParams<{ periodId: string }>();
  return <PeriodEndPage loadingLabel="Memuat detail tutup buku…">
    {user => <PeriodEndDetailPanel user={user} periodId={params.periodId} />}
  </PeriodEndPage>;
}

function PeriodEndDetailPanel({ user, periodId }: { user: SessionUser; periodId: string }) {
  const writable = canWrite(user);
  const admin = isAdministrator(user);
  const [data, setData] = useState<PeriodEndDetailResponse | null>(null);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [reopenReason, setReopenReason] = useState("");
  const [showReopen, setShowReopen] = useState(false);

  const load = useCallback(async () => {
    setLoading(true);
    setError("");
    try {
      setData(await periodEndApi.detail(periodId));
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Detail tutup buku gagal dimuat.");
    } finally {
      setLoading(false);
    }
  }, [periodId]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  async function run(label: string, action: () => Promise<unknown>, message: string, confirmation?: string) {
    if (confirmation && !window.confirm(confirmation)) return;
    setBusy(label); setError(""); setNotice("");
    try {
      await action();
      setNotice(message);
      await load();
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Aksi tutup buku gagal.");
    } finally {
      setBusy("");
    }
  }

  async function start() {
    await run("start", () => periodEndApi.start(periodId), "Tutup buku dimulai.");
  }

  async function validate() {
    await run("validate", () => periodEndApi.validate(periodId), "Validasi backend selesai.");
  }

  async function submit() {
    await run("submit", () => periodEndApi.submit(periodId), "Tutup buku diajukan untuk review.");
  }

  async function approve() {
    await run("approve", () => periodEndApi.approve(periodId), "Tutup buku disetujui dan siap ditutup.");
  }

  async function close() {
    await run("close", () => periodEndApi.close(periodId), "Periode ditutup dan terkunci dari posting.",
      "Tutup periode ini? Validasi final akan dijalankan ulang dan periode akan menolak seluruh posting.");
  }

  async function reopen() {
    if (!reopenReason.trim()) { setError("Alasan pembukaan kembali wajib diisi."); return; }
    await run("reopen", () => periodEndApi.reopen(periodId, reopenReason.trim()),
      "Periode dibuka kembali. Riwayat penutupan tetap tersimpan.",
      "Buka kembali periode ini? Tindakan dicatat pada audit log beserta alasannya.");
    setShowReopen(false);
    setReopenReason("");
  }

  if (loading && !data) return <p className="text-slate-600">Memuat detail tutup buku…</p>;
  if (!data) return <ErrorNotice message={error || "Detail tutup buku tidak tersedia."} />;

  const { period, workflow, latestValidation, closings, validations, adjustments } = data;
  const activeClosing = closings.find(x => x.isActive) ?? null;
  const status = workflow.status;
  const canStart = writable && (status === "NotStarted" || status === "Reopened");
  const canValidate = writable && status === "InProgress";
  const canSubmit = writable && status === "InProgress";
  const canApprove = admin && status === "ReadyForReview";
  const canClose = admin && status === "ReadyToClose";
  const canReopen = admin && status === "Closed";

  return <section>
    <PeriodEndNav active="dashboard" />
    <PageTitle
      eyebrow="Tutup buku bulanan"
      title={period.name}
      description={`${tanggal(period.startDate)} – ${tanggal(period.endDate)} · Fiscal Period ${period.fiscalStatus} · ${period.periodType === "Monthly" ? "per bulan" : "tahunan"}`}
      actions={<>
        <Link href={`/period-end/${period.id}/checklist`} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Checklist</Link>
        <Link href={`/period-end/${period.id}/adjustments`} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Penyesuaian</Link>
        {activeClosing ? <Link href={`/period-end/history/${activeClosing.id}`} className="rounded-lg bg-[#102a43] px-4 py-2 text-sm font-semibold text-white">Laporan penutupan</Link> : null}
      </>}
    />
    {!writable ? <div className="mb-4 rounded-lg border border-sky-200 bg-sky-50 p-3 text-sm text-sky-900">Mode baca saja: Viewer tidak dapat mengubah status workflow.</div> : null}
    <ErrorNotice message={error} />
    <SuccessNotice message={notice} />

    <div className="mb-5 grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
      <SummaryCard label="Status workflow" value={workflowLabel(status)} note="Transisi divalidasi backend" tone={status === "Closed" ? "emerald" : "teal"} />
      <SummaryCard label="Fiscal Period" value={period.fiscalStatus} note="Sumber kebenaran" tone={period.fiscalStatus === "Closed" ? "slate" : "emerald"} />
      <SummaryCard label="Validasi terakhir" value={latestValidation ? validationLabel(latestValidation.overallStatus) : "Belum ada"} note={latestValidation ? waktu(latestValidation.runAt) : "Jalankan validasi backend"} tone={latestValidation?.overallStatus === "Failed" ? "rose" : latestValidation?.overallStatus === "Warning" ? "amber" : "slate"} />
      <SummaryCard label="Penyesuaian" value={String(adjustments.length)} note="Jurnal penyesuaian tercatat" />
    </div>
    <ProgressSteps status={status} />

    <section className="mb-5 rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h2 className="text-lg font-bold text-slate-900">Tindakan workflow</h2>
          <p className="mt-1 text-sm text-slate-600">Setiap perubahan status dicatat ke audit log. Tidak ada tahap yang boleh dilewati.</p>
        </div>
        <WorkflowBadge status={status} />
      </div>
      {data.isValidationStale ? <div role="alert" className="mt-4 rounded-lg border border-amber-300 bg-amber-50 p-3 text-sm text-amber-900">
        Hasil validasi sudah basi. Backend akan menolak pengajuan sampai validasi ulang dijalankan.
      </div> : null}
      <div className="mt-4 flex flex-wrap gap-2">
        {canStart ? <button type="button" onClick={() => void start()} disabled={!!busy} className="rounded-lg bg-[#102a43] px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy === "start" ? "Memulai…" : status === "Reopened" ? "Mulai ulang tutup buku" : "Mulai tutup buku"}</button> : null}
        {canValidate ? <button type="button" onClick={() => void validate()} disabled={!!busy} className="rounded-lg border border-teal-700 px-4 py-2 text-sm font-semibold text-teal-800 disabled:opacity-50">{busy === "validate" ? "Memvalidasi…" : "Jalankan validasi"}</button> : null}
        {canSubmit ? <button type="button" onClick={() => void submit()} disabled={!!busy} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy === "submit" ? "Mengajukan…" : "Ajukan review"}</button> : null}
        {canApprove ? <button type="button" onClick={() => void approve()} disabled={!!busy} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy === "approve" ? "Menyetujui…" : "Setujui"}</button> : null}
        {canClose ? <button type="button" onClick={() => void close()} disabled={!!busy} className="rounded-lg bg-rose-700 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy === "close" ? "Menutup…" : "Tutup periode"}</button> : null}
        {canReopen ? <button type="button" onClick={() => setShowReopen(value => !value)} className="rounded-lg border border-amber-600 px-4 py-2 text-sm font-semibold text-amber-800">{showReopen ? "Batal" : "Buka kembali"}</button> : null}
        {!canStart && !canValidate && !canSubmit && !canApprove && !canClose && !canReopen ? <p className="text-sm text-slate-500">{status === "Closed" ? "Periode sudah ditutup. Hanya Administrator yang dapat membuka kembali." : "Tidak ada tindakan untuk status ini."}</p> : null}
      </div>
      {showReopen ? <div className="mt-4 rounded-lg border border-amber-200 bg-amber-50 p-4">
        <label htmlFor="reopen-reason" className="text-sm font-semibold text-amber-950">Alasan pembukaan kembali <span className="text-rose-700">*</span></label>
        <textarea id="reopen-reason" value={reopenReason} onChange={e => setReopenReason(e.target.value)} rows={3} className="mt-2 w-full rounded-lg border border-amber-300 bg-white px-3 py-2 text-sm" placeholder="Jelaskan alasan operasional/audit yang sah." />
        <button type="button" onClick={() => void reopen()} disabled={!!busy} className="mt-3 rounded-lg bg-amber-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy === "reopen" ? "Membuka…" : "Konfirmasi buka kembali"}</button>
      </div> : null}
    </section>

    <div className="mb-5 grid gap-4 lg:grid-cols-2">
      <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
        <h2 className="text-base font-bold text-slate-900">Validasi terakhir</h2>
        {latestValidation ? <>
          <div className="mt-3 flex flex-wrap items-center gap-2">
            <span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${validationBadgeClass(latestValidation.overallStatus)}`}>{validationLabel(latestValidation.overallStatus)}</span>
            <span className="text-xs text-slate-500">{latestValidation.passedCount} lulus · {latestValidation.warningCount} peringatan · {latestValidation.failedCount} gagal</span>
          </div>
          <p className="mt-2 text-xs text-slate-500">{waktu(latestValidation.runAt)} · {latestValidation.runByName ?? "sistem"} {latestValidation.isStale ? "· basi" : ""}</p>
          <div className="mt-4"><ChecklistTable items={latestValidation.items} /></div>
        </> : <p className="mt-3 text-sm text-slate-500">Belum ada snapshot validasi. Jalankan validasi dari status Berjalan.</p>}
      </section>
      <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
        <h2 className="text-base font-bold text-slate-900">Riwayat validasi</h2>
        {validations.length === 0 ? <p className="mt-3 text-sm text-slate-500">Belum ada riwayat validasi.</p> : <ul className="mt-3 divide-y text-sm">
          {validations.map(row => <li key={row.id} className="flex flex-wrap items-center justify-between gap-2 py-2">
            <div>
              <span className={`rounded-full px-2 py-1 text-xs font-semibold ${validationBadgeClass(row.overallStatus)}`}>{validationLabel(row.overallStatus)}</span>
              <p className="mt-1 text-xs text-slate-500">{waktu(row.runAt)} · {row.runByName ?? "sistem"}{row.isStale ? " · basi" : ""}</p>
            </div>
            <span className="text-xs text-slate-500">{row.failedCount} gagal / {row.warningCount} peringatan</span>
          </li>)}
        </ul>}
      </section>
    </div>

    <section className="mb-5 rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="text-base font-bold text-slate-900">Penutupan</h2>
        {activeClosing ? <Link href={`/period-end/history/${activeClosing.id}`} className="text-sm font-semibold text-teal-800">Buka laporan →</Link> : null}
      </div>
      {activeClosing ? <div className="mt-3"><ClosingSummary closing={activeClosing} /></div> : <p className="mt-3 text-sm text-slate-500">Belum ada penutupan aktif.</p>}
      {closings.length > 0 ? <div className="mt-4 overflow-x-auto rounded-lg border border-slate-200">
        <table className="w-full min-w-[760px] text-left text-sm">
          <thead className="border-b bg-slate-50 text-xs text-slate-500"><tr><th className="p-2">Ditutup</th><th className="p-2">Status</th><th className="p-2">Aktif</th><th className="p-2">Oleh</th><th className="p-2">Aksi</th></tr></thead>
          <tbody className="divide-y">
            {closings.map(closing => <tr key={closing.id}>
              <td className="p-2 text-xs">{waktu(closing.closedAt)}</td>
              <td className="p-2"><span className={`rounded-full px-2 py-1 text-xs font-semibold ${closingBadgeClass(closing.status)}`}>{closingLabel(closing.status)}</span></td>
              <td className="p-2 text-xs">{closing.isActive ? "Ya" : "Tidak"}</td>
              <td className="p-2 text-xs">{closing.closedByName ?? "—"}</td>
              <td className="p-2"><Link href={`/period-end/history/${closing.id}`} className="text-xs font-semibold text-teal-800">Detail</Link></td>
            </tr>)}
          </tbody>
        </table>
      </div> : null}
    </section>

    <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="text-base font-bold text-slate-900">Jurnal penyesuaian</h2>
        {writable && period.fiscalStatus !== "Closed" ? <Link href={`/period-end/${period.id}/adjustments`} className="text-sm font-semibold text-teal-800">Kelola penyesuaian →</Link> : null}
      </div>
      {adjustments.length === 0 ? <p className="mt-3 text-sm text-slate-500">Belum ada jurnal penyesuaian.</p> : <div className="mt-3 overflow-x-auto rounded-lg border border-slate-200">
        <table className="w-full min-w-[720px] text-left text-sm">
          <thead className="border-b bg-slate-50 text-xs text-slate-500"><tr><th className="p-2">Jurnal</th><th className="p-2">Tanggal</th><th className="p-2">Deskripsi</th><th className="p-2">Status</th><th className="p-2 text-right">Debit</th></tr></thead>
          <tbody className="divide-y">
            {adjustments.map(row => <tr key={row.id}>
              <td className="p-2"><Link href={`/accounting/general-journal/${row.journalEntryId}`} className="font-mono text-xs font-semibold text-teal-800">{row.journalNumber}</Link></td>
              <td className="p-2 text-xs">{tanggal(row.journalDate)}</td>
              <td className="p-2 text-xs">{row.description}</td>
              <td className="p-2 text-xs">{row.status}</td>
              <td className="p-2 text-right font-mono text-xs">{row.totalDebit.toLocaleString("id-ID")}</td>
            </tr>)}
          </tbody>
        </table>
      </div>}
    </section>
  </section>;
}
