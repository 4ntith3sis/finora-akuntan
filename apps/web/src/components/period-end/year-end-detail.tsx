"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { useCallback, useEffect, useMemo, useState, type FormEvent } from "react";
import type { SessionUser } from "@/lib/api/auth";
import { periodEndApi, yearEndApi } from "@/lib/api/period-end";
import {
  type AccountOption,
  canWrite,
  closingBadgeClass,
  closingLabel,
  isAdministrator,
  rupiah,
  tanggal,
  type YearEndDetailResponse,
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
  StaleNotice,
  SuccessNotice,
  SummaryCard,
  ValidationSummaryCard,
  WorkflowBadge,
} from "./period-end-ui";

export function YearEndDetailPageClient() {
  const params = useParams<{ fiscalYearId: string }>();
  return <PeriodEndPage loadingLabel="Memuat detail tutup tahun…">
    {user => <YearEndDetailPanel user={user} fiscalYearId={params.fiscalYearId} />}
  </PeriodEndPage>;
}

function YearEndDetailPanel({ user, fiscalYearId }: { user: SessionUser; fiscalYearId: string }) {
  const writable = canWrite(user);
  const admin = isAdministrator(user);
  const [data, setData] = useState<YearEndDetailResponse | null>(null);
  const [accounts, setAccounts] = useState<AccountOption[]>([]);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [selectedAccount, setSelectedAccount] = useState("");
  const [reopenReason, setReopenReason] = useState("");
  const [showReopen, setShowReopen] = useState(false);

  const load = useCallback(async () => {
    setLoading(true); setError("");
    try {
      const [detail, accountList] = await Promise.all([
        yearEndApi.detail(fiscalYearId),
        admin ? periodEndApi.accounts() : Promise.resolve(null),
      ]);
      setData(detail);
      if (accountList) setAccounts(accountList.items.filter(account => account.accountType === "Equity"));
      setSelectedAccount(current => current || detail.setting.retainedEarningsAccountId || "");
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Detail tutup tahun gagal dimuat.");
    } finally {
      setLoading(false);
    }
  }, [admin, fiscalYearId]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  const equityAccounts = useMemo(() => accounts.filter(account => !account.isHeader && account.isActive), [accounts]);
  const status = data?.workflow.status;

  async function run(label: string, action: () => Promise<unknown>, message: string, confirmation?: string) {
    if (confirmation && !window.confirm(confirmation)) return;
    setBusy(label); setError(""); setNotice("");
    try {
      await action();
      setNotice(message);
      await load();
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Aksi tutup tahun gagal.");
    } finally {
      setBusy("");
    }
  }

  async function saveSetting(event: FormEvent) {
    event.preventDefault();
    if (!selectedAccount) { setError("Pilih akun laba ditahan terlebih dahulu."); return; }
    setBusy("setting"); setError(""); setNotice("");
    try {
      await yearEndApi.saveSetting(selectedAccount);
      setNotice("Akun penutup tahunan disimpan dan akan divalidasi ulang oleh backend.");
      await load();
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Akun penutup gagal disimpan.");
    } finally {
      setBusy("");
    }
  }

  async function reopen() {
    if (!reopenReason.trim()) { setError("Alasan pembukaan kembali wajib diisi."); return; }
    await run("reopen", () => yearEndApi.reopen(fiscalYearId, reopenReason.trim()),
      "Tahun fiskal dibuka kembali. Jurnal penutup asli tetap tersimpan dan reversal dibuat.",
      "Buka kembali tahun fiskal ini? Jurnal penutup akan dibalik melalui reversal resmi dan seluruh tindakan dicatat ke audit log.");
    setShowReopen(false);
    setReopenReason("");
  }

  if (loading && !data) return <p className="text-slate-600">Memuat detail tutup tahun…</p>;
  if (!data) return <ErrorNotice message={error || "Detail tutup tahun tidak tersedia."} />;

  const canStart = writable && (status === "NotStarted" || status === "Reopened");
  const canValidate = writable && status === "InProgress";
  const canSubmit = writable && status === "InProgress";
  const canApprove = admin && status === "ReadyForReview";
  const canClose = admin && status === "ReadyToClose";
  const canReopen = admin && status === "Closed";

  return <section>
    <PeriodEndNav active="year-end" />
    <PageTitle
      eyebrow="Tutup tahun fiskal"
      title={data.period.name}
      description={`${tanggal(data.period.startDate)} – ${tanggal(data.period.endDate)}. Penutupan hanya memindahkan saldo pendapatan/beban ke akun Equity yang dikonfigurasi; jurnal historis tidak dihapus.`}
      actions={<>
        <Link href={`/year-end`} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Daftar tahun</Link>
        <Link href="/period-end/history" className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Riwayat penutupan</Link>
      </>}
    />
    {!writable ? <div className="mb-4 rounded-lg border border-sky-200 bg-sky-50 p-3 text-sm text-sky-900">Mode baca saja: Viewer dapat melihat laba/rugi, checklist, dan riwayat tanpa mengubah workflow atau konfigurasi.</div> : null}
    <ErrorNotice message={error} />
    <SuccessNotice message={notice} />
    <StaleNotice stale={data.isValidationStale} />

    <div className="mb-5 grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
      <SummaryCard label="Pendapatan" value={rupiah(data.profit.revenue)} note={`${data.profit.revenueAccounts} akun pendapatan`} tone="teal" />
      <SummaryCard label="Beban" value={rupiah(data.profit.expense)} note={`${data.profit.expenseAccounts} akun beban`} tone="amber" />
      <SummaryCard label="Laba/rugi" value={rupiah(data.profit.netProfit)} note="Tidak memakai nilai absolut yang menutupi rugi" tone={data.profit.netProfit >= 0 ? "emerald" : "rose"} />
      <SummaryCard label="Status" value={workflowLabel(data.workflow.status)} note={`Fiscal Period ${data.period.fiscalStatus}`} />
    </div>
    <ProgressSteps status={data.workflow.status} />

    <div className="mb-5 grid gap-4 lg:grid-cols-2">
      <section className={`rounded-xl border p-5 shadow-sm ${data.setting.isConfigured ? "border-emerald-200 bg-emerald-50" : "border-amber-300 bg-amber-50"}`}>
        <h2 className="text-base font-bold text-slate-900">Akun laba ditahan</h2>
        {data.setting.isConfigured
          ? <p className="mt-2 text-sm text-slate-700"><strong>{data.setting.accountCode} — {data.setting.accountName}</strong></p>
          : <p className="mt-2 text-sm text-slate-700">{data.setting.error ?? "Belum dikonfigurasi."}</p>}
        {admin ? <form onSubmit={saveSetting} className="mt-4">
          <label htmlFor="retained-earnings" className="text-xs font-semibold text-slate-700">Pilih akun Equity aktif (bukan header)</label>
          <select id="retained-earnings" value={selectedAccount} onChange={event => setSelectedAccount(event.target.value)} className="mt-1 w-full rounded-lg border px-3 py-2 text-sm" required>
            <option value="">Pilih akun</option>
            {equityAccounts.map(account => <option key={account.id} value={account.id}>{account.accountCode} — {account.accountName}</option>)}
          </select>
          <button type="submit" disabled={busy === "setting"} className="mt-3 rounded-lg bg-[#102a43] px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy === "setting" ? "Menyimpan…" : "Simpan konfigurasi"}</button>
        </form> : <p className="mt-3 text-xs text-slate-600">Hanya Administrator yang dapat mengubah konfigurasi akun penutup.</p>}
      </section>
      <ValidationSummaryCard validation={data.latestValidation} title="Validasi tahunan terakhir" />
    </div>

    <section className="mb-5 rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
      <div className="flex flex-wrap items-start justify-between gap-2">
        <div><h2 className="text-lg font-bold text-slate-900">Tindakan tutup tahun</h2><p className="mt-1 text-sm text-slate-600">Review dan persetujuan memakai validasi backend; saat penutupan, validasi final dijalankan ulang secara atomik.</p></div>
        <WorkflowBadge status={data.workflow.status} />
      </div>
      <div className="mt-4 flex flex-wrap gap-2">
        {canStart ? <button type="button" onClick={() => void run("start", () => yearEndApi.start(fiscalYearId), "Tutup tahun dimulai.")} disabled={!!busy} className="rounded-lg bg-[#102a43] px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy === "start" ? "Memulai…" : "Mulai tutup tahun"}</button> : null}
        {canValidate ? <button type="button" onClick={() => void run("validate", () => yearEndApi.validate(fiscalYearId), "Validasi tutup tahun selesai.")} disabled={!!busy} className="rounded-lg border border-teal-700 px-4 py-2 text-sm font-semibold text-teal-800 disabled:opacity-50">{busy === "validate" ? "Memvalidasi…" : "Jalankan validasi"}</button> : null}
        {canSubmit ? <button type="button" onClick={() => void run("submit", () => yearEndApi.submit(fiscalYearId), "Tutup tahun diajukan untuk review.")} disabled={!!busy} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy === "submit" ? "Mengajukan…" : "Ajukan review"}</button> : null}
        {canApprove ? <button type="button" onClick={() => void run("approve", () => yearEndApi.approve(fiscalYearId), "Tutup tahun disetujui dan siap ditutup.")} disabled={!!busy} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy === "approve" ? "Menyetujui…" : "Setujui"}</button> : null}
        {canClose ? <button type="button" onClick={() => void run("close", () => yearEndApi.close(fiscalYearId), "Tahun fiskal ditutup dan jurnal penutup dibuat.", "Tutup tahun fiskal ini? Validasi final akan dijalankan ulang; akun pendapatan/beban ditutup ke laba ditahan dan periode dikunci.")} disabled={!!busy} className="rounded-lg bg-rose-700 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy === "close" ? "Menutup…" : "Tutup tahun"}</button> : null}
        {canReopen ? <button type="button" onClick={() => setShowReopen(value => !value)} className="rounded-lg border border-amber-600 px-4 py-2 text-sm font-semibold text-amber-800">{showReopen ? "Batal" : "Buka kembali tahun"}</button> : null}
        {!canStart && !canValidate && !canSubmit && !canApprove && !canClose && !canReopen ? <p className="text-sm text-slate-500">{status === "Closed" ? "Tahun ditutup. Hanya Administrator yang dapat membuka kembali." : "Tidak ada tindakan untuk status ini."}</p> : null}
      </div>
      {!data.setting.isConfigured && writable ? <p className="mt-3 rounded-lg bg-amber-100 p-3 text-sm text-amber-900">Konfigurasi akun laba ditahan wajib diselesaikan sebelum validasi/penutupan dapat lulus.</p> : null}
      {showReopen ? <div className="mt-4 rounded-lg border border-amber-200 bg-amber-50 p-4">
        <label htmlFor="year-end-reopen-reason" className="text-sm font-semibold text-amber-950">Alasan pembukaan kembali <span className="text-rose-700">*</span></label>
        <textarea id="year-end-reopen-reason" value={reopenReason} onChange={event => setReopenReason(event.target.value)} rows={3} className="mt-2 w-full rounded-lg border border-amber-300 bg-white px-3 py-2 text-sm" placeholder="Jelaskan alasan audit/operasional yang sah." />
        <button type="button" onClick={() => void reopen()} disabled={!!busy} className="mt-3 rounded-lg bg-amber-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy === "reopen" ? "Membuka…" : "Konfirmasi buka kembali"}</button>
      </div> : null}
    </section>

    <div className="mb-5 grid gap-4 lg:grid-cols-2">
      <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
        <h2 className="text-base font-bold text-slate-900">Penutupan tahun</h2>
        {data.activeClosing ? <div className="mt-3"><ClosingSummary closing={data.activeClosing} /></div> : <p className="mt-3 text-sm text-slate-500">Belum ada penutupan aktif.</p>}
        {data.closings.length > 0 ? <ul className="mt-4 divide-y text-sm">
          {data.closings.map(closing => <li key={closing.id} className="flex flex-wrap items-center justify-between gap-2 py-2">
            <div><span className={`rounded-full px-2 py-1 text-xs font-semibold ${closingBadgeClass(closing.status)}`}>{closingLabel(closing.status)}</span><p className="mt-1 text-xs text-slate-500">{waktu(closing.closedAt)} · {closing.closedByName ?? "—"}</p></div>
            <Link href={`/period-end/history/${closing.id}`} className="text-xs font-semibold text-teal-800">Laporan</Link>
          </li>)}
        </ul> : null}
        {data.activeClosing?.closingJournal ? <div className="mt-4 rounded-lg border border-slate-200 p-3 text-sm">
          <p className="text-xs text-slate-500">Jurnal penutup</p>
          <Link href={`/accounting/general-journal/${data.activeClosing.closingJournal.id}`} className="font-mono text-xs font-semibold text-teal-800">{data.activeClosing.closingJournal.journalNumber}</Link>
          {data.activeClosing.reversalJournal ? <><p className="mt-2 text-xs text-slate-500">Jurnal reversal</p><Link href={`/accounting/general-journal/${data.activeClosing.reversalJournal.id}`} className="font-mono text-xs font-semibold text-teal-800">{data.activeClosing.reversalJournal.journalNumber}</Link></> : null}
        </div> : null}
      </section>
      <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
        <h2 className="text-base font-bold text-slate-900">Riwayat validasi</h2>
        {data.validations.length === 0 ? <p className="mt-3 text-sm text-slate-500">Belum ada validasi.</p> : <ul className="mt-3 divide-y text-sm">
          {data.validations.map(row => <li key={row.id} className="flex flex-wrap items-center justify-between gap-2 py-2">
            <div><span className={`rounded-full px-2 py-1 text-xs font-semibold ${validationBadgeClass(row.overallStatus)}`}>{validationLabel(row.overallStatus)}</span><p className="mt-1 text-xs text-slate-500">{waktu(row.runAt)} · {row.runByName ?? "sistem"}{row.isStale ? " · basi" : ""}</p></div>
            <span className="text-xs text-slate-500">{row.failedCount} gagal / {row.warningCount} peringatan</span>
          </li>)}
        </ul>}
      </section>
    </div>

    <section>
      <div className="mb-2 flex flex-wrap items-center justify-between gap-2">
        <h2 className="text-base font-bold text-slate-900">Checklist validasi tahunan</h2>
        {data.latestValidation ? <p className="text-xs text-slate-500">Snapshot {waktu(data.latestValidation.runAt)} · {data.latestValidation.passedCount} lulus · {data.latestValidation.warningCount} peringatan · {data.latestValidation.failedCount} gagal</p> : null}
      </div>
      <ChecklistTable items={data.latestValidation?.items ?? []} />
    </section>
  </section>;
}
