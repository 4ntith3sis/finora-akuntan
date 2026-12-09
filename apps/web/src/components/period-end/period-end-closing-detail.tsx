"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { useEffect, useState } from "react";
import { periodEndApi } from "@/lib/api/period-end";
import {
  type PeriodEndReportResponse,
  rupiah,
  tanggal,
  validationLabel,
  waktu,
} from "./period-end-types";
import {
  ChecklistTable,
  ClosingSummary,
  ErrorNotice,
  PageTitle,
  PeriodEndNav,
  PeriodEndPage,
  SummaryCard,
  ValidationSummaryCard,
} from "./period-end-ui";

export function PeriodEndClosingDetailPage() {
  const params = useParams<{ closingId: string }>();
  return <PeriodEndPage loadingLabel="Memuat laporan penutupan…">
    {() => <ClosingDetailPanel closingId={params.closingId} />}
  </PeriodEndPage>;
}

function ClosingDetailPanel({ closingId }: { closingId: string }) {
  const [data, setData] = useState<PeriodEndReportResponse | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  useEffect(() => {
    let active = true;
    void periodEndApi.closingDetail(closingId)
      .then(value => { if (active) setData(value); })
      .catch(cause => { if (active) setError(cause instanceof Error ? cause.message : "Laporan penutupan gagal dimuat."); })
      .finally(() => { if (active) setLoading(false); });
    return () => { active = false; };
  }, [closingId]);

  if (loading && !data) return <p className="text-slate-600">Memuat laporan penutupan…</p>;
  if (!data) return <ErrorNotice message={error || "Laporan penutupan tidak tersedia."} />;

  return <section>
    <PeriodEndNav active="history" />
    <PageTitle
      eyebrow="Laporan read-only"
      title={`Penutupan ${data.period.name}`}
      description="Laporan ini dibentuk dari snapshot validasi final dan catatan penutupan backend. Tidak ada data klien atau mock."
      actions={<>
        <Link href="/period-end/history" className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Kembali ke riwayat</Link>
        <Link href={`/period-end/${data.period.id}`} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Detail periode</Link>
      </>}
    />
    <ErrorNotice message={error} />
    <div className="mb-5"><ClosingSummary closing={data.closing} /></div>
    <div className="mb-5 grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
      <SummaryCard label="Periode" value={`${tanggal(data.period.startDate)} – ${tanggal(data.period.endDate)}`} />
      <SummaryCard label="Validasi final" value={validationLabel(data.finalValidation.overallStatus)} note={`${data.finalValidation.failedCount} gagal · ${data.finalValidation.warningCount} peringatan`} tone={data.finalValidation.overallStatus === "Passed" ? "emerald" : data.finalValidation.overallStatus === "Warning" ? "amber" : "rose"} />
      <SummaryCard label="Checklist" value={String(data.checklist.length)} note="Butir tersimpan pada snapshot final" />
      <SummaryCard label="Jurnal terkait" value={String(data.journals.length)} note="Penutup, reversal, dan penyesuaian" />
    </div>

    <div className="mb-5 grid gap-4 lg:grid-cols-2">
      <ValidationSummaryCard validation={data.finalValidation} title="Snapshot validasi final" />
      <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
        <h2 className="text-base font-bold text-slate-900">Jurnal</h2>
        {data.journals.length === 0 ? <p className="mt-3 text-sm text-slate-500">Tidak ada jurnal pada laporan ini.</p> : <ul className="mt-3 divide-y text-sm">
          {data.journals.map(journal => <li key={journal.id} className="flex flex-wrap items-center justify-between gap-2 py-2">
            <div><Link href={`/accounting/general-journal/${journal.id}`} className="font-mono text-xs font-semibold text-teal-800">{journal.journalNumber}</Link><p className="mt-1 text-xs text-slate-500">{journal.description}</p></div>
            <div className="text-right text-xs"><p className="font-semibold">{journal.status}</p><p className="font-mono text-slate-500">{rupiah(journal.totalDebit)}</p></div>
          </li>)}
        </ul>}
      </section>
    </div>

    <section className="mb-5">
      <h2 className="mb-2 text-base font-bold text-slate-900">Checklist final</h2>
      <ChecklistTable items={data.checklist} />
    </section>

    <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
      <h2 className="text-base font-bold text-slate-900">Jurnal penyesuaian pada periode</h2>
      {data.adjustments.length === 0 ? <p className="mt-3 text-sm text-slate-500">Tidak ada penyesuaian.</p> : <div className="mt-3 overflow-x-auto rounded-lg border border-slate-200">
        <table className="w-full min-w-[760px] text-left text-sm">
          <thead className="border-b bg-slate-50 text-xs text-slate-500"><tr><th className="p-2">Jurnal</th><th className="p-2">Tanggal</th><th className="p-2">Deskripsi</th><th className="p-2">Status</th><th className="p-2 text-right">Debit</th><th className="p-2 text-right">Kredit</th></tr></thead>
          <tbody className="divide-y">
            {data.adjustments.map(row => <tr key={row.id}>
              <td className="p-2"><Link href={`/accounting/general-journal/${row.journalEntryId}`} className="font-mono text-xs font-semibold text-teal-800">{row.journalNumber}</Link></td>
              <td className="p-2 text-xs">{tanggal(row.journalDate)}</td>
              <td className="p-2 text-xs">{row.description}</td>
              <td className="p-2 text-xs">{row.status}</td>
              <td className="p-2 text-right font-mono text-xs">{rupiah(row.totalDebit)}</td>
              <td className="p-2 text-right font-mono text-xs">{rupiah(row.totalCredit)}</td>
            </tr>)}
          </tbody>
        </table>
      </div>}
      <p className="mt-3 text-xs text-slate-500">Laporan dihasilkan {waktu(data.closing.closedAt)}.</p>
    </section>
  </section>;
}
