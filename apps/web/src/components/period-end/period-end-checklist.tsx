"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { useCallback, useEffect, useState } from "react";
import type { SessionUser } from "@/lib/api/auth";
import { periodEndApi } from "@/lib/api/period-end";
import {
  canWrite,
  type PeriodEndChecklistResponse,
  tanggal,
  validationBadgeClass,
  validationLabel,
  waktu,
} from "./period-end-types";
import {
  ChecklistTable,
  ErrorNotice,
  PageTitle,
  PeriodEndNav,
  PeriodEndPage,
  StaleNotice,
  SuccessNotice,
  SummaryCard,
  WorkflowBadge,
} from "./period-end-ui";

export function PeriodEndChecklistPageClient() {
  const params = useParams<{ periodId: string }>();
  return <PeriodEndPage loadingLabel="Memuat checklist tutup buku…">
    {user => <PeriodEndChecklistPanel user={user} periodId={params.periodId} />}
  </PeriodEndPage>;
}

function PeriodEndChecklistPanel({ user, periodId }: { user: SessionUser; periodId: string }) {
  const writable = canWrite(user);
  const [data, setData] = useState<PeriodEndChecklistResponse | null>(null);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const load = useCallback(async () => {
    setLoading(true);
    setError("");
    try {
      setData(await periodEndApi.checklist(periodId));
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Checklist gagal dimuat.");
    } finally {
      setLoading(false);
    }
  }, [periodId]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  async function validate() {
    setBusy(true); setError(""); setNotice("");
    try {
      await periodEndApi.validate(periodId);
      setNotice("Validasi backend selesai. Checklist menampilkan snapshot terbaru.");
      await load();
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Validasi gagal dijalankan.");
    } finally {
      setBusy(false);
    }
  }

  if (loading && !data) return <p className="text-slate-600">Memuat checklist…</p>;
  if (!data) return <ErrorNotice message={error || "Checklist tidak tersedia."} />;

  const validation = data.latestValidation;
  const canValidate = writable && data.workflow.status === "InProgress";

  return <section>
    <PeriodEndNav active="dashboard" />
    <PageTitle
      eyebrow="Tutup buku bulanan"
      title={`Checklist — ${data.period.name}`}
      description={`${tanggal(data.period.startDate)} – ${tanggal(data.period.endDate)}. Blocker wajib lulus; peringatan tidak memblokir penutupan. Semua nilai berasal dari validasi backend.`}
      actions={<>
        <Link href={`/period-end/${periodId}`} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Detail</Link>
        <Link href={`/period-end/${periodId}/adjustments`} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Penyesuaian</Link>
      </>}
    />
    {!writable ? <p className="mb-4 rounded-lg border border-sky-200 bg-sky-50 p-3 text-sm text-sky-900">Mode baca saja: Viewer tidak dapat menjalankan validasi.</p> : null}
    <ErrorNotice message={error} />
    <SuccessNotice message={notice} />
    <StaleNotice stale={data.isValidationStale} />

    <div className="mb-5 flex flex-wrap items-center gap-3 rounded-xl border border-slate-200 bg-white p-4">
      <WorkflowBadge status={data.workflow.status} />
      {validation ? <span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${validationBadgeClass(validation.overallStatus)}`}>{validationLabel(validation.overallStatus)}</span> : null}
      <span className="text-sm text-slate-600">{validation ? `${validation.passedCount} lulus · ${validation.warningCount} peringatan · ${validation.failedCount} gagal` : "Belum ada validasi"}</span>
      {canValidate ? <button type="button" onClick={() => void validate()} disabled={busy} className="ml-auto rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy ? "Memvalidasi…" : data.isValidationStale ? "Validasi ulang" : "Jalankan validasi"}</button> : null}
      {!canValidate && writable && ["NotStarted", "Reopened"].includes(data.workflow.status)
        ? <Link href={`/period-end/${periodId}`} className="ml-auto text-sm font-semibold text-teal-800">Mulai tutup buku →</Link> : null}
    </div>

    <div className="mb-5 grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
      <SummaryCard label="Total area" value={String(validation?.items.length ?? 0)} note="A–H untuk bulanan" />
      <SummaryCard label="Lulus" value={String(validation?.passedCount ?? 0)} tone="emerald" />
      <SummaryCard label="Peringatan" value={String(validation?.warningCount ?? 0)} note="Non-blocker" tone="amber" />
      <SummaryCard label="Gagal" value={String(validation?.failedCount ?? 0)} note="Blocker menahan penutupan" tone={validation?.failedCount ? "rose" : "slate"} />
    </div>

    <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
      <h2 className="text-base font-bold text-slate-900">Butir checklist</h2>
      {validation ? <p className="text-xs text-slate-500">Snapshot {waktu(validation.runAt)} · hash {validation.dataHash.slice(0, 12)}</p> : null}
    </div>
    <ChecklistTable items={validation?.items ?? []} />
  </section>;
}
