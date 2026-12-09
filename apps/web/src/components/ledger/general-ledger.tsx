"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { journalApi } from "@/lib/api/auth";
import {
  type AccountOption, type JournalPeriod, rupiah, statusBadgeClass, statusLabel, tanggal,
} from "@/components/journal/journal-types";
import {
  type AccountsPage, type ReportPeriod, type TransactionsPage,
} from "./ledger-types";
import { downloadCsv } from "./export-csv";

const PAGE_SIZE = 20;

function rangeInvalid(startDate: string, endDate: string): boolean {
  return Boolean(startDate && endDate && startDate > endDate);
}

function PeriodInfo({ period }: { period: ReportPeriod }) {
  return (
    <p className="text-xs text-slate-500">
      Periode laporan: <span className="font-semibold text-slate-700">{period.label}</span>
      {period.fiscalPeriodName ? ` · ${period.fiscalPeriodName}` : ""}
    </p>
  );
}

export function GeneralLedger() {
  const router = useRouter();
  const [periods, setPeriods] = useState<JournalPeriod[]>([]);
  const [accounts, setAccounts] = useState<AccountOption[]>([]);

  const [initialized, setInitialized] = useState(false);
  const [accountId, setAccountId] = useState("");
  const [startDate, setStartDate] = useState("");
  const [endDate, setEndDate] = useState("");
  const [periodId, setPeriodId] = useState("");
  const [search, setSearch] = useState("");
  const [sort, setSort] = useState("date");
  const [pageNumber, setPageNumber] = useState(1);

  const [accountPage, setAccountPage] = useState<AccountsPage | null>(null);
  const [transactions, setTransactions] = useState<TransactionsPage | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  // Drill-down dari Trial Balance membawa accountId + rentang pada query string.
  // Ditunda lewat setTimeout(0) agar tidak ada setState sinkron di dalam effect
  // (dan agar state awal sama saat hydrasi).
  useEffect(() => {
    const timer = window.setTimeout(() => {
      const params = new URLSearchParams(window.location.search);
      const initialAccount = params.get("accountId");
      if (initialAccount) setAccountId(initialAccount);
      const initialStart = params.get("startDate");
      if (initialStart) setStartDate(initialStart);
      const initialEnd = params.get("endDate");
      if (initialEnd) setEndDate(initialEnd);
      const initialPeriod = params.get("fiscalPeriodId");
      if (initialPeriod) setPeriodId(initialPeriod);
      setInitialized(true);
    }, 0);
    return () => window.clearTimeout(timer);
  }, []);

  useEffect(() => {
    if (!initialized) return;
    let active = true;
    void (async () => {
      try {
        const [periodList, accountList] = await Promise.all([
          journalApi<{ items: JournalPeriod[] }>("fiscal-periods"),
          journalApi<{ items: AccountOption[] }>("accounts?page=1&pageSize=100"),
        ]);
        if (!active) return;
        setPeriods(periodList.items);
        setAccounts(accountList.items.filter(x => !x.isHeader));
      } catch (e) {
        if (active) setError(e instanceof Error ? e.message : "Gagal memuat data pendukung.");
      }
    })();
    return () => { active = false; };
  }, [initialized]);

  // Nomor urut permintaan: hanya hasil terbaru yang boleh diterapkan, agar respons
  // lama yang datang terlambat tidak menimpa data filter yang lebih baru (race).
  const requestIdRef = useRef(0);

  const load = useCallback(async () => {
    if (rangeInvalid(startDate, endDate)) {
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
      if (periodId) params.set("fiscalPeriodId", periodId);
      if (accountId) {
        if (search.trim()) params.set("search", search.trim());
        params.set("page", String(pageNumber));
        params.set("pageSize", String(PAGE_SIZE));
        params.set("sort", sort);
        const data = await journalApi<TransactionsPage>(
          `general-ledger/accounts/${accountId}/transactions?${params}`);
        if (requestId === requestIdRef.current) setTransactions(data);
      } else {
        if (search.trim()) params.set("search", search.trim());
        params.set("page", String(pageNumber));
        params.set("pageSize", String(PAGE_SIZE));
        const data = await journalApi<AccountsPage>(`general-ledger/accounts?${params}`);
        if (requestId === requestIdRef.current) setAccountPage(data);
      }
    } catch (e) {
      if (requestId === requestIdRef.current) setError(e instanceof Error ? e.message : "Gagal memuat laporan.");
    } finally {
      if (requestId === requestIdRef.current) setLoading(false);
    }
  }, [accountId, startDate, endDate, periodId, search, sort, pageNumber]);

  useEffect(() => {
    if (!initialized) return;
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [initialized, load]);

  const invalidRange = rangeInvalid(startDate, endDate);
  const total = accountId ? (transactions?.total ?? 0) : (accountPage?.total ?? 0);
  const totalPages = Math.max(1, Math.ceil(total / PAGE_SIZE));
  const headerCell = "p-3 text-xs font-medium text-slate-500";

  function resetPage() { setPageNumber(1); }

  /// Sinkronkan accountId ke query string (tanpa navigasi penuh) agar konteks akun
  /// tetap ada saat kembali dari detail jurnal atau saat URL dibagikan.
  function syncAccountId(value: string) {
    const params = new URLSearchParams(window.location.search);
    if (value) params.set("accountId", value);
    else params.delete("accountId");
    const qs = params.toString();
    router.replace(qs ? `${window.location.pathname}?${qs}` : window.location.pathname, { scroll: false });
  }

  function exportCsv() {
    if (!accountId || !transactions) return;
    const params = new URLSearchParams();
    if (startDate) params.set("startDate", startDate);
    if (endDate) params.set("endDate", endDate);
    if (periodId) params.set("fiscalPeriodId", periodId);
    if (search.trim()) params.set("search", search.trim());
    params.set("sort", sort);
    const start = startDate || "awal";
    const end = endDate || "akhir";
    void downloadCsv(
      `general-ledger/accounts/${accountId}/transactions/export?${params}`,
      `general-ledger_${transactions.account.accountCode}_${start}_${end}.csv`,
    ).catch(e => setError(e instanceof Error ? e.message : "Gagal mengunduh CSV."));
  }

  return (
    <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
      <header className="flex flex-wrap items-center justify-between gap-3 border-b p-5">
        <div>
          <h1 className="text-xl font-bold text-[#102a43]">General Ledger</h1>
          <p className="mt-1 text-sm text-slate-500">
            Mutasi per akun dari jurnal terposting — Draft dikecualikan, pembalikan tetap tercatat.
          </p>
        </div>
        {accountId && transactions && (
          <button type="button" onClick={exportCsv} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700 hover:bg-slate-50">
            Ekspor CSV
          </button>
        )}
      </header>

      {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}

      <div className="flex flex-wrap gap-2 border-b p-5">
        <select
          aria-label="Pilih akun"
          value={accountId}
          onChange={e => { setAccountId(e.target.value); syncAccountId(e.target.value); resetPage(); }}
          className="min-w-64 flex-1 rounded-lg border px-3 py-2 text-sm"
        >
          <option value="">Semua akun (daftar saldo)</option>
          {accounts.map(a => (
            <option key={a.id} value={a.id}>
              {a.accountCode} — {a.accountName}{a.isActive ? "" : " (nonaktif)"}
            </option>
          ))}
        </select>
        <input
          aria-label="Cari"
          value={search}
          onChange={e => { setSearch(e.target.value); resetPage(); }}
          placeholder={accountId ? "Cari nomor, deskripsi, referensi" : "Cari kode atau nama akun"}
          className="min-w-56 flex-1 rounded-lg border px-3 py-2 text-sm"
        />
        <input aria-label="Tanggal mulai" type="date" value={startDate} onChange={e => { setStartDate(e.target.value); resetPage(); }} className="rounded-lg border px-3 py-2 text-sm" />
        <input aria-label="Tanggal akhir" type="date" value={endDate} onChange={e => { setEndDate(e.target.value); resetPage(); }} className="rounded-lg border px-3 py-2 text-sm" />
        <select aria-label="Filter periode" value={periodId} onChange={e => { setPeriodId(e.target.value); resetPage(); }} className="rounded-lg border px-3 py-2 text-sm">
          <option value="">Semua periode</option>
          {periods.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}
        </select>
        {accountId && (
          <button
            type="button"
            onClick={() => { setSort(sort === "date" ? "-date" : "date"); resetPage(); }}
            className="rounded-lg border border-slate-300 px-3 py-2 text-sm font-semibold text-slate-700 hover:bg-slate-50"
          >
            Tanggal {sort === "date" ? "↑" : "↓"}
          </button>
        )}
        {accountId && (
          <button
            type="button"
            onClick={() => { setAccountId(""); setSearch(""); syncAccountId(""); resetPage(); }}
            className="rounded-lg border border-slate-300 px-3 py-2 text-sm font-semibold text-slate-700 hover:bg-slate-50"
          >
            Kembali ke daftar akun
          </button>
        )}
      </div>

      {invalidRange && (
        <p role="alert" className="mx-5 mb-4 rounded-lg bg-amber-50 p-3 text-sm text-amber-800">
          Tanggal mulai tidak boleh lebih besar dari tanggal akhir.
        </p>
      )}

      {loading && !accountPage && !transactions ? (
        <p className="p-8 text-center text-slate-500">Memuat laporan…</p>
      ) : accountId && transactions ? (
        <AccountTransactions
          data={transactions}
          period={transactions.period}
          headerCell={headerCell}
          sort={sort}
          onToggleSort={() => { setSort(sort === "date" ? "-date" : "date"); resetPage(); }}
          pageNumber={pageNumber}
          totalPages={totalPages}
          onPage={setPageNumber}
          loading={loading}
        />
      ) : (
        <>
          {accountPage && (
            <div className="flex flex-wrap items-center justify-between gap-3 px-5 pt-5">
              <PeriodInfo period={accountPage.period} />
              <p className="text-xs text-slate-500">
                Total debit {rupiah(accountPage.totalDebit)} · total kredit {rupiah(accountPage.totalCredit)} ·{" "}
                {accountPage.difference === 0 ? (
                  <span className="font-semibold text-emerald-700">selisih {rupiah(accountPage.difference)} (seimbang)</span>
                ) : (
                  <span role="alert" className="font-semibold text-rose-700">selisih {rupiah(accountPage.difference)}</span>
                )}
              </p>
            </div>
          )}
          <div className="overflow-x-auto">
            <table className="w-full min-w-[900px] text-left text-sm">
              <caption className="sr-only">Daftar akun dengan saldo awal, mutasi, dan saldo akhir</caption>
              <thead className="border-b bg-slate-50">
                <tr>
                  <th scope="col" className={headerCell}>Kode</th>
                  <th scope="col" className={headerCell}>Nama akun</th>
                  <th scope="col" className={`${headerCell} text-right`}>Saldo awal</th>
                  <th scope="col" className={`${headerCell} text-right`}>Debit</th>
                  <th scope="col" className={`${headerCell} text-right`}>Kredit</th>
                  <th scope="col" className={`${headerCell} text-right`}>Saldo akhir</th>
                  <th scope="col" className={`${headerCell} text-right`}>Transaksi</th>
                </tr>
              </thead>
              <tbody className="divide-y">
                {accountPage?.items.map(row => (
                  <tr key={row.accountId} className="hover:bg-slate-50">
                    <td className="p-3">
                      <button
                        type="button"
                        onClick={() => { setAccountId(row.accountId); syncAccountId(row.accountId); resetPage(); }}
                        className="font-mono text-xs font-semibold text-teal-800 hover:underline"
                      >
                        {row.accountCode}
                      </button>
                    </td>
                    <td className="p-3">
                      {row.accountName}
                      {!row.isActive && <span className="ml-2 rounded-full bg-slate-100 px-2 py-0.5 text-xs text-slate-500">nonaktif</span>}
                    </td>
                    <td className="whitespace-nowrap p-3 text-right font-mono text-xs">{rupiah(row.openingBalance)}</td>
                    <td className="whitespace-nowrap p-3 text-right font-mono text-xs">{rupiah(row.totalDebit)}</td>
                    <td className="whitespace-nowrap p-3 text-right font-mono text-xs">{rupiah(row.totalCredit)}</td>
                    <td className="whitespace-nowrap p-3 text-right font-mono text-xs font-semibold">{rupiah(row.closingBalance)}</td>
                    <td className="whitespace-nowrap p-3 text-right text-xs text-slate-500">{row.transactionCount}</td>
                  </tr>
                ))}
                {accountPage?.items.length === 0 && (
                  <tr>
                    <td colSpan={7} className="p-10 text-center text-slate-500">
                      Tidak ada akun yang cocok dengan filter.
                    </td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
          <footer className="flex flex-wrap items-center justify-between gap-3 border-t px-5 py-3 text-xs text-slate-500">
            <span>{accountPage?.total ?? 0} akun · Halaman {accountPage?.page ?? 1} dari {totalPages}</span>
            <PageButtons page={accountPage?.page ?? 1} totalPages={totalPages} onPage={setPageNumber} />
          </footer>
        </>
      )}
    </section>
  );
}

function PageButtons({ page, totalPages, onPage }: { page: number; totalPages: number; onPage: (n: number) => void }) {
  return (
    <span className="flex gap-2">
      <button
        type="button"
        disabled={page <= 1}
        onClick={() => onPage(Math.max(1, page - 1))}
        className="rounded-lg border px-3 py-1.5 font-semibold text-slate-700 disabled:opacity-40"
      >
        Sebelumnya
      </button>
      <button
        type="button"
        disabled={page >= totalPages}
        onClick={() => onPage(page + 1)}
        className="rounded-lg border px-3 py-1.5 font-semibold text-slate-700 disabled:opacity-40"
      >
        Berikutnya
      </button>
    </span>
  );
}

function AccountTransactions({
  data, period, headerCell, sort, onToggleSort, pageNumber, totalPages, onPage, loading,
}: {
  data: TransactionsPage;
  period: ReportPeriod;
  headerCell: string;
  sort: string;
  onToggleSort: () => void;
  pageNumber: number;
  totalPages: number;
  onPage: (n: number) => void;
  loading: boolean;
}) {
  const account = data.account;
  return (
    <>
      <div className="flex flex-wrap items-center justify-between gap-3 px-5 pt-5">
        <div>
          <h2 className="font-mono text-sm font-bold text-[#102a43]">
            {account.accountCode} — {account.accountName}
          </h2>
          <p className="mt-1 text-xs text-slate-500">
            {account.isActive ? "Akun aktif" : "Akun nonaktif"}
            {account.isHeader ? " · akun induk" : ""}
          </p>
        </div>
        <PeriodInfo period={period} />
      </div>

      <dl className="mx-5 mt-4 grid gap-3 rounded-xl bg-slate-50 p-4 sm:grid-cols-2 lg:grid-cols-4">
        <div>
          <dt className="text-xs text-slate-500">Saldo awal</dt>
          <dd className="mt-1 font-mono text-sm font-semibold text-[#102a43]">{rupiah(data.openingBalance)}</dd>
        </div>
        <div>
          <dt className="text-xs text-slate-500">Total debit</dt>
          <dd className="mt-1 font-mono text-sm font-semibold text-[#102a43]">{rupiah(data.totalDebit)}</dd>
        </div>
        <div>
          <dt className="text-xs text-slate-500">Total kredit</dt>
          <dd className="mt-1 font-mono text-sm font-semibold text-[#102a43]">{rupiah(data.totalCredit)}</dd>
        </div>
        <div>
          <dt className="text-xs text-slate-500">Saldo akhir</dt>
          <dd className="mt-1 font-mono text-sm font-semibold text-teal-800">{rupiah(data.closingBalance)}</dd>
        </div>
      </dl>

      <div className="overflow-x-auto p-5">
        <table className="w-full min-w-[860px] text-left text-sm">
          <caption className="sr-only">Mutasi transaksi akun {account.accountCode} dengan saldo berjalan</caption>
          <thead className="border-b bg-slate-50">
            <tr>
              <th scope="col" className={headerCell}>
                <button type="button" onClick={onToggleSort} className="font-semibold hover:text-teal-800">
                  Tanggal <span aria-hidden>{sort === "date" ? "↑" : "↓"}</span>
                </button>
              </th>
              <th scope="col" className={headerCell}>No. Jurnal</th>
              <th scope="col" className={headerCell}>Deskripsi</th>
              <th scope="col" className={`${headerCell} text-right`}>Debit</th>
              <th scope="col" className={`${headerCell} text-right`}>Kredit</th>
              <th scope="col" className={`${headerCell} text-right`}>Saldo</th>
            </tr>
          </thead>
          <tbody className="divide-y">
            {data.items.map(row => (
              <tr key={row.journalLineId} className={`hover:bg-slate-50 ${loading ? "opacity-60" : ""}`}>
                <td className="whitespace-nowrap p-3">{tanggal(row.journalDate)}</td>
                <td className="whitespace-nowrap p-3">
                  <Link href={`/accounting/general-journal/${row.journalId}`} className="font-mono text-xs font-semibold text-teal-800 hover:underline">
                    {row.journalNumber}
                  </Link>
                  <span className={`ml-2 rounded-full px-2 py-0.5 text-xs font-semibold ${statusBadgeClass(row.status)}`}>
                    {statusLabel(row.status)}
                  </span>
                </td>
                <td className="max-w-72 p-3">
                  <span className="block truncate text-slate-700">{row.description}</span>
                  {row.lineDescription && <span className="mt-0.5 block truncate text-xs text-slate-400">{row.lineDescription}</span>}
                  {row.referenceNumber && <span className="mt-0.5 block text-xs text-slate-400">Ref: {row.referenceNumber}</span>}
                </td>
                <td className="whitespace-nowrap p-3 text-right font-mono text-xs">{row.debit ? rupiah(row.debit) : "—"}</td>
                <td className="whitespace-nowrap p-3 text-right font-mono text-xs">{row.credit ? rupiah(row.credit) : "—"}</td>
                <td className="whitespace-nowrap p-3 text-right font-mono text-xs font-semibold">{rupiah(row.runningBalance)}</td>
              </tr>
            ))}
            {data.items.length === 0 && (
              <tr>
                <td colSpan={6} className="p-10 text-center text-slate-500">
                  Belum ada transaksi pada rentang ini.
                </td>
              </tr>
            )}
          </tbody>
          <tfoot className="border-t bg-slate-50">
            <tr>
              <td colSpan={3} className="p-3 text-xs font-semibold text-slate-600">Total mutasi</td>
              <td className="whitespace-nowrap p-3 text-right font-mono text-xs font-semibold">{rupiah(data.totalDebit)}</td>
              <td className="whitespace-nowrap p-3 text-right font-mono text-xs font-semibold">{rupiah(data.totalCredit)}</td>
              <td className="whitespace-nowrap p-3 text-right font-mono text-xs font-semibold text-teal-800">{rupiah(data.closingBalance)}</td>
            </tr>
          </tfoot>
        </table>
      </div>
      <footer className="flex flex-wrap items-center justify-between gap-3 border-t px-5 py-3 text-xs text-slate-500">
        <span>{data.total} baris · Halaman {data.page} dari {totalPages}</span>
        <PageButtons page={pageNumber} totalPages={totalPages} onPage={onPage} />
      </footer>
    </>
  );
}
