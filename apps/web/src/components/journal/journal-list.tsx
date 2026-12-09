"use client";

import { useCallback, useEffect, useState } from "react";
import Link from "next/link";
import { journalApi, type SessionUser } from "@/lib/api/auth";
import {
  type AccountOption, type JournalPeriod, type JournalStatus, type JournalSummary, type Paged,
  rupiah, statusBadgeClass, statusLabel, tanggal,
} from "./journal-types";

type SortKey = "journalnumber" | "journaldate" | "totaldebit" | "createdat";

function SortHeader({ column, label, sort, onToggle }: { column: SortKey; label: string; sort: string; onToggle: (key: SortKey) => void }) {
  const active = sort === `-${column}` || sort === column;
  return (
    <button type="button" onClick={() => onToggle(column)} className={`font-semibold hover:text-teal-800 ${active ? "text-teal-800" : ""}`}>
      {label}
      <span aria-hidden className="ml-1">{sort === `-${column}` ? "↓" : sort === column ? "↑" : "↕"}</span>
    </button>
  );
}

export function JournalList({ user }: { user: SessionUser }) {
  const canWrite = user.roles.includes("Administrator") || user.roles.includes("Accountant");
  const isAdmin = user.roles.includes("Administrator");

  const [page, setPage] = useState<Paged<JournalSummary> | null>(null);
  const [periods, setPeriods] = useState<JournalPeriod[]>([]);
  const [accounts, setAccounts] = useState<AccountOption[]>([]);
  const [users, setUsers] = useState<{ id: string; fullName: string }[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");

  const [search, setSearch] = useState("");
  const [startDate, setStartDate] = useState("");
  const [endDate, setEndDate] = useState("");
  const [periodId, setPeriodId] = useState("");
  const [accountId, setAccountId] = useState("");
  const [status, setStatus] = useState<"" | JournalStatus>("");
  const [createdBy, setCreatedBy] = useState("");
  const [sort, setSort] = useState("-journaldate");
  const [pageNumber, setPageNumber] = useState(1);

  useEffect(() => {
    let active = true;
    void (async () => {
      try {
        const [periodList, accountList] = await Promise.all([
          journalApi<{ items: JournalPeriod[] }>("fiscal-periods"),
          journalApi<Paged<AccountOption>>("accounts?page=1&pageSize=100"),
        ]);
        if (!active) return;
        setPeriods(periodList.items);
        setAccounts(accountList.items.filter(x => !x.isHeader));
        if (isAdmin) {
          const userList = await journalApi<Paged<{ id: string; fullName: string }>>("users?page=1&pageSize=50");
          if (active) setUsers(userList.items);
        }
      } catch (e) {
        if (active) setError(e instanceof Error ? e.message : "Gagal memuat data pendukung.");
      }
    })();
    return () => { active = false; };
  }, [isAdmin]);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      setError("");
      const params = new URLSearchParams();
      params.set("page", String(pageNumber));
      params.set("pageSize", "20");
      params.set("sort", sort);
      if (search.trim()) params.set("search", search.trim());
      if (startDate) params.set("startDate", startDate);
      if (endDate) params.set("endDate", endDate);
      if (periodId) params.set("fiscalPeriodId", periodId);
      if (accountId) params.set("accountId", accountId);
      if (status) params.set("status", status);
      if (createdBy) params.set("createdBy", createdBy);
      setPage(await journalApi<Paged<JournalSummary>>(`journals?${params}`));
    } catch (e) {
      setError(e instanceof Error ? e.message : "Gagal memuat jurnal.");
    } finally {
      setLoading(false);
    }
  }, [pageNumber, sort, search, startDate, endDate, periodId, accountId, status, createdBy]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  function toggleSort(key: SortKey) {
    setPageNumber(1);
    setSort(sort === `-${key}` ? key : `-${key}`);
  }

  const totalPages = Math.max(1, Math.ceil((page?.total ?? 0) / 20));
  const headerCell = "p-3 text-xs font-medium text-slate-500";

  return (
    <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
      <header className="flex flex-wrap items-center justify-between gap-3 border-b p-5">
        <div>
          <h1 className="text-xl font-bold text-[#102a43]">Jurnal umum</h1>
          <p className="mt-1 text-sm text-slate-500">Jurnal dua arah berstatus Draft, Terposting, dan Dibalik.</p>
        </div>
        {canWrite && (
          <Link href="/accounting/general-journal/create" className="rounded-lg bg-[#102a43] px-4 py-2 text-sm font-semibold text-white">
            Buat jurnal
          </Link>
        )}
      </header>

      {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}

      <div className="flex flex-wrap gap-2 border-b p-5">
        <input
          aria-label="Cari jurnal"
          value={search}
          onChange={e => { setSearch(e.target.value); setPageNumber(1); }}
          placeholder="Cari nomor, deskripsi, referensi"
          className="min-w-56 flex-1 rounded-lg border px-3 py-2 text-sm"
        />
        <input aria-label="Tanggal mulai" type="date" value={startDate} onChange={e => { setStartDate(e.target.value); setPageNumber(1); }} className="rounded-lg border px-3 py-2 text-sm" />
        <input aria-label="Tanggal akhir" type="date" value={endDate} onChange={e => { setEndDate(e.target.value); setPageNumber(1); }} className="rounded-lg border px-3 py-2 text-sm" />
        <select aria-label="Filter periode" value={periodId} onChange={e => { setPeriodId(e.target.value); setPageNumber(1); }} className="rounded-lg border px-3 py-2 text-sm">
          <option value="">Semua periode</option>
          {periods.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}
        </select>
        <select aria-label="Filter akun" value={accountId} onChange={e => { setAccountId(e.target.value); setPageNumber(1); }} className="rounded-lg border px-3 py-2 text-sm">
          <option value="">Semua akun</option>
          {accounts.map(a => (
            <option key={a.id} value={a.id}>
              {a.accountCode} — {a.accountName}{a.isActive ? "" : " (nonaktif)"}
            </option>
          ))}
        </select>
        <select aria-label="Filter status" value={status} onChange={e => { setStatus(e.target.value as "" | JournalStatus); setPageNumber(1); }} className="rounded-lg border px-3 py-2 text-sm">
          <option value="">Semua status</option>
          <option value="Draft">Draft</option>
          <option value="Posted">Terposting</option>
          <option value="Reversed">Dibalik</option>
        </select>
        {isAdmin && (
          <select aria-label="Filter pembuat" value={createdBy} onChange={e => { setCreatedBy(e.target.value); setPageNumber(1); }} className="rounded-lg border px-3 py-2 text-sm">
            <option value="">Semua pembuat</option>
            {users.map(u => <option key={u.id} value={u.id}>{u.fullName}</option>)}
          </select>
        )}
      </div>

      {loading && !page ? (
        <p className="p-8 text-center text-slate-500">Memuat jurnal…</p>
      ) : (
        <>
          <div className="overflow-x-auto">
            <table className="w-full min-w-[900px] text-left text-sm">
              <thead className="border-b bg-slate-50">
                <tr>
                  <th className={headerCell}><SortHeader column="journalnumber" label="Nomor / deskripsi" sort={sort} onToggle={toggleSort} /></th>
                  <th className={headerCell}><SortHeader column="journaldate" label="Tanggal" sort={sort} onToggle={toggleSort} /></th>
                  <th className={`${headerCell} text-right`}><SortHeader column="totaldebit" label="Total debit" sort={sort} onToggle={toggleSort} /></th>
                  <th className={`${headerCell} text-right`}>Total kredit</th>
                  <th className={headerCell}>Periode</th>
                  <th className={headerCell}>Status</th>
                  <th className={headerCell}><SortHeader column="createdat" label="Dibuat" sort={sort} onToggle={toggleSort} /></th>
                </tr>
              </thead>
              <tbody className="divide-y">
                {page?.items.map(item => (
                  <tr key={item.id} className="hover:bg-slate-50">
                    <td className="p-3">
                      <Link href={`/accounting/general-journal/${item.id}`} className="font-mono text-xs font-semibold text-teal-800 hover:underline">
                        {item.journalNumber}
                      </Link>
                      <p className="mt-1 max-w-64 truncate text-slate-700">{item.description}</p>
                    </td>
                    <td className="whitespace-nowrap p-3">{tanggal(item.journalDate)}</td>
                    <td className="whitespace-nowrap p-3 text-right font-mono text-xs">{rupiah(item.totalDebit)}</td>
                    <td className="whitespace-nowrap p-3 text-right font-mono text-xs">{rupiah(item.totalCredit)}</td>
                    <td className="whitespace-nowrap p-3 text-xs text-slate-500">{item.fiscalPeriodName}</td>
                    <td className="p-3">
                      <span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${statusBadgeClass(item.status)}`}>
                        {statusLabel(item.status)}
                      </span>
                    </td>
                    <td className="whitespace-nowrap p-3 text-xs text-slate-500">
                      {new Date(item.createdAt).toLocaleString("id-ID", { day: "2-digit", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit" })}
                      <p>{item.createdByName ?? "—"}</p>
                    </td>
                  </tr>
                ))}
                {page?.items.length === 0 && (
                  <tr>
                    <td colSpan={7} className="p-10 text-center text-slate-500">
                      Tidak ada jurnal yang cocok dengan filter.
                    </td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
          <footer className="flex flex-wrap items-center justify-between gap-3 border-t px-5 py-3 text-xs text-slate-500">
            <span>
              {page?.total ?? 0} jurnal · Halaman {page?.page ?? 1} dari {totalPages}
            </span>
            <span className="flex gap-2">
              <button
                type="button"
                disabled={(page?.page ?? 1) <= 1}
                onClick={() => setPageNumber(n => Math.max(1, n - 1))}
                className="rounded-lg border px-3 py-1.5 font-semibold text-slate-700 disabled:opacity-40"
              >
                Sebelumnya
              </button>
              <button
                type="button"
                disabled={(page?.page ?? 1) >= totalPages}
                onClick={() => setPageNumber(n => n + 1)}
                className="rounded-lg border px-3 py-1.5 font-semibold text-slate-700 disabled:opacity-40"
              >
                Berikutnya
              </button>
            </span>
          </footer>
        </>
      )}
    </section>
  );
}
