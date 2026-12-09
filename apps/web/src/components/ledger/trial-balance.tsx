"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import Link from "next/link";
import { journalApi } from "@/lib/api/auth";
import { type JournalPeriod, rupiah } from "@/components/journal/journal-types";
import { type AccountType, type TrialBalancePage, accountTypeLabel } from "./ledger-types";
import { downloadCsv } from "./export-csv";

const ACCOUNT_TYPES: AccountType[] = ["Asset", "Liability", "Equity", "Revenue", "Expense"];

export function TrialBalance() {
  const [periods, setPeriods] = useState<JournalPeriod[]>([]);

  const [initialized, setInitialized] = useState(false);
  const [periodId, setPeriodId] = useState("");
  const [asOfDate, setAsOfDate] = useState("");
  const [startDate, setStartDate] = useState("");
  const [endDate, setEndDate] = useState("");
  const [accountType, setAccountType] = useState<"" | AccountType>("");
  const [includeZero, setIncludeZero] = useState(false);

  const [report, setReport] = useState<TrialBalancePage | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  // Baca filter awal dari query string bila ada (mis. tautan dari laporan lain).
  // Ditunda lewat setTimeout(0) agar tidak ada setState sinkron di dalam effect.
  useEffect(() => {
    const timer = window.setTimeout(() => {
      const params = new URLSearchParams(window.location.search);
      const initialPeriod = params.get("fiscalPeriodId");
      if (initialPeriod) setPeriodId(initialPeriod);
      const initialAsOf = params.get("asOfDate") ?? params.get("endDate");
      if (initialAsOf) setAsOfDate(initialAsOf);
      setInitialized(true);
    }, 0);
    return () => window.clearTimeout(timer);
  }, []);

  useEffect(() => {
    if (!initialized) return;
    let active = true;
    void (async () => {
      try {
        const list = await journalApi<{ items: JournalPeriod[] }>("fiscal-periods");
        if (active) setPeriods(list.items);
      } catch (e) {
        if (active) setError(e instanceof Error ? e.message : "Gagal memuat periode.");
      }
    })();
    return () => { active = false; };
  }, [initialized]);

  const invalidRange = Boolean(startDate && endDate && startDate > endDate);

  // Nomor urut permintaan: hanya hasil terbaru yang boleh diterapkan, agar respons
  // lama yang datang terlambat tidak menimpa laporan filter yang lebih baru (race).
  const requestIdRef = useRef(0);

  const load = useCallback(async () => {
    if (invalidRange) {
      // Peringatan amber di bawah filter sudah menjelaskan; jangan tampilkan dua pesan.
      requestIdRef.current += 1;
      setError("");
      setLoading(false);
      return;
    }
    const requestId = ++requestIdRef.current;
    setLoading(true);
    try {
      setError("");
      const params = new URLSearchParams();
      if (startDate) params.set("startDate", startDate);
      if (endDate) params.set("endDate", endDate);
      if (asOfDate) params.set("asOfDate", asOfDate);
      if (periodId) params.set("fiscalPeriodId", periodId);
      if (accountType) params.set("accountType", accountType);
      if (includeZero) params.set("includeZeroBalance", "true");
      const data = await journalApi<TrialBalancePage>(`trial-balance?${params}`);
      if (requestId === requestIdRef.current) setReport(data);
    } catch (e) {
      if (requestId === requestIdRef.current) setError(e instanceof Error ? e.message : "Gagal memuat Trial Balance.");
    } finally {
      if (requestId === requestIdRef.current) setLoading(false);
    }
  }, [startDate, endDate, asOfDate, periodId, accountType, includeZero, invalidRange]);

  useEffect(() => {
    if (!initialized) return;
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [initialized, load]);

  function exportCsv() {
    const params = new URLSearchParams();
    if (startDate) params.set("startDate", startDate);
    if (endDate) params.set("endDate", endDate);
    if (asOfDate) params.set("asOfDate", asOfDate);
    if (periodId) params.set("fiscalPeriodId", periodId);
    if (accountType) params.set("accountType", accountType);
    if (includeZero) params.set("includeZeroBalance", "true");
    const start = startDate || "awal";
    const end = endDate || asOfDate || "akhir";
    void downloadCsv(`trial-balance/export?${params}`, `trial-balance_${start}_${end}.csv`)
      .catch(e => setError(e instanceof Error ? e.message : "Gagal mengunduh CSV."));
  }

  const headerCell = "p-3 text-xs font-medium text-slate-500";
  const balanced = report !== null && report.difference === 0;

  return (
    <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
      <header className="flex flex-wrap items-center justify-between gap-3 border-b p-5">
        <div>
          <h1 className="text-xl font-bold text-[#102a43]">Trial Balance</h1>
          <p className="mt-1 text-sm text-slate-500">
            Neraca saldo seluruh akun dari jurnal terposting — tanpa penyeimbangan otomatis.
          </p>
        </div>
        <button
          type="button"
          onClick={exportCsv}
          disabled={!report}
          className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700 hover:bg-slate-50 disabled:opacity-40"
        >
          Ekspor CSV
        </button>
      </header>

      {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}

      <div className="flex flex-wrap gap-2 border-b p-5">
        <select aria-label="Filter periode" value={periodId} onChange={e => setPeriodId(e.target.value)} className="rounded-lg border px-3 py-2 text-sm">
          <option value="">Semua periode</option>
          {periods.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}
        </select>
        <input aria-label="Tanggal laporan" type="date" value={asOfDate} onChange={e => setAsOfDate(e.target.value)} className="rounded-lg border px-3 py-2 text-sm" placeholder="Tanggal laporan" />
        <input aria-label="Tanggal mulai" type="date" value={startDate} onChange={e => setStartDate(e.target.value)} className="rounded-lg border px-3 py-2 text-sm" />
        <input aria-label="Tanggal akhir" type="date" value={endDate} onChange={e => setEndDate(e.target.value)} className="rounded-lg border px-3 py-2 text-sm" />
        <select aria-label="Filter tipe akun" value={accountType} onChange={e => setAccountType(e.target.value as "" | AccountType)} className="rounded-lg border px-3 py-2 text-sm">
          <option value="">Semua tipe akun</option>
          {ACCOUNT_TYPES.map(t => <option key={t} value={t}>{accountTypeLabel(t)}</option>)}
        </select>
        <label className="flex cursor-pointer items-center gap-2 rounded-lg border px-3 py-2 text-sm text-slate-700">
          <input
            type="checkbox"
            checked={includeZero}
            onChange={e => setIncludeZero(e.target.checked)}
            className="size-4 accent-[#102a43]"
          />
          Tampilkan akun tanpa saldo
        </label>
      </div>

      {invalidRange && (
        <p role="alert" className="mx-5 mb-4 rounded-lg bg-amber-50 p-3 text-sm text-amber-800">
          Tanggal mulai tidak boleh lebih besar dari tanggal akhir.
        </p>
      )}

      {loading && !report ? (
        <p className="p-8 text-center text-slate-500">Memuat Trial Balance…</p>
      ) : report ? (
        <>
          <div className="flex flex-wrap items-center justify-between gap-3 px-5 pt-5">
            <p className="text-xs text-slate-500">
              Periode laporan: <span className="font-semibold text-slate-700">{report.period.label}</span>
              {report.period.fiscalPeriodName ? ` · ${report.period.fiscalPeriodName}` : ""}
            </p>
            <p className="text-xs text-slate-500">
              {report.accountCount} akun ditampilkan
              {report.zeroBalanceCount > 0 ? ` · ${report.zeroBalanceCount} akun tanpa saldo` : ""}
            </p>
          </div>

          {report.difference === 0 ? (
            <p className="mx-5 mt-4 rounded-lg bg-emerald-50 p-3 text-sm font-semibold text-emerald-800">
              Seimbang — total debit sama dengan total kredit.
            </p>
          ) : (
            <p role="alert" className="mx-5 mt-4 rounded-lg bg-rose-50 p-3 text-sm font-semibold text-rose-800">
              TIDAK SEIMBANG — selisih {rupiah(report.difference)}. Periksa integritas data jurnal;
              laporan ini tidak membuat penyesuaian otomatis.
            </p>
          )}

          <div className="overflow-x-auto p-5">
            <table className="w-full min-w-[720px] text-left text-sm">
              <caption className="sr-only">Neraca saldo seluruh akun transaksional</caption>
              <thead className="border-b bg-slate-50">
                <tr>
                  <th scope="col" className={headerCell}>Kode</th>
                  <th scope="col" className={headerCell}>Nama</th>
                  <th scope="col" className={`${headerCell} text-right`}>Debit</th>
                  <th scope="col" className={`${headerCell} text-right`}>Kredit</th>
                </tr>
              </thead>
              <tbody className="divide-y">
                {report.items.map(row => (
                  <tr key={row.accountId} className="hover:bg-slate-50">
                    <td className="whitespace-nowrap p-3">
                      <Link
                        href={`/accounting/general-ledger?accountId=${row.accountId}${
                          report.period.startDate ? `&startDate=${report.period.startDate}` : ""
                        }${report.period.endDate ? `&endDate=${report.period.endDate}` : ""}${
                          report.period.fiscalPeriodId ? `&fiscalPeriodId=${report.period.fiscalPeriodId}` : ""
                        }`}
                        className="font-mono text-xs font-semibold text-teal-800 hover:underline"
                      >
                        {row.accountCode}
                      </Link>
                    </td>
                    <td className="p-3">
                      {row.accountName}
                      <span className="ml-2 text-xs text-slate-400">{accountTypeLabel(row.accountType)}</span>
                    </td>
                    <td className="whitespace-nowrap p-3 text-right font-mono text-xs">{row.debitBalance ? rupiah(row.debitBalance) : "—"}</td>
                    <td className="whitespace-nowrap p-3 text-right font-mono text-xs">{row.creditBalance ? rupiah(row.creditBalance) : "—"}</td>
                  </tr>
                ))}
                {report.items.length === 0 && (
                  <tr>
                    <td colSpan={4} className="p-10 text-center text-slate-500">
                      Tidak ada akun pada rentang ini. Coba aktifkan “Tampilkan akun tanpa saldo”.
                    </td>
                  </tr>
                )}
              </tbody>
              <tfoot className="border-t-2 border-slate-300 bg-slate-50">
                <tr>
                  <td colSpan={2} className="p-3 text-xs font-bold uppercase tracking-wide text-slate-600">Total</td>
                  <td className="whitespace-nowrap p-3 text-right font-mono text-xs font-bold">{rupiah(report.totalDebit)}</td>
                  <td className="whitespace-nowrap p-3 text-right font-mono text-xs font-bold">{rupiah(report.totalCredit)}</td>
                </tr>
                <tr>
                  <td colSpan={2} className="p-3 text-xs font-semibold text-slate-600">Selisih</td>
                  <td colSpan={2} className={`whitespace-nowrap p-3 text-right font-mono text-xs font-bold ${balanced ? "text-emerald-700" : "text-rose-700"}`}>
                    {rupiah(report.difference)} · {balanced ? "Seimbang" : "TIDAK SEIMBANG"}
                  </td>
                </tr>
              </tfoot>
            </table>
          </div>
        </>
      ) : (
        <p className="p-8 text-center text-slate-500">Tidak ada data Trial Balance.</p>
      )}
    </section>
  );
}
