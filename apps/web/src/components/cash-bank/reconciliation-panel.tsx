"use client";

import { useCallback, useEffect, useRef, useState, type FormEvent } from "react";
import { adminApi, adminApiMessage, type SessionUser } from "@/lib/api/auth";
import { type Paged, rupiah, tanggal } from "@/components/journal/journal-types";
import {
  type BankAccount,
  type ReconciliationDetail,
  type ReconciliationListItem,
  type ReconciliationStatus,
  type StatementLine,
  bankTypeLabel,
  isExactMatch,
  lineEffect,
  reconciliationStatusBadgeClass,
  reconciliationStatusLabel,
  todayIso,
} from "./cash-bank-types";
import { BankNav } from "./bank-nav";

const STATUSES: ReconciliationStatus[] = ["Draft", "InProgress", "Completed"];

const message = (cause: unknown, fallback: string): string => (cause instanceof Error ? cause.message : fallback);

/** Rekonsiliasi bank (§9): input mutasi rekening manual, match/unmatch, selisih, penyelesaian terkendali. */
export function ReconciliationPanel({ user }: { user: SessionUser }) {
  const canWrite = user.roles.includes("Administrator") || user.roles.includes("Accountant");

  const [bankAccounts, setBankAccounts] = useState<BankAccount[]>([]);
  const [list, setList] = useState<Paged<ReconciliationListItem> | null>(null);
  const [loading, setLoading] = useState(true);
  const [filterBank, setFilterBank] = useState("");
  const [filterStatus, setFilterStatus] = useState("");
  const [page, setPage] = useState(1);

  const [showCreate, setShowCreate] = useState(false);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [detail, setDetail] = useState<ReconciliationDetail | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);
  const [tab, setTab] = useState<"summary" | "lines" | "internal">("summary");
  const [showEdit, setShowEdit] = useState(false);
  const [showLineForm, setShowLineForm] = useState(false);
  const [matchChoice, setMatchChoice] = useState<Record<string, string>>({});

  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const listReqRef = useRef(0);

  const loadList = useCallback(async () => {
    const requestId = ++listReqRef.current;
    const params = new URLSearchParams({ page: String(page), pageSize: "20" });
    if (filterBank) params.set("bankAccountId", filterBank);
    if (filterStatus) params.set("status", filterStatus);
    try {
      const data = await adminApi<Paged<ReconciliationListItem>>(`bank/reconciliations?${params.toString()}`);
      if (requestId === listReqRef.current) { setList(data); setLoading(false); }
    } catch (cause) {
      if (requestId === listReqRef.current) { setLoading(false); setError(message(cause, "Gagal memuat rekonsiliasi.")); }
    }
  }, [filterBank, filterStatus, page]);

  const loadDetail = useCallback(async (id: string) => {
    setDetailLoading(true);
    try {
      const data = await adminApi<ReconciliationDetail>(`bank/reconciliations/${id}`);
      setDetail(data);
      setMatchChoice({});
    } catch (cause) {
      setError(message(cause, "Detail rekonsiliasi gagal dimuat."));
    } finally {
      setDetailLoading(false);
    }
  }, []);

  useEffect(() => {
    const timer = window.setTimeout(() => { void loadList(); }, 0);
    return () => window.clearTimeout(timer);
  }, [loadList]);

  useEffect(() => {
    let isMounted = true;
    void adminApi<Paged<BankAccount>>("bank/accounts?page=1&pageSize=50")
      .then(data => { if (isMounted) setBankAccounts(data.items.filter(item => item.isActive)); })
      .catch(cause => { if (isMounted) setError(message(cause, "Gagal memuat rekening bank.")); });
    return () => { isMounted = false; };
  }, []);

  useEffect(() => {
    if (!selectedId) return;
    const timer = window.setTimeout(() => { void loadDetail(selectedId); }, 0);
    return () => window.clearTimeout(timer);
  }, [selectedId, loadDetail]);

  const refresh = async () => {
    await loadList();
    if (selectedId) await loadDetail(selectedId);
  };

  // ---------- Aksi ----------

  async function create(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true); setError(""); setNotice("");
    const form = new FormData(event.currentTarget);
    try {
      const dto = await adminApi<ReconciliationDetail>("bank/reconciliations", {
        method: "POST",
        body: {
          bankAccountId: String(form.get("bankAccountId")),
          periodStart: String(form.get("periodStart")),
          periodEnd: String(form.get("periodEnd")),
          openingBalance: Number(form.get("openingBalance")),
          closingBalance: Number(form.get("closingBalance")),
        },
      });
      setNotice(`Rekonsiliasi ${dto.bankName} ${tanggal(dto.periodStart)} – ${tanggal(dto.periodEnd)} dibuat.`);
      setShowCreate(false);
      setTab("lines");
      setDetail(null);
      setDetailLoading(true);
      setSelectedId(dto.id);
      await loadList();
    } catch (cause) {
      setError(message(cause, "Rekonsiliasi gagal dibuat."));
    } finally {
      setBusy(false);
    }
  }

  async function update(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!detail) return;
    setBusy(true); setError(""); setNotice("");
    const form = new FormData(event.currentTarget);
    try {
      const msg = await adminApiMessage(`bank/reconciliations/${detail.id}`, {
        method: "PUT",
        body: {
          bankAccountId: detail.bankAccountId,
          periodStart: String(form.get("periodStart")),
          periodEnd: String(form.get("periodEnd")),
          openingBalance: Number(form.get("openingBalance")),
          closingBalance: Number(form.get("closingBalance")),
        },
      });
      setNotice(msg);
      setShowEdit(false);
      await refresh();
    } catch (cause) {
      setError(message(cause, "Rekonsiliasi gagal diperbarui."));
    } finally {
      setBusy(false);
    }
  }

  async function addLine(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!detail) return;
    const form = new FormData(event.currentTarget);
    const debit = Number(form.get("debit") || 0);
    const credit = Number(form.get("credit") || 0);
    if (debit < 0 || credit < 0) { setError("Nominal tidak boleh negatif."); return; }
    if ((debit > 0 ? 1 : 0) + (credit > 0 ? 1 : 0) !== 1) {
      setError("Isi tepat satu sisi: Debet atau Kredit (salah satunya nol).");
      return;
    }
    setBusy(true); setError(""); setNotice("");
    try {
      await adminApi(`bank/reconciliations/${detail.id}/statement-lines`, {
        method: "POST",
        body: {
          transactionDate: String(form.get("transactionDate")),
          description: String(form.get("description")),
          referenceNumber: String(form.get("referenceNumber") ?? "").trim() || null,
          debit,
          credit,
          externalReference: String(form.get("externalReference") ?? "").trim() || null,
        },
      });
      setNotice("Baris statement ditambahkan.");
      setShowLineForm(false);
      await loadDetail(detail.id);
      void loadList();
    } catch (cause) {
      setError(message(cause, "Baris statement gagal ditambahkan."));
    } finally {
      setBusy(false);
    }
  }

  async function removeLine(line: StatementLine) {
    if (!detail) return;
    if (!window.confirm(`Hapus baris statement "${line.description}" (${rupiah(lineEffect(line))})?`)) return;
    setBusy(true); setError(""); setNotice("");
    try {
      const msg = await adminApiMessage(`bank/reconciliations/${detail.id}/statement-lines/${line.id}`, { method: "DELETE" });
      setNotice(msg);
      await loadDetail(detail.id);
      void loadList();
    } catch (cause) {
      setError(message(cause, "Baris statement gagal dihapus."));
    } finally {
      setBusy(false);
    }
  }

  async function matchLine(line: StatementLine, transactionId: string) {
    if (!detail) return;
    setBusy(true); setError(""); setNotice("");
    try {
      await adminApi(`bank/reconciliations/${detail.id}/match`, { method: "POST", body: { statementLineId: line.id, transactionId } });
      setNotice("Baris statement di-match.");
      await loadDetail(detail.id);
      void loadList();
    } catch (cause) {
      setError(message(cause, "Match gagal."));
    } finally {
      setBusy(false);
    }
  }

  async function unmatchLine(line: StatementLine) {
    if (!detail) return;
    setBusy(true); setError(""); setNotice("");
    try {
      const msg = await adminApiMessage(`bank/reconciliations/${detail.id}/unmatch`, { method: "POST", body: { statementLineId: line.id } });
      setNotice(msg);
      await loadDetail(detail.id);
      void loadList();
    } catch (cause) {
      setError(message(cause, "Match gagal dibatalkan."));
    } finally {
      setBusy(false);
    }
  }

  async function complete(detailId: string) {
    if (!window.confirm("Selesaikan rekonsiliasi? Status menjadi Completed dan rekonsiliasi tidak dapat diubah lagi.")) return;
    setBusy(true); setError(""); setNotice("");
    try {
      const msg = await adminApiMessage(`bank/reconciliations/${detailId}/complete`, { method: "POST" });
      setNotice(msg);
      await refresh();
    } catch (cause) {
      setError(message(cause, "Rekonsiliasi gagal diselesaikan."));
    } finally {
      setBusy(false);
    }
  }

  const totalPages = Math.max(1, Math.ceil((list?.total ?? 0) / 20));
  const editable = Boolean(detail && detail.status !== "Completed" && canWrite);
  const summary = detail?.summary;

  const tabs: { id: typeof tab; label: string }[] = [
    { id: "summary", label: "Ringkasan" },
    { id: "lines", label: `Baris statement${detail ? ` (${detail.lines.length})` : ""}` },
    { id: "internal", label: `Transaksi internal${detail ? ` (${detail.unmatchedTransactions.length} belum cocok)` : ""}` },
  ];

  return (
    <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
      <div className="flex flex-wrap items-center justify-between gap-3 border-b border-slate-200 p-5">
        <div>
          <h1 className="text-xl font-bold text-[#102a43]">Rekonsiliasi bank</h1>
          <p className="mt-1 text-sm text-slate-500">Cocokkan mutasi rekening bank dengan transaksi internal. Modul ini tidak membuat jurnal.</p>
        </div>
        {canWrite && (
          <button onClick={() => { setShowCreate(!showCreate); setError(""); }} className="rounded-lg bg-[#102a43] px-4 py-2 text-sm font-semibold text-white">
            {showCreate ? "Tutup form" : "Buat rekonsiliasi"}
          </button>
        )}
      </div>

      <BankNav />

      {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}
      {notice && <p role="status" className="m-5 rounded-lg bg-emerald-50 p-3 text-sm text-emerald-800">{notice}</p>}

      {showCreate && (
        <form onSubmit={create} className="grid gap-3 border-b border-slate-200 bg-slate-50 p-5 sm:grid-cols-2 lg:grid-cols-3">
          <label className="grid gap-1 text-sm">Rekening bank<select name="bankAccountId" required className="rounded-lg border border-slate-300 px-3 py-2"><option value="">— pilih —</option>{bankAccounts.map(item => <option key={item.id} value={item.id}>{item.bankName} {item.accountNumberMasked}</option>)}</select></label>
          <label className="grid gap-1 text-sm">Periode dari<input type="date" name="periodStart" required className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <label className="grid gap-1 text-sm">Periode sampai<input type="date" name="periodEnd" required className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <label className="grid gap-1 text-sm">Saldo awal mutasi (Rp)<input name="openingBalance" type="number" required step="0.01" defaultValue={0} className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <label className="grid gap-1 text-sm">Saldo akhir mutasi (Rp)<input name="closingBalance" type="number" required step="0.01" defaultValue={0} className="rounded-lg border border-slate-300 px-3 py-2" /></label>
          <div className="flex items-end gap-2">
            <button disabled={busy} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">{busy ? "Menyimpan…" : "Simpan rekonsiliasi"}</button>
            <button type="button" onClick={() => setShowCreate(false)} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold text-slate-700">Batal</button>
          </div>
        </form>
      )}

      <div className="flex flex-wrap gap-3 p-5 pb-0">
        <label className="grid gap-1 text-xs text-slate-500">Rekening bank<select value={filterBank} onChange={event => { setFilterBank(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900"><option value="">Semua</option>{bankAccounts.map(item => <option key={item.id} value={item.id}>{item.bankName} {item.accountNumberMasked}</option>)}</select></label>
        <label className="grid gap-1 text-xs text-slate-500">Status<select value={filterStatus} onChange={event => { setFilterStatus(event.target.value); setPage(1); }} className="rounded-lg border border-slate-300 px-3 py-2 text-sm text-slate-900"><option value="">Semua</option>{STATUSES.map(item => <option key={item} value={item}>{reconciliationStatusLabel(item)}</option>)}</select></label>
      </div>

      <div className="p-5 pb-0">
        {loading ? (
          <p className="p-8 text-center text-sm text-slate-500">Memuat rekonsiliasi…</p>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full min-w-[900px] text-left text-sm">
              <thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                <tr>
                  <th className="px-4 py-3">Bank</th>
                  <th className="px-4 py-3">Periode</th>
                  <th className="px-4 py-3">Status</th>
                  <th className="px-4 py-3 text-right">Saldo awal</th>
                  <th className="px-4 py-3 text-right">Saldo akhir</th>
                  <th className="px-4 py-3 text-right">Baris</th>
                  <th className="px-4 py-3 text-right">Match</th>
                  <th className="px-4 py-3">Tindakan</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100">
                {(list?.items ?? []).map(item => (
                  <tr key={item.id} className={selectedId === item.id ? "bg-teal-50/40" : undefined}>
                    <td className="px-4 py-3"><p className="font-semibold text-slate-900">{item.bankName}</p><p className="font-mono text-xs text-slate-500">{item.accountNumberMasked}</p></td>
                    <td className="px-4 py-3 text-slate-600">{tanggal(item.periodStart)} – {tanggal(item.periodEnd)}</td>
                    <td className="px-4 py-3"><span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${reconciliationStatusBadgeClass(item.status)}`}>{reconciliationStatusLabel(item.status)}</span></td>
                    <td className="px-4 py-3 text-right text-slate-600">{rupiah(item.openingBalance)}</td>
                    <td className="px-4 py-3 text-right text-slate-600">{rupiah(item.closingBalance)}</td>
                    <td className="px-4 py-3 text-right text-slate-700">{item.lineCount}</td>
                    <td className="px-4 py-3 text-right text-slate-700">{item.matchedCount}</td>
                    <td className="px-4 py-3">
                      <button disabled={busy} onClick={() => {
                        if (selectedId === item.id) { void loadDetail(item.id); return; }
                        setDetail(null); setDetailLoading(true); setSelectedId(item.id); setTab("summary"); setError("");
                      }} className="font-semibold text-teal-800 disabled:opacity-50">
                        {selectedId === item.id ? "Terbuka" : "Buka"}
                      </button>
                    </td>
                  </tr>
                ))}
                {list && list.items.length === 0 && (
                  <tr><td colSpan={8} className="px-4 py-10 text-center text-slate-500">Belum ada rekonsiliasi{filterBank || filterStatus ? " pada filter ini" : ""}. {canWrite ? "Buat rekonsiliasi untuk memulai." : ""}</td></tr>
                )}
              </tbody>
            </table>
          </div>
        )}
        <div className="mt-4 flex items-center justify-between text-sm text-slate-600">
          <span>{list?.total ?? 0} rekonsiliasi · halaman {page} dari {totalPages}</span>
          <div className="flex gap-2">
            <button disabled={busy || page <= 1} onClick={() => setPage(page - 1)} className="rounded-lg border border-slate-300 px-3 py-1.5 font-semibold disabled:opacity-40">Sebelumnya</button>
            <button disabled={busy || page >= totalPages} onClick={() => setPage(page + 1)} className="rounded-lg border border-slate-300 px-3 py-1.5 font-semibold disabled:opacity-40">Berikutnya</button>
          </div>
        </div>
      </div>

      {/* ---------- Detail ---------- */}
      {selectedId && (
        <div className="border-t border-slate-200 p-5">
          {detailLoading && !detail ? (
            <p className="p-8 text-center text-sm text-slate-500">Memuat detail…</p>
          ) : detail && (
            <>
              <div className="flex flex-wrap items-start justify-between gap-3">
                <div>
                  <div className="flex flex-wrap items-center gap-3">
                    <h2 className="text-lg font-bold text-[#102a43]">{detail.bankName} <span className="font-mono text-sm text-slate-500">{detail.accountNumberMasked}</span></h2>
                    <span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${reconciliationStatusBadgeClass(detail.status)}`}>{reconciliationStatusLabel(detail.status)}</span>
                  </div>
                  <p className="mt-1 text-sm text-slate-500">
                    Periode {tanggal(detail.periodStart)} – {tanggal(detail.periodEnd)} · saldo {rupiah(detail.openingBalance)} → {rupiah(detail.closingBalance)}
                  </p>
                  <p className="text-xs text-slate-400">
                    Dibuat {detail.createdByName ?? "—"} {new Date(detail.createdAt).toLocaleString("id-ID")}
                    {detail.completedAt && ` · Selesai ${detail.completedByName ?? "—"} ${new Date(detail.completedAt).toLocaleString("id-ID")}`}
                  </p>
                </div>
                <div className="flex gap-2">
                  {editable && (
                    <button disabled={busy} onClick={() => setShowEdit(!showEdit)} className="rounded-lg border border-slate-300 px-3 py-1.5 text-sm font-semibold text-slate-700">{showEdit ? "Tutup form" : "Ubah periode & saldo"}</button>
                  )}
                  <button disabled={busy} onClick={() => { setSelectedId(null); setDetail(null); setDetailLoading(false); }} className="rounded-lg border border-slate-300 px-3 py-1.5 text-sm font-semibold text-slate-600">Tutup detail</button>
                </div>
              </div>

              {showEdit && editable && (
                <form onSubmit={update} className="mt-4 grid gap-3 rounded-xl border border-slate-200 bg-slate-50 p-4 sm:grid-cols-2 lg:grid-cols-5">
                  <label className="grid gap-1 text-sm">Periode dari<input type="date" name="periodStart" required defaultValue={detail.periodStart} className="rounded-lg border border-slate-300 px-3 py-2" /></label>
                  <label className="grid gap-1 text-sm">Periode sampai<input type="date" name="periodEnd" required defaultValue={detail.periodEnd} className="rounded-lg border border-slate-300 px-3 py-2" /></label>
                  <label className="grid gap-1 text-sm">Saldo awal (Rp)<input name="openingBalance" type="number" required step="0.01" defaultValue={detail.openingBalance} className="rounded-lg border border-slate-300 px-3 py-2" /></label>
                  <label className="grid gap-1 text-sm">Saldo akhir (Rp)<input name="closingBalance" type="number" required step="0.01" defaultValue={detail.closingBalance} className="rounded-lg border border-slate-300 px-3 py-2" /></label>
                  <div className="flex items-end gap-2">
                    <button disabled={busy} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">Simpan</button>
                  </div>
                </form>
              )}

              <div role="tablist" aria-label="Detail rekonsiliasi" className="mt-4 flex flex-wrap gap-1 border-b border-slate-200">
                {tabs.map(item => (
                  <button
                    key={item.id}
                    role="tab"
                    aria-selected={tab === item.id}
                    onClick={() => setTab(item.id)}
                    className={`rounded-t-lg border-b-2 px-4 py-2 text-sm font-semibold ${tab === item.id ? "border-teal-700 bg-teal-50 text-teal-900" : "border-transparent text-slate-500 hover:text-slate-800"}`}
                  >
                    {item.label}
                  </button>
                ))}
              </div>

              {tab === "summary" && summary && (
                <div className="mt-4">
                  {summary.blockers.length > 0 && detail.status !== "Completed" && (
                    <div className="mb-4 rounded-lg border border-amber-200 bg-amber-50 p-4">
                      <p className="text-sm font-semibold text-amber-900">Belum dapat diselesaikan:</p>
                      <ul className="mt-1 list-inside list-disc text-sm text-amber-800">
                        {summary.blockers.map(blocker => <li key={blocker}>{blocker}</li>)}
                      </ul>
                    </div>
                  )}
                  <dl className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
                    <div className="rounded-xl border border-slate-200 p-4">
                      <h3 className="text-sm font-semibold text-slate-700">Mutasi rekening (statement)</h3>
                      <dd className="mt-2 space-y-1 text-sm text-slate-600">
                        <p>Saldo awal: <span className="font-semibold text-slate-900">{rupiah(summary.statementOpeningBalance)}</span></p>
                        <p>Saldo akhir: <span className="font-semibold text-slate-900">{rupiah(summary.statementClosingBalance)}</span></p>
                        <p>Mutasi: <span className="font-semibold text-slate-900">{rupiah(summary.statementMovement)}</span></p>
                        <p>Konsisten: <span className={summary.statementConsistent ? "font-semibold text-emerald-700" : "font-semibold text-rose-700"}>{summary.statementConsistent ? "Ya" : "Tidak (saldo awal + mutasi ≠ saldo akhir)"}</span></p>
                      </dd>
                    </div>
                    <div className="rounded-xl border border-slate-200 p-4">
                      <h3 className="text-sm font-semibold text-slate-700">Modul Cash & Bank</h3>
                      <dd className="mt-2 space-y-1 text-sm text-slate-600">
                        <p>Saldo buku internal: <span className="font-semibold text-slate-900">{rupiah(summary.internalLedgerBalance)}</span></p>
                        <p>Mutasi modul: <span className="font-semibold text-slate-900">{rupiah(summary.internalModuleMovement)}</span></p>
                        <p>Match: <span className="font-semibold text-slate-900">{summary.matchedCount} baris · {rupiah(summary.matchedNet)}</span></p>
                        <p>Belum cocok: <span className="text-slate-700">{summary.unmatchedStatementCount} statement ({rupiah(summary.unmatchedStatementNet)}) · {summary.unmatchedInternalCount} internal ({rupiah(summary.unmatchedInternalNet)})</span></p>
                      </dd>
                    </div>
                    <div className="rounded-xl border border-slate-200 p-4">
                      <h3 className="text-sm font-semibold text-slate-700">Selisih & jurnal</h3>
                      <dd className="mt-2 space-y-1 text-sm text-slate-600">
                        <p>Mutasi jurnal GL: <span className="font-semibold text-slate-900">{rupiah(summary.glMovement)}</span></p>
                        <p>Variance GL: <span className={summary.ledgerVariance === 0 ? "font-semibold text-slate-900" : "font-semibold text-rose-700"}>{rupiah(summary.ledgerVariance)}</span></p>
                        <p>Selisih rekonsiliasi: <span className={summary.difference === 0 ? "font-semibold text-emerald-700" : "font-semibold text-rose-700"}>{rupiah(summary.difference)}</span></p>
                      </dd>
                    </div>
                  </dl>
                  <div className="mt-4 flex items-center gap-3">
                    {editable && (
                      <button
                        disabled={busy || !summary.canComplete}
                        onClick={() => void complete(detail.id)}
                        title={summary.canComplete ? undefined : "Lihat daftar kendala di atas."}
                        className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50"
                      >
                        Selesaikan rekonsiliasi
                      </button>
                    )}
                    {detail.status === "Completed" && <p className="text-sm text-emerald-800">Rekonsiliasi sudah Completed dan bersifat final.</p>}
                    {!canWrite && <p className="text-sm text-slate-500">Peran Anda hanya dapat melihat rekonsiliasi ini.</p>}
                  </div>
                </div>
              )}

              {tab === "lines" && (
                <div className="mt-4">
                  {editable && (
                    <div className="mb-3 flex items-center justify-between">
                      <p className="text-sm text-slate-500">Catat mutasi rekening dari koran/mutasi bank.</p>
                      <button disabled={busy} onClick={() => setShowLineForm(!showLineForm)} className="rounded-lg border border-slate-300 px-3 py-1.5 text-sm font-semibold text-slate-700">
                        {showLineForm ? "Tutup form" : "Tambah baris statement"}
                      </button>
                    </div>
                  )}

                  {showLineForm && editable && (
                    <form onSubmit={addLine} className="mb-4 grid gap-3 rounded-xl border border-slate-200 bg-slate-50 p-4 sm:grid-cols-2 lg:grid-cols-3">
                      <label className="grid gap-1 text-sm">Tanggal<input type="date" name="transactionDate" required defaultValue={todayIso()} className="rounded-lg border border-slate-300 px-3 py-2" /></label>
                      <label className="grid gap-1 text-sm sm:col-span-2">Keterangan<input name="description" required maxLength={500} placeholder="Contoh: Biaya administrasi bank" className="rounded-lg border border-slate-300 px-3 py-2" /></label>
                      <label className="grid gap-1 text-sm">Referensi<input name="referenceNumber" maxLength={100} placeholder="Opsional" className="rounded-lg border border-slate-300 px-3 py-2" /></label>
                      <label className="grid gap-1 text-sm">Debet (penarikan, Rp)<input name="debit" type="number" min="0" step="0.01" defaultValue={0} className="rounded-lg border border-slate-300 px-3 py-2" /></label>
                      <label className="grid gap-1 text-sm">Kredit (setoran, Rp)<input name="credit" type="number" min="0" step="0.01" defaultValue={0} className="rounded-lg border border-slate-300 px-3 py-2" /></label>
                      <label className="grid gap-1 text-sm">Ref eksternal<input name="externalReference" maxLength={100} placeholder="Opsional" className="rounded-lg border border-slate-300 px-3 py-2" /></label>
                      <div className="flex items-end gap-2 sm:col-span-2 lg:col-span-3">
                        <button disabled={busy} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">Tambah baris</button>
                        <span className="text-xs text-slate-500">Isi tepat satu sisi: Debet (penarikan) ATAU Kredit (setoran).</span>
                      </div>
                    </form>
                  )}

                  <div className="overflow-x-auto">
                    <table className="w-full min-w-[980px] text-left text-sm">
                      <thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                        <tr>
                          <th className="px-4 py-3">Tanggal</th>
                          <th className="px-4 py-3">Keterangan</th>
                          <th className="px-4 py-3">Referensi</th>
                          <th className="px-4 py-3 text-right">Debet</th>
                          <th className="px-4 py-3 text-right">Kredit</th>
                          <th className="px-4 py-3">Match</th>
                          <th className="px-4 py-3">Tindakan</th>
                        </tr>
                      </thead>
                      <tbody className="divide-y divide-slate-100">
                        {detail.lines.map(line => {
                          const candidates = line.matchStatus === "Unmatched"
                            ? detail.unmatchedTransactions.filter(tx => isExactMatch(line, tx))
                            : [];
                          const chosen = matchChoice[line.id] ?? "";
                          return (
                            <tr key={line.id}>
                              <td className="px-4 py-3 text-slate-600">{tanggal(line.transactionDate)}</td>
                              <td className="px-4 py-3 text-slate-700">{line.description}</td>
                              <td className="px-4 py-3 text-slate-600">{line.referenceNumber ?? "—"}{line.externalReference && <span className="block text-xs text-slate-400">Ext: {line.externalReference}</span>}</td>
                              <td className="px-4 py-3 text-right text-slate-700">{line.debit > 0 ? rupiah(line.debit) : "—"}</td>
                              <td className="px-4 py-3 text-right text-slate-700">{line.credit > 0 ? rupiah(line.credit) : "—"}</td>
                              <td className="px-4 py-3">
                                {line.matchStatus === "Matched" ? (
                                  <>
                                    <span className="rounded-full bg-emerald-50 px-2.5 py-1 text-xs font-semibold text-emerald-800">Cocok</span>
                                    <p className="mt-1 font-mono text-xs font-semibold text-teal-800">{line.matchedTransactionNumber}</p>
                                    <p className="text-xs text-slate-500">{line.matchedTransactionDate && tanggal(line.matchedTransactionDate)} · {line.matchedByName ?? "—"}{line.matchedAt && ` · ${new Date(line.matchedAt).toLocaleString("id-ID")}`}</p>
                                  </>
                                ) : (
                                  <span className="rounded-full bg-slate-100 px-2.5 py-1 text-xs font-semibold text-slate-600">Belum cocok</span>
                                )}
                              </td>
                              <td className="px-4 py-3">
                                {line.matchStatus === "Matched" ? (
                                  editable && <button disabled={busy} onClick={() => void unmatchLine(line)} className="font-semibold text-amber-700 disabled:opacity-50">Batalkan match</button>
                                ) : editable ? (
                                  <div className="flex flex-wrap items-center gap-2">
                                    <select
                                      aria-label={`Kandidat transaksi untuk baris ${line.description}`}
                                      value={chosen}
                                      disabled={candidates.length === 0}
                                      onChange={event => setMatchChoice(prev => ({ ...prev, [line.id]: event.target.value }))}
                                      className="rounded-lg border border-slate-300 px-2 py-1.5 text-xs"
                                    >
                                      <option value="">{candidates.length === 0 ? "Tidak ada kandidat cocok" : "— pilih transaksi —"}</option>
                                      {candidates.map(tx => (
                                        <option key={tx.id} value={tx.id}>{tx.transactionNumber} · {tanggal(tx.transactionDate)} · {rupiah(tx.effectOnBank)}</option>
                                      ))}
                                    </select>
                                    <button disabled={busy || !chosen} onClick={() => void matchLine(line, chosen)} className="font-semibold text-teal-800 disabled:opacity-40">Cocokkan</button>
                                    <button disabled={busy} onClick={() => void removeLine(line)} className="font-semibold text-rose-700 disabled:opacity-50">Hapus</button>
                                  </div>
                                ) : (
                                  <span className="text-xs text-slate-400">—</span>
                                )}
                              </td>
                            </tr>
                          );
                        })}
                        {detail.lines.length === 0 && (
                          <tr><td colSpan={7} className="px-4 py-10 text-center text-slate-500">Belum ada baris statement. {editable ? "Catat mutasi rekening bank terlebih dahulu." : ""}</td></tr>
                        )}
                      </tbody>
                    </table>
                  </div>
                  <p className="mt-3 text-xs text-slate-500">Cocok = nominal dan arah transaksi internal persis sama dengan baris statement (satu lawan satu).</p>
                </div>
              )}

              {tab === "internal" && (
                <div className="mt-4">
                  <p className="text-sm text-slate-500">Transaksi bank berstatus Posted pada periode ini yang belum cocok dengan baris statement mana pun. Pilih baris pada tab <span className="font-semibold">Baris statement</span> lalu tekan Cocokkan.</p>
                  <div className="mt-3 overflow-x-auto">
                    <table className="w-full min-w-[860px] text-left text-sm">
                      <thead className="bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                        <tr>
                          <th className="px-4 py-3">Nomor</th>
                          <th className="px-4 py-3">Tanggal</th>
                          <th className="px-4 py-3">Jenis</th>
                          <th className="px-4 py-3">Keterangan</th>
                          <th className="px-4 py-3 text-right">Efek di bank</th>
                        </tr>
                      </thead>
                      <tbody className="divide-y divide-slate-100">
                        {detail.unmatchedTransactions.map(tx => (
                          <tr key={tx.id}>
                            <td className="px-4 py-3 font-mono text-xs font-semibold text-slate-700">{tx.transactionNumber}</td>
                            <td className="px-4 py-3 text-slate-600">{tanggal(tx.transactionDate)}</td>
                            <td className="px-4 py-3 text-slate-700">{bankTypeLabel(tx.type, tx.transferType)}</td>
                            <td className="px-4 py-3 text-slate-700">{tx.description}</td>
                            <td className={`px-4 py-3 text-right font-semibold ${tx.effectOnBank < 0 ? "text-rose-700" : "text-slate-900"}`}>{rupiah(tx.effectOnBank)}</td>
                          </tr>
                        ))}
                        {detail.unmatchedTransactions.length === 0 && (
                          <tr><td colSpan={5} className="px-4 py-10 text-center text-slate-500">Semua transaksi internal sudah cocok (atau tidak ada transaksi pada periode ini).</td></tr>
                        )}
                      </tbody>
                    </table>
                  </div>
                </div>
              )}
            </>
          )}
        </div>
      )}
    </section>
  );
}
