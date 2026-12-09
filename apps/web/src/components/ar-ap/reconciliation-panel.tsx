"use client";

import { useCallback, useEffect, useState } from "react";
import Link from "next/link";
import { adminApi } from "@/lib/api/auth";
import { rupiah } from "@/components/journal/journal-types";
import { ArApNav } from "./ar-ap-nav";
import { type ReconciliationReport, type ReportKind } from "./ar-ap-types";

const message = (cause: unknown, fallback: string): string => (cause instanceof Error ? cause.message : fallback);

/** Rekonsiliasi subledger ↔ General Ledger (§9): subledger, saldo GL, dan selisih tampil apa adanya. */
export function ReconciliationPanel({ kind }: { kind: ReportKind }) {
  const isAr = kind === "AR";
  const noun = isAr ? "piutang" : "utang";

  const [report, setReport] = useState<ReconciliationReport | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");

  const load = useCallback(async (reviewed: boolean) => {
    setLoading(true);
    setError("");
    try {
      const data = await adminApi<ReconciliationReport>(`reports/${isAr ? "ar" : "ap"}-reconciliation`);
      setReport(data);
      if (reviewed) setNotice("Tinjauan rekonsiliasi tercatat pada audit log.");
    } catch (cause) {
      setError(message(cause, "Rekonsiliasi gagal dimuat."));
    } finally {
      setLoading(false);
    }
  }, [isAr]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(false); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  const totals = report?.totals;
  const balanced = totals !== undefined && totals.totalDifference === 0;

  return (
    <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
      <div className="flex flex-col gap-4 border-b border-slate-200 p-5 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h1 className="text-xl font-bold text-[#102a43]">Rekonsiliasi {isAr ? "Piutang" : "Utang"}</h1>
          <p className="mt-1 text-sm text-slate-500">
            Outstanding subledger {noun} dibandingkan saldo akun kontrol pada General Ledger.
          </p>
        </div>
        <button disabled={loading} onClick={() => void load(true)} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700 disabled:opacity-50">
          Tinjau ulang
        </button>
      </div>

      <ArApNav kind={kind} />

      {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}
      {notice && <p role="status" className="m-5 rounded-lg bg-emerald-50 p-3 text-sm text-emerald-800">{notice}</p>}

      {loading ? (
        <p className="p-8 text-center text-sm text-slate-500">Memuat rekonsiliasi…</p>
      ) : report && totals ? (
        <>
          <div className="grid gap-3 px-5 pt-5 sm:grid-cols-3">
            <div className="rounded-xl border border-slate-200 p-4">
              <p className="text-xs uppercase tracking-wide text-slate-500">Subledger {noun}</p>
              <p className="mt-1 text-lg font-bold text-slate-900">{rupiah(totals.totalOutstanding)}</p>
              <p className="text-xs text-slate-500">Outstanding tersimpan pada subledger.</p>
            </div>
            <div className="rounded-xl border border-slate-200 p-4">
              <p className="text-xs uppercase tracking-wide text-slate-500">Saldo General Ledger</p>
              <p className="mt-1 text-lg font-bold text-slate-900">{rupiah(totals.totalGlBalance)}</p>
              <p className="text-xs text-slate-500">Mutasi non-Draft pada akun kontrol.</p>
            </div>
            <div className={`rounded-xl border p-4 ${balanced ? "border-emerald-200 bg-emerald-50/50" : "border-rose-300 bg-rose-50"}`}>
              <p className="text-xs uppercase tracking-wide text-slate-500">Selisih</p>
              <p className={`mt-1 text-lg font-bold ${balanced ? "text-emerald-800" : "text-rose-700"}`}>{rupiah(totals.totalDifference)}</p>
              <p className="text-xs text-slate-500">{totals.accountCount} akun kontrol.</p>
            </div>
          </div>

          {balanced ? (
            <p role="status" className="m-5 rounded-lg bg-emerald-50 p-3 text-sm text-emerald-800">
              Subledger seimbang dengan General Ledger — selisih nol pada seluruh akun kontrol.
            </p>
          ) : (
            <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">
              Selisih {rupiah(totals.totalDifference)} ditampilkan apa adanya. Tidak ada jurnal otomatis dan tidak ada saldo yang diubah agar terlihat seimbang — selisih membantu audit.
            </p>
          )}

          <div className="p-5 pt-0">
            <div className="overflow-x-auto">
              <table className="w-full min-w-[760px] text-left text-sm">
                <thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                  <tr>
                    <th className="px-4 py-3">Akun kontrol</th>
                    <th className="px-4 py-3 text-right">Subledger</th>
                    <th className="px-4 py-3 text-right">General Ledger</th>
                    <th className="px-4 py-3 text-right">Selisih</th>
                    <th className="px-4 py-3 text-right">Transaksi</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-100">
                  {report.accounts.map(account => (
                    <tr key={account.accountId}>
                      <td className="px-4 py-3">
                        <Link href={`/accounting/general-ledger?accountId=${account.accountId}`} className="font-mono text-xs font-semibold text-teal-800 hover:underline">
                          {account.accountCode}
                        </Link>
                        <p className="font-medium text-slate-900">{account.accountName}</p>
                      </td>
                      <td className="px-4 py-3 text-right text-slate-600">{rupiah(account.subledgerOutstanding)}</td>
                      <td className="px-4 py-3 text-right text-slate-600">{rupiah(account.glBalance)}</td>
                      <td className={`px-4 py-3 text-right font-semibold ${account.difference === 0 ? "text-emerald-700" : "text-rose-700"}`}>{rupiah(account.difference)}</td>
                      <td className="px-4 py-3 text-right text-slate-600">{account.itemCount}</td>
                    </tr>
                  ))}
                  {report.accounts.length === 0 && (
                    <tr><td colSpan={5} className="px-4 py-10 text-center text-slate-500">Belum ada akun kontrol untuk laporan ini.</td></tr>
                  )}
                </tbody>
                {report.accounts.length > 0 && (
                  <tfoot className="border-t-2 border-slate-200 bg-slate-50 font-semibold text-slate-900">
                    <tr>
                      <td className="px-4 py-3">Total</td>
                      <td className="px-4 py-3 text-right">{rupiah(totals.totalOutstanding)}</td>
                      <td className="px-4 py-3 text-right">{rupiah(totals.totalGlBalance)}</td>
                      <td className={`px-4 py-3 text-right ${balanced ? "text-emerald-700" : "text-rose-700"}`}>{rupiah(totals.totalDifference)}</td>
                      <td className="px-4 py-3 text-right">{report.accounts.reduce((sum, account) => sum + account.itemCount, 0)}</td>
                    </tr>
                  </tfoot>
                )}
              </table>
            </div>
            <p className="mt-3 text-xs text-slate-500">
              Klik kode akun untuk membuka rincian transaksi pada Buku Besar. Angka selisih tidak pernah disesuaikan otomatis (§9.3).
            </p>
          </div>
        </>
      ) : (
        <p className="p-8 text-center text-sm text-slate-500">Belum ada data rekonsiliasi.</p>
      )}
    </section>
  );
}
