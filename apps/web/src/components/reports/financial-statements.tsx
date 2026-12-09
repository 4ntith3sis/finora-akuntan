"use client";

import { Fragment, useCallback, useEffect, useRef, useState } from "react";
import Link from "next/link";
import { authApi, journalApi } from "@/lib/api/auth";
import { type JournalPeriod, rupiah, tanggal } from "@/components/journal/journal-types";
import { downloadCsv } from "@/components/ledger/export-csv";
import { accountTypeLabel } from "@/components/ledger/ledger-types";
import type {
  FinancialPosition,
  IncomeStatement,
  NotesDocument,
  StatementSection,
} from "./statement-types";

// Financial Statements (Phase 5 §13): Laporan Posisi Keuangan, Laporan Laba Rugi, dan CALK
// pada satu halaman bertab. Laporan Arus Kas sengaja TIDAK ditampilkan: modul kas & bank serta
// klasifikasi arus kas belum tersedia, dan klasifikasi berbasis tipe akun akan menebak-nebak
// (dilarang §9). Seluruh angka datang dari API yang menghitung ulang dari jurnal Posted.

const TABS = [
  { id: "position", label: "Posisi Keuangan" },
  { id: "income", label: "Laba Rugi" },
  { id: "calk", label: "CALK" },
] as const;

type TabId = (typeof TABS)[number]["id"];

type Loadable<T> = { data: T | null; loading: boolean; error: string };

const isTabId = (value: string | null): value is TabId =>
  value === "position" || value === "income" || value === "calk";

const sectionsAreEmpty = (sections: StatementSection[]) =>
  sections.every(section => section.groups.every(group => group.lines.length === 0));

const headerCell = "p-3 text-xs font-medium text-slate-500";

/** Tabel satu bagian laporan: kelompok header interim + baris akun + total bagian. */
function StatementTable({ section, makeHref }: {
  section: StatementSection;
  makeHref: (accountId: string) => string;
}) {
  return (
    <table className="w-full text-left text-sm">
      <caption className="sr-only">Bagian {section.title}</caption>
      <thead className="border-b bg-slate-50">
        <tr>
          <th scope="col" className={headerCell}>Kode</th>
          <th scope="col" className={headerCell}>Akun</th>
          <th scope="col" className={`${headerCell} text-right`}>Nilai</th>
        </tr>
      </thead>
      <tbody className="divide-y">
        {section.groups.map((group, groupIndex) => (
          <Fragment key={group.title ?? `langsung-${groupIndex}`}>
            {group.title && (
              <tr className="bg-slate-50">
                <td colSpan={2} className="p-3 text-xs font-bold uppercase tracking-wide text-slate-600">
                  {group.title}
                </td>
                <td className="whitespace-nowrap p-3 text-right font-mono text-xs font-semibold">
                  {rupiah(group.total)}
                </td>
              </tr>
            )}
            {group.lines.map((line, lineIndex) => (
              <tr key={line.accountId ?? `baris-${lineIndex}`} className="hover:bg-slate-50">
                <td className="whitespace-nowrap p-3">
                  {line.accountId ? (
                    <Link
                      href={makeHref(line.accountId)}
                      className="font-mono text-xs font-semibold text-teal-800 hover:underline"
                    >
                      {line.accountCode}
                    </Link>
                  ) : (
                    <span className="font-mono text-xs text-slate-400">—</span>
                  )}
                </td>
                <td className="p-3">{line.accountName}</td>
                <td className="whitespace-nowrap p-3 text-right font-mono text-xs">{rupiah(line.amount)}</td>
              </tr>
            ))}
          </Fragment>
        ))}
        {section.groups.every(group => group.lines.length === 0) && (
          <tr>
            <td colSpan={3} className="p-6 text-center text-sm text-slate-500">
              Tidak ada akun pada bagian ini.
            </td>
          </tr>
        )}
      </tbody>
      <tfoot className="border-t-2 border-slate-300 bg-slate-50">
        <tr>
          <th scope="row" colSpan={2} className="p-3 text-xs font-bold uppercase tracking-wide text-slate-600">
            Total {section.title}
          </th>
          <td className="whitespace-nowrap p-3 text-right font-mono text-xs font-bold">{rupiah(section.total)}</td>
        </tr>
      </tfoot>
    </table>
  );
}

export function FinancialStatements() {
  const [initialized, setInitialized] = useState(false);
  const [periods, setPeriods] = useState<JournalPeriod[]>([]);
  const [tab, setTab] = useState<TabId>("position");
  const [canWrite, setCanWrite] = useState(false);

  // Filter per tab — periode fiskal mengisi kedua sisi rentang, tanggal eksplisit menang.
  const [positionPeriodId, setPositionPeriodId] = useState("");
  const [asOfDate, setAsOfDate] = useState("");
  const [incomePeriodId, setIncomePeriodId] = useState("");
  const [startDate, setStartDate] = useState("");
  const [endDate, setEndDate] = useState("");
  const [calkPeriodId, setCalkPeriodId] = useState("");
  const [reportDate, setReportDate] = useState("");

  const [position, setPosition] = useState<Loadable<FinancialPosition>>({ data: null, loading: true, error: "" });
  const [income, setIncome] = useState<Loadable<IncomeStatement>>({ data: null, loading: true, error: "" });
  const [calk, setCalk] = useState<Loadable<NotesDocument>>({ data: null, loading: true, error: "" });

  // Form catatan CALK (hanya penulis: Administrator / Accountant).
  const [form, setForm] = useState<{ mode: "create" | "edit"; id?: string; title: string; content: string } | null>(null);
  const [noteBusy, setNoteBusy] = useState(false);
  const [noteError, setNoteError] = useState("");

  // Baca filter awal dari query string (mis. ?tab=calk dari tautan lain).
  // Ditunda lewat setTimeout(0) agar tidak ada setState sinkron di dalam effect.
  useEffect(() => {
    const timer = window.setTimeout(() => {
      const params = new URLSearchParams(window.location.search);
      const initialTab = params.get("tab");
      if (isTabId(initialTab)) setTab(initialTab);
      const initialPeriod = params.get("fiscalPeriodId");
      if (initialPeriod) {
        setPositionPeriodId(initialPeriod);
        setIncomePeriodId(initialPeriod);
        setCalkPeriodId(initialPeriod);
      }
      const initialAsOf = params.get("asOfDate") ?? params.get("reportDate");
      if (initialAsOf) { setAsOfDate(initialAsOf); setReportDate(initialAsOf); }
      const initialStart = params.get("startDate");
      if (initialStart) setStartDate(initialStart);
      const initialEnd = params.get("endDate");
      if (initialEnd) { setEndDate(initialEnd); if (!initialAsOf) { setAsOfDate(initialEnd); setReportDate(initialEnd); } }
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
        if (active) setPosition(prev => ({ ...prev, error: e instanceof Error ? e.message : "Gagal memuat periode." }));
      }
      try {
        const user = await authApi.me();
        if (active) setCanWrite(Boolean(user && (user.roles.includes("Administrator") || user.roles.includes("Accountant"))));
      } catch { /* izin gagal diamankan — perlakukan sebagai pembaca (aman secara defensif) */ }
    })();
    return () => { active = false; };
  }, [initialized]);

  // Nomor urut permintaan per laporan: hanya hasil terbaru yang boleh diterapkan,
  // agar respons lama yang datang terlambat tidak menimpa laporan filter yang lebih baru.
  const positionSeq = useRef(0);
  const incomeSeq = useRef(0);
  const calkSeq = useRef(0);

  const loadPosition = useCallback(async () => {
    const seq = ++positionSeq.current;
    setPosition(prev => ({ ...prev, loading: true, error: "" }));
    try {
      const params = new URLSearchParams();
      if (asOfDate) params.set("asOfDate", asOfDate);
      if (positionPeriodId) params.set("fiscalPeriodId", positionPeriodId);
      const data = await journalApi<FinancialPosition>(`financial-statements/financial-position?${params}`);
      if (seq === positionSeq.current) setPosition({ data, loading: false, error: "" });
    } catch (e) {
      if (seq === positionSeq.current) {
        setPosition(prev => ({
          data: prev.data, loading: false,
          error: e instanceof Error ? e.message : "Gagal memuat Laporan Posisi Keuangan.",
        }));
      }
    }
  }, [asOfDate, positionPeriodId]);

  const invalidRange = Boolean(startDate && endDate && startDate > endDate);

  const loadIncome = useCallback(async () => {
    if (invalidRange) {
      // Peringatan amber di bawah filter sudah menjelaskan; jangan tampilkan dua pesan.
      incomeSeq.current += 1;
      setIncome(prev => ({ ...prev, loading: false, error: "" }));
      return;
    }
    const seq = ++incomeSeq.current;
    setIncome(prev => ({ ...prev, loading: true, error: "" }));
    try {
      const params = new URLSearchParams();
      if (startDate) params.set("startDate", startDate);
      if (endDate) params.set("endDate", endDate);
      if (incomePeriodId) params.set("fiscalPeriodId", incomePeriodId);
      const data = await journalApi<IncomeStatement>(`financial-statements/income-statement?${params}`);
      if (seq === incomeSeq.current) setIncome({ data, loading: false, error: "" });
    } catch (e) {
      if (seq === incomeSeq.current) {
        setIncome(prev => ({
          data: prev.data, loading: false,
          error: e instanceof Error ? e.message : "Gagal memuat Laporan Laba Rugi.",
        }));
      }
    }
  }, [startDate, endDate, incomePeriodId, invalidRange]);

  const loadCalk = useCallback(async () => {
    const seq = ++calkSeq.current;
    setCalk(prev => ({ ...prev, loading: true, error: "" }));
    try {
      const params = new URLSearchParams();
      if (reportDate) params.set("reportDate", reportDate);
      if (calkPeriodId) params.set("fiscalPeriodId", calkPeriodId);
      const data = await journalApi<NotesDocument>(`financial-statements/notes?${params}`);
      if (seq === calkSeq.current) setCalk({ data, loading: false, error: "" });
    } catch (e) {
      if (seq === calkSeq.current) {
        setCalk(prev => ({
          data: prev.data, loading: false,
          error: e instanceof Error ? e.message : "Gagal memuat CALK.",
        }));
      }
    }
  }, [reportDate, calkPeriodId]);

  useEffect(() => {
    if (!initialized) return;
    const timer = window.setTimeout(() => { void loadPosition(); void loadIncome(); void loadCalk(); }, 0);
    return () => window.clearTimeout(timer);
  }, [initialized, loadPosition, loadIncome, loadCalk]);

  function exportPositionCsv() {
    const params = new URLSearchParams();
    if (asOfDate) params.set("asOfDate", asOfDate);
    if (positionPeriodId) params.set("fiscalPeriodId", positionPeriodId);
    void downloadCsv(`financial-statements/financial-position/export?${params}`, "financial-position.csv")
      .catch(e => setPosition(prev => ({ ...prev, error: e instanceof Error ? e.message : "Gagal mengunduh CSV." })));
  }

  function exportIncomeCsv() {
    const params = new URLSearchParams();
    if (startDate) params.set("startDate", startDate);
    if (endDate) params.set("endDate", endDate);
    if (incomePeriodId) params.set("fiscalPeriodId", incomePeriodId);
    const start = startDate || "awal";
    const end = endDate || "akhir";
    void downloadCsv(`financial-statements/income-statement/export?${params}`, `income-statement_${start}_${end}.csv`)
      .catch(e => setIncome(prev => ({ ...prev, error: e instanceof Error ? e.message : "Gagal mengunduh CSV." })));
  }

  async function saveNote() {
    if (!form || noteBusy) return;
    const title = form.title.trim();
    const content = form.content.trim();
    if (!title || title.length > 200 || !content || content.length > 4000) {
      setNoteError("Judul (1–200) dan isi (1–4000 karakter) wajib terisi dengan benar.");
      return;
    }
    setNoteBusy(true);
    setNoteError("");
    try {
      if (form.mode === "create") {
        await journalApi("financial-statements/notes", { method: "POST", body: { title, content } });
      } else {
        await journalApi(`financial-statements/notes/${form.id}`, { method: "PUT", body: { title, content } });
      }
      setForm(null);
      await loadCalk();
    } catch (e) {
      setNoteError(e instanceof Error ? e.message : "Gagal menyimpan catatan.");
    } finally {
      setNoteBusy(false);
    }
  }

  async function removeNote(id: string, title: string) {
    if (noteBusy) return;
    if (!window.confirm(`Hapus catatan "${title}"? Tindakan ini tercatat di audit log.`)) return;
    setNoteBusy(true);
    setNoteError("");
    try {
      await journalApi(`financial-statements/notes/${id}`, { method: "DELETE" });
      await loadCalk();
    } catch (e) {
      setNoteError(e instanceof Error ? e.message : "Gagal menghapus catatan.");
    } finally {
      setNoteBusy(false);
    }
  }

  const periodSelect = (label: string, value: string, onChange: (v: string) => void) => (
    <select
      aria-label={label}
      value={value}
      onChange={e => onChange(e.target.value)}
      className="rounded-lg border px-3 py-2 text-sm"
    >
      <option value="">Semua periode</option>
      {periods.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}
    </select>
  );

  const tabButton = (id: TabId, label: string) => (
    <button
      type="button"
      role="tab"
      id={`tab-${id}`}
      aria-controls={`panel-${id}`}
      aria-selected={tab === id}
      onClick={() => setTab(id)}
      className={`rounded-t-lg px-4 py-2 text-sm font-semibold ${
        tab === id
          ? "border-b-2 border-teal-700 bg-white text-teal-800"
          : "text-slate-500 hover:bg-slate-100 hover:text-slate-700"
      }`}
    >
      {label}
    </button>
  );

  const exportButton = (label: string, onClick: () => void, disabled: boolean) => (
    <button
      type="button"
      onClick={onClick}
      disabled={disabled}
      className="print:hidden rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700 hover:bg-slate-50 disabled:opacity-40"
    >
      {label}
    </button>
  );

  return (
    <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
      <header className="flex flex-wrap items-center justify-between gap-3 border-b p-5">
        <div>
          <h1 className="text-xl font-bold text-[#102a43]">Laporan Keuangan</h1>
          <p className="mt-1 text-sm text-slate-500">
            Posisi keuangan, laba rugi, dan CATATAN ATAS LAPORAN KEUANGAN — dihitung ulang dari
            jurnal terposting, tanpa angka tersimpan dan tanpa penyeimbangan otomatis.
          </p>
        </div>
      </header>

      <div role="tablist" aria-label="Pilih laporan" className="flex gap-1 border-b bg-slate-50 px-3 pt-2 print:hidden">
        {TABS.map(t => tabButton(t.id, t.label))}
      </div>

      {/* ---------- Laporan Posisi Keuangan ---------- */}
      {tab === "position" && (
        <div role="tabpanel" id="panel-position" aria-labelledby="tab-position">
          <div className="flex flex-wrap gap-2 border-b p-5 print:hidden">
            {periodSelect("Filter periode", positionPeriodId, setPositionPeriodId)}
            <input
              aria-label="Tanggal laporan"
              type="date"
              value={asOfDate}
              onChange={e => setAsOfDate(e.target.value)}
              className="rounded-lg border px-3 py-2 text-sm"
            />
          </div>

          {position.error && (
            <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{position.error}</p>
          )}

          {position.loading && !position.data ? (
            <p className="p-8 text-center text-slate-500">Memuat Laporan Posisi Keuangan…</p>
          ) : position.data ? (
            <>
              <div className="flex flex-wrap items-center justify-between gap-3 px-5 pt-5">
                <p className="text-xs text-slate-500">
                  Tanggal laporan: <span className="font-semibold text-slate-700">{position.data.label}</span>
                  {position.data.fiscalPeriodName ? ` · ${position.data.fiscalPeriodName}` : ""}
                </p>
                {exportButton("Ekspor CSV", exportPositionCsv, false)}
              </div>

              {position.data.isBalanced ? (
                <p className="mx-5 mt-4 rounded-lg bg-emerald-50 p-3 text-sm font-semibold text-emerald-800">
                  Seimbang — Total Aset = Total Liabilitas + Total Ekuitas.
                </p>
              ) : (
                <p role="alert" className="mx-5 mt-4 rounded-lg bg-rose-50 p-3 text-sm font-semibold text-rose-800">
                  TIDAK SEIMBANG — selisih {rupiah(position.data.difference)}. Periksa integritas data;
                  laporan ini tidak membuat jurnal penyeimbang otomatis.
                </p>
              )}

              <div className="space-y-6 p-5">
                {position.data.sections.map(section => (
                  <StatementTable
                    key={section.title}
                    section={section}
                    makeHref={accountId => {
                      const params = new URLSearchParams({ accountId });
                      if (asOfDate) params.set("endDate", asOfDate);
                      if (positionPeriodId) params.set("fiscalPeriodId", positionPeriodId);
                      return `/accounting/general-ledger?${params}`;
                    }}
                  />
                ))}
                {sectionsAreEmpty(position.data.sections) && (
                  <p className="text-center text-sm text-slate-500">Belum ada akun pada laporan ini.</p>
                )}
              </div>

              <div className="border-t bg-slate-50 p-5">
                <table className="w-full text-sm">
                  <caption className="sr-only">Ringkasan total Laporan Posisi Keuangan</caption>
                  <tbody>
                    <tr>
                      <th scope="row" className="p-2 text-left text-xs font-bold uppercase tracking-wide text-slate-600">Total Aset</th>
                      <td className="p-2 text-right font-mono text-xs font-bold">{rupiah(position.data.totalAsset)}</td>
                    </tr>
                    <tr>
                      <th scope="row" className="p-2 text-left text-xs font-bold uppercase tracking-wide text-slate-600">Total Liabilitas</th>
                      <td className="p-2 text-right font-mono text-xs font-bold">{rupiah(position.data.totalLiability)}</td>
                    </tr>
                    <tr>
                      <th scope="row" className="p-2 text-left text-xs font-bold uppercase tracking-wide text-slate-600">Total Ekuitas</th>
                      <td className="p-2 text-right font-mono text-xs font-bold">{rupiah(position.data.totalEquity)}</td>
                    </tr>
                    <tr className="border-t border-slate-300">
                      <th scope="row" className="p-2 text-left text-xs font-bold text-[#102a43]">Laba/Rugi Periode Berjalan</th>
                      <td className={`p-2 text-right font-mono text-xs font-bold ${position.data.currentPeriodProfit < 0 ? "text-rose-700" : "text-emerald-700"}`}>
                        {rupiah(position.data.currentPeriodProfit)}
                      </td>
                    </tr>
                  </tbody>
                </table>
              </div>
            </>
          ) : (
            <p className="p-8 text-center text-slate-500">Tidak ada data Laporan Posisi Keuangan.</p>
          )}
        </div>
      )}

      {/* ---------- Laporan Laba Rugi ---------- */}
      {tab === "income" && (
        <div role="tabpanel" id="panel-income" aria-labelledby="tab-income">
          <div className="flex flex-wrap gap-2 border-b p-5 print:hidden">
            {periodSelect("Filter periode", incomePeriodId, setIncomePeriodId)}
            <input
              aria-label="Tanggal mulai"
              type="date"
              value={startDate}
              onChange={e => setStartDate(e.target.value)}
              className="rounded-lg border px-3 py-2 text-sm"
            />
            <input
              aria-label="Tanggal akhir"
              type="date"
              value={endDate}
              onChange={e => setEndDate(e.target.value)}
              className="rounded-lg border px-3 py-2 text-sm"
            />
          </div>

          {invalidRange && (
            <p role="alert" className="mx-5 mt-4 rounded-lg bg-amber-50 p-3 text-sm text-amber-800">
              Tanggal mulai tidak boleh lebih besar dari tanggal akhir.
            </p>
          )}

          {income.error && (
            <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{income.error}</p>
          )}

          {income.loading && !income.data ? (
            <p className="p-8 text-center text-slate-500">Memuat Laporan Laba Rugi…</p>
          ) : income.data ? (
            <>
              <div className="flex flex-wrap items-center justify-between gap-3 px-5 pt-5">
                <p className="text-xs text-slate-500">
                  Periode: <span className="font-semibold text-slate-700">{income.data.label}</span>
                  {income.data.fiscalPeriodName ? ` · ${income.data.fiscalPeriodName}` : ""}
                </p>
                {exportButton("Ekspor CSV", exportIncomeCsv, false)}
              </div>

              {income.data.profit === 0 ? (
                <p className="mx-5 mt-4 rounded-lg bg-slate-100 p-3 text-sm font-semibold text-slate-700">
                  Tidak ada laba maupun rugi pada rentang ini (pendapatan = beban = 0).
                </p>
              ) : income.data.isProfit ? (
                <p className="mx-5 mt-4 rounded-lg bg-emerald-50 p-3 text-sm font-semibold text-emerald-800">
                  Laba periode berjalan {rupiah(income.data.profit)}.
                </p>
              ) : (
                <p role="alert" className="mx-5 mt-4 rounded-lg bg-rose-50 p-3 text-sm font-semibold text-rose-800">
                  Rugi periode berjalan {rupiah(income.data.profit)} — nilai negatif ditampilkan apa adanya,
                  tidak pernah diambil nilai absolut.
                </p>
              )}

              <div className="space-y-6 p-5">
                {income.data.sections.map(section => (
                  <StatementTable
                    key={section.title}
                    section={section}
                    makeHref={accountId => {
                      const params = new URLSearchParams({ accountId });
                      if (startDate) params.set("startDate", startDate);
                      if (endDate) params.set("endDate", endDate);
                      if (incomePeriodId) params.set("fiscalPeriodId", incomePeriodId);
                      return `/accounting/general-ledger?${params}`;
                    }}
                  />
                ))}
                {sectionsAreEmpty(income.data.sections) && (
                  <p className="text-center text-sm text-slate-500">Belum ada akun pada laporan ini.</p>
                )}
              </div>

              <div className="border-t bg-slate-50 p-5">
                <table className="w-full text-sm">
                  <caption className="sr-only">Ringkasan total Laporan Laba Rugi</caption>
                  <tbody>
                    <tr>
                      <th scope="row" className="p-2 text-left text-xs font-bold uppercase tracking-wide text-slate-600">Total Pendapatan</th>
                      <td className="p-2 text-right font-mono text-xs font-bold">{rupiah(income.data.totalRevenue)}</td>
                    </tr>
                    <tr>
                      <th scope="row" className="p-2 text-left text-xs font-bold uppercase tracking-wide text-slate-600">Total Beban</th>
                      <td className="p-2 text-right font-mono text-xs font-bold">{rupiah(income.data.totalExpense)}</td>
                    </tr>
                    <tr className="border-t border-slate-300">
                      <th scope="row" className="p-2 text-left text-xs font-bold text-[#102a43]">
                        {income.data.isProfit ? "Laba Periode Berjalan" : "Rugi Periode Berjalan"}
                      </th>
                      <td className={`p-2 text-right font-mono text-xs font-bold ${income.data.isProfit ? "text-emerald-700" : "text-rose-700"}`}>
                        {rupiah(income.data.profit)}
                      </td>
                    </tr>
                  </tbody>
                </table>
              </div>
            </>
          ) : (
            <p className="p-8 text-center text-slate-500">Tidak ada data Laporan Laba Rugi.</p>
          )}
        </div>
      )}

      {/* ---------- CALK ---------- */}
      {tab === "calk" && (
        <div role="tabpanel" id="panel-calk" aria-labelledby="tab-calk">
          <div className="flex flex-wrap gap-2 border-b p-5 print:hidden">
            {periodSelect("Filter periode", calkPeriodId, setCalkPeriodId)}
            <input
              aria-label="Tanggal laporan CALK"
              type="date"
              value={reportDate}
              onChange={e => setReportDate(e.target.value)}
              className="rounded-lg border px-3 py-2 text-sm"
            />
          </div>

          {calk.error && (
            <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{calk.error}</p>
          )}
          {noteError && (
            <p role="alert" className="mx-5 mt-4 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{noteError}</p>
          )}

          {calk.loading && !calk.data ? (
            <p className="p-8 text-center text-slate-500">Memuat CALK…</p>
          ) : calk.data ? (
            <>
              <div className="mx-5 mt-5 rounded-xl border border-slate-200 bg-slate-50 p-5">
                <h2 className="text-lg font-bold text-[#102a43]">
                  {calk.data.company?.companyName ?? "Perusahaan belum dikonfigurasi."}
                </h2>
                <p className="mt-1 text-sm text-slate-600">
                  {[
                    calk.data.company?.businessType,
                    calk.data.company?.country,
                    calk.data.company ? `Mata uang: ${calk.data.company.currencyCode}` : null,
                  ].filter(Boolean).join(" · ")}
                </p>
                <p className="mt-2 text-xs text-slate-500">
                  Tanggal laporan: <span className="font-semibold text-slate-700">{calk.data.label}</span>
                  {calk.data.fiscalPeriodName ? ` · ${calk.data.fiscalPeriodName}` : ""}
                </p>
              </div>

              <div className="mx-5 mt-4 rounded-xl border border-slate-200 p-5">
                <h3 className="text-sm font-bold uppercase tracking-wide text-slate-600">Dasar penyusunan</h3>
                <dl className="mt-2 grid gap-1 text-sm text-slate-700 sm:grid-cols-2">
                  <div><dt className="inline font-semibold">Metode: </dt><dd className="inline">{calk.data.basis.metode}</dd></div>
                  <div><dt className="inline font-semibold">Dasar: </dt><dd className="inline">{calk.data.basis.dasar}</dd></div>
                  <div><dt className="inline font-semibold">Mata uang: </dt><dd className="inline">{calk.data.basis.mataUang}</dd></div>
                  <div><dt className="inline font-semibold">Sumber data: </dt><dd className="inline">{calk.data.basis.sumberData}</dd></div>
                </dl>
                <p className="mt-3 text-xs text-slate-500">
                  Metode dan dasar merupakan fakta sistem penyusunan laporan, bukan kebijakan
                  akuntansi pilihan pengguna.
                </p>
              </div>

              <div className="p-5">
                <h3 className="text-sm font-bold uppercase tracking-wide text-slate-600">
                  Rincian saldo akun
                </h3>
                <p className="mt-1 text-xs text-slate-500">
                  Seluruh saldo diturunkan dari jurnal berstatus Posted pada tanggal laporan —
                  dapat ditelusuri ke buku besar.
                </p>
                <div className="mt-3 overflow-x-auto">
                  <table className="w-full min-w-[640px] text-left text-sm">
                    <caption className="sr-only">Rincian saldo akun pada CALK</caption>
                    <thead className="border-b bg-slate-50">
                      <tr>
                        <th scope="col" className={headerCell}>Kode</th>
                        <th scope="col" className={headerCell}>Nama Akun</th>
                        <th scope="col" className={headerCell}>Tipe</th>
                        <th scope="col" className={`${headerCell} text-right`}>Saldo</th>
                      </tr>
                    </thead>
                    <tbody className="divide-y">
                      {calk.data.accountDetails.map(detail => (
                        <tr key={detail.accountId} className="hover:bg-slate-50">
                          <td className="whitespace-nowrap p-3">
                            <Link
                              href={(() => {
                                const params = new URLSearchParams({ accountId: detail.accountId });
                                if (reportDate) params.set("endDate", reportDate);
                                if (calkPeriodId) params.set("fiscalPeriodId", calkPeriodId);
                                return `/accounting/general-ledger?${params}`;
                              })()}
                              className="font-mono text-xs font-semibold text-teal-800 hover:underline"
                            >
                              {detail.accountCode}
                            </Link>
                          </td>
                          <td className="p-3">{detail.accountName}</td>
                          <td className="p-3 text-xs text-slate-500">{accountTypeLabel(detail.accountType)}</td>
                          <td className={`whitespace-nowrap p-3 text-right font-mono text-xs ${detail.amount < 0 ? "font-semibold text-rose-700" : ""}`}>
                            {rupiah(detail.amount)}
                          </td>
                        </tr>
                      ))}
                      {calk.data.accountDetails.length === 0 && (
                        <tr>
                          <td colSpan={4} className="p-6 text-center text-sm text-slate-500">
                            Tidak ada saldo akun pada tanggal ini.
                          </td>
                        </tr>
                      )}
                    </tbody>
                  </table>
                </div>
              </div>

              <div className="border-t p-5">
                <div className="flex flex-wrap items-center justify-between gap-3">
                  <div>
                    <h3 className="text-sm font-bold uppercase tracking-wide text-slate-600">Catatan naratif</h3>
                    <p className="mt-1 text-xs text-slate-500">
                      {canWrite
                        ? "Kelola naratif CALK — tanpa angka laporan; setiap perubahan tercatat di audit log."
                        : "Hanya Administrator dan Accountant yang dapat mengubah catatan."}
                    </p>
                  </div>
                  {canWrite && !form && (
                    <button
                      type="button"
                      onClick={() => { setNoteError(""); setForm({ mode: "create", title: "", content: "" }); }}
                      className="rounded-lg bg-[#102a43] px-4 py-2 text-sm font-semibold text-white hover:bg-slate-800"
                    >
                      Catatan baru
                    </button>
                  )}
                </div>

                {calk.data.notes.length === 0 && !form && (
                  <p className="mt-4 rounded-lg bg-slate-50 p-4 text-sm text-slate-500">
                    Belum ada catatan naratif.
                  </p>
                )}

                <div className="mt-4 space-y-3">
                  {calk.data.notes.map(note => (
                    <article key={note.id} className="rounded-xl border border-slate-200 p-4">
                      <div className="flex flex-wrap items-start justify-between gap-2">
                        <h4 className="font-semibold text-[#102a43]">{note.title}</h4>
                        <p className="text-xs text-slate-400">
                          Diperbarui {tanggal(note.updatedAt.slice(0, 10))}
                        </p>
                      </div>
                      <p className="mt-2 whitespace-pre-wrap text-sm text-slate-700">{note.content}</p>
                      {canWrite && (
                        <div className="mt-3 flex gap-2 print:hidden">
                          <button
                            type="button"
                            disabled={noteBusy}
                            onClick={() => {
                              setNoteError("");
                              setForm({ mode: "edit", id: note.id, title: note.title, content: note.content });
                            }}
                            className="rounded-lg border border-slate-300 px-3 py-1.5 text-xs font-semibold text-slate-700 hover:bg-slate-50 disabled:opacity-40"
                          >
                            Ubah
                          </button>
                          <button
                            type="button"
                            disabled={noteBusy}
                            onClick={() => void removeNote(note.id, note.title)}
                            className="rounded-lg border border-rose-200 px-3 py-1.5 text-xs font-semibold text-rose-700 hover:bg-rose-50 disabled:opacity-40"
                          >
                            Hapus
                          </button>
                        </div>
                      )}
                    </article>
                  ))}
                </div>

                {form && (
                  <form
                    className="mt-4 space-y-3 rounded-xl border-2 border-teal-800 p-4"
                    onSubmit={e => { e.preventDefault(); void saveNote(); }}
                  >
                    <h4 className="font-semibold text-[#102a43]">
                      {form.mode === "create" ? "Catatan baru" : "Ubah catatan"}
                    </h4>
                    <label className="block">
                      <span className="text-xs font-medium text-slate-600">
                        Judul <span className="text-slate-400">({form.title.length}/200)</span>
                      </span>
                      <input
                        aria-label="Judul catatan"
                        type="text"
                        value={form.title}
                        maxLength={200}
                        onChange={e => setForm(prev => (prev ? { ...prev, title: e.target.value } : prev))}
                        className="mt-1 w-full rounded-lg border px-3 py-2 text-sm"
                        placeholder="Mis. Kebijakan pengakuan pendapatan"
                      />
                    </label>
                    <label className="block">
                      <span className="text-xs font-medium text-slate-600">
                        Isi catatan <span className="text-slate-400">({form.content.length}/4000)</span>
                      </span>
                      <textarea
                        aria-label="Isi catatan"
                        value={form.content}
                        maxLength={4000}
                        rows={5}
                        onChange={e => setForm(prev => (prev ? { ...prev, content: e.target.value } : prev))}
                        className="mt-1 w-full rounded-lg border px-3 py-2 text-sm"
                        placeholder="Naratif kebijakan, penjelasan posisi, atau catatan penting lain."
                      />
                    </label>
                    <div className="flex gap-2">
                      <button
                        type="submit"
                        disabled={noteBusy}
                        className="rounded-lg bg-[#102a43] px-4 py-2 text-sm font-semibold text-white hover:bg-slate-800 disabled:opacity-40"
                      >
                        {noteBusy ? "Menyimpan…" : "Simpan"}
                      </button>
                      <button
                        type="button"
                        disabled={noteBusy}
                        onClick={() => { setForm(null); setNoteError(""); }}
                        className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700 hover:bg-slate-50 disabled:opacity-40"
                      >
                        Batal
                      </button>
                    </div>
                  </form>
                )}
              </div>
            </>
          ) : (
            <p className="p-8 text-center text-slate-500">Tidak ada data CALK.</p>
          )}
        </div>
      )}

      <footer className="border-t bg-slate-50 px-5 py-4 print:hidden">
        <p className="text-xs text-slate-500">
          Laporan Arus Kas tidak tersedia pada tahap ini: modul kas & bank serta klasifikasi arus
          kas (operasi/pendanaan/investasi) belum ada. Menyusunnya dari tipe akun saja akan
          mengandung asumsi, sehingga dilewati dan didokumentasikan.
        </p>
      </footer>
    </section>
  );
}
