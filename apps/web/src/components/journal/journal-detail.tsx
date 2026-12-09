"use client";

import { useCallback, useEffect, useState, type ReactNode } from "react";
import Link from "next/link";
import { useParams, useRouter } from "next/navigation";
import { authApi, journalApi, type SessionUser } from "@/lib/api/auth";
import { ProtectedShell } from "@/components/auth/protected-shell";
import {
  type JournalAuditRow, type JournalDetail as JournalDetailDto, type Paged,
  rupiah, statusBadgeClass, statusLabel, tanggal,
} from "./journal-types";

/** Halaman detail jurnal: membungkus panel dengan ProtectedShell setelah sesi siap. */
export function JournalDetailPageClient() {
  const params = useParams<{ id: string }>();
  const [user, setUser] = useState<SessionUser | null>(null);

  useEffect(() => {
    let active = true;
    void authApi.me().then(value => { if (active) setUser(value); }).catch(() => { if (active) setUser(null); });
    return () => { active = false; };
  }, []);

  return (
    <ProtectedShell>
      {user ? <JournalDetailPanel user={user} journalId={params.id} /> : <p className="text-slate-600">Memuat jurnal…</p>}
    </ProtectedShell>
  );
}

function JournalDetailPanel({ user, journalId }: { user: SessionUser; journalId: string }) {
  const router = useRouter();
  const canWrite = user.roles.includes("Administrator") || user.roles.includes("Accountant");
  const isAdmin = user.roles.includes("Administrator");

  const [journal, setJournal] = useState<JournalDetailDto | null>(null);
  const [audit, setAudit] = useState<JournalAuditRow[] | null>(null);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [showReverse, setShowReverse] = useState(false);
  const [reverseDate, setReverseDate] = useState(() => {
    const now = new Date();
    const pad = (value: number) => String(value).padStart(2, "0");
    return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
  });

  const load = useCallback(async () => {
    try {
      setError("");
      setJournal(await journalApi<JournalDetailDto>(`journals/${journalId}`));
    } catch (e) {
      setError(e instanceof Error ? e.message : "Jurnal gagal dimuat.");
    } finally {
      setLoading(false);
    }
  }, [journalId]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  // Riwayat audit hanya untuk Administrator (endpoint pun dibatasi Administrator).
  useEffect(() => {
    if (!isAdmin) return;
    let active = true;
    void journalApi<Paged<JournalAuditRow>>(`journals/${journalId}/audit-history?page=1&pageSize=50`)
      .then(value => { if (active) setAudit(value.items); })
      .catch(() => { /* riwayat audit bersifat pelengkap */ });
    return () => { active = false; };
  }, [isAdmin, journalId, journal?.status]);

  async function run(action: () => Promise<unknown>, successMessage: string) {
    setBusy(true);
    setError("");
    setNotice("");
    try {
      await action();
      setNotice(successMessage);
      await load();
    } catch (e) {
      setError(e instanceof Error ? e.message : "Aksi gagal dijalankan.");
    } finally {
      setBusy(false);
      setShowReverse(false);
    }
  }

  function post() {
    if (!journal) return;
    if (!window.confirm(`Posting jurnal ${journal.journalNumber}? Jurnal yang sudah Posted tidak dapat diubah.`)) return;
    void run(() => journalApi(`journals/${journal.id}/post`, { method: "POST" }), "Jurnal berhasil diposting.");
  }

  function remove() {
    if (!journal) return;
    if (!window.confirm(`Hapus permanen jurnal ${journal.journalNumber}? Tindakan ini tidak dapat dibatalkan.`)) return;
    void (async () => {
      setBusy(true);
      setError("");
      try {
        await journalApi(`journals/${journal.id}`, { method: "DELETE" });
        router.push("/accounting/general-journal");
      } catch (e) {
        setError(e instanceof Error ? e.message : "Jurnal gagal dihapus.");
        setBusy(false);
      }
    })();
  }

  function reverse() {
    if (!journal) return;
    if (!window.confirm(`Balik jurnal ${journal.journalNumber} pada tanggal ${reverseDate}? Jurnal pembalik dibuat otomatis berstatus Posted.`)) return;
    void run(() => journalApi(`journals/${journal.id}/reverse`, { method: "POST", body: { journalDate: reverseDate } }), "Jurnal berhasil dibalik.");
  }

  if (loading && !journal) {
    return <p className="rounded-2xl border bg-white p-8 text-center text-slate-500">Memuat jurnal…</p>;
  }

  if (!journal) {
    return (
      <section className="rounded-2xl border border-slate-200 bg-white p-8 text-center" role="alert">
        <h1 className="text-xl font-bold text-[#102a43]">Jurnal tidak ditemukan</h1>
        <p className="mt-2 text-sm text-slate-600">{error || "Jurnal tidak ditemukan."}</p>
        <Link href="/accounting/general-journal" className="mt-5 inline-block font-semibold text-teal-800">
          Kembali ke daftar jurnal
        </Link>
      </section>
    );
  }

  const balanced = journal.totalDebit === journal.totalCredit && journal.totalDebit > 0;
  const lineCount = journal.lines.length;

  return (
    <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
      <header className="flex flex-wrap items-start justify-between gap-3 border-b p-5">
        <div>
          <div className="flex flex-wrap items-center gap-3">
            <h1 className="font-mono text-xl font-bold text-[#102a43]">{journal.journalNumber}</h1>
            <span data-testid="journal-status" className={`rounded-full px-2.5 py-1 text-xs font-semibold ${statusBadgeClass(journal.status)}`}>
              {statusLabel(journal.status)}
            </span>
          </div>
          <p className="mt-1 text-sm text-slate-500">{tanggal(journal.journalDate)} · {journal.fiscalPeriod.name}</p>
        </div>
        <div className="flex flex-wrap gap-2">
          <Link href="/accounting/general-journal" className="rounded-lg border px-4 py-2 text-sm font-semibold text-slate-700">
            Daftar
          </Link>
          {canWrite && journal.status === "Draft" && (
            <>
              <Link href={`/accounting/general-journal/${journal.id}/edit`} className="rounded-lg border px-4 py-2 text-sm font-semibold text-slate-700">
                Ubah
              </Link>
              <button disabled={busy} onClick={post} className="rounded-lg bg-teal-800 px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">
                Posting
              </button>
              <button disabled={busy} onClick={remove} className="rounded-lg border border-rose-300 px-4 py-2 text-sm font-semibold text-rose-700 disabled:opacity-50">
                Hapus
              </button>
            </>
          )}
          {canWrite && journal.status === "Posted" && (
            <button disabled={busy} onClick={() => setShowReverse(value => !value)} className="rounded-lg bg-[#102a43] px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">
              Balik jurnal
            </button>
          )}
        </div>
      </header>

      {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}
      {notice && <p role="status" className="m-5 rounded-lg bg-emerald-50 p-3 text-sm text-emerald-800">{notice}</p>}

      {showReverse && canWrite && journal.status === "Posted" && (
        <div className="flex flex-wrap items-end gap-3 border-b bg-slate-50 p-5">
          <label className="grid gap-1 text-sm">
            Tanggal reversal
            <input type="date" value={reverseDate} onChange={e => setReverseDate(e.target.value)} className="rounded-lg border px-3 py-2" />
          </label>
          <button disabled={busy} onClick={reverse} className="rounded-lg bg-[#102a43] px-4 py-2 text-sm font-semibold text-white disabled:opacity-50">
            Konfirmasi reversal
          </button>
          <p className="text-xs text-slate-500">Tanggal harus berada dalam periode fiskal Open.</p>
        </div>
      )}

      <div className="grid gap-4 border-b p-5 sm:grid-cols-2 lg:grid-cols-3">
        <Info label="Deskripsi" value={journal.description} />
        <Info label="Nomor referensi" value={journal.referenceNumber ?? "—"} />
        <Info label="Periode fiskal" value={`${journal.fiscalPeriod.name} (${journal.fiscalPeriod.status === "Open" ? "Terbuka" : "Ditutup"})`} />
        <Info label="Dibuat oleh" value={`${journal.createdByName ?? "—"} · ${new Date(journal.createdAt).toLocaleString("id-ID")}`} />
        <Info label="Diposting oleh" value={journal.postedAt ? `${journal.postedByName ?? "—"} · ${new Date(journal.postedAt).toLocaleString("id-ID")}` : "Belum diposting"} />
        <Info
          label="Reversal"
          value={
            journal.reversalOf ? (
              <Link href={`/accounting/general-journal/${journal.reversalOf.id}`} className="font-semibold text-teal-800 hover:underline">
                Reversal dari {journal.reversalOf.journalNumber}
              </Link>
            ) : journal.reversedByJournal ? (
              <Link href={`/accounting/general-journal/${journal.reversedByJournal.id}`} className="font-semibold text-teal-800 hover:underline">
                Dibalik oleh {journal.reversedByJournal.journalNumber}
              </Link>
            ) : (
              "—"
            )
          }
        />
      </div>

      <div className="p-5">
        <h2 className="font-semibold">Baris jurnal <span className="text-sm font-normal text-slate-500">({lineCount} baris)</span></h2>
        <div className="mt-3 overflow-x-auto rounded-xl border">
          <table className="w-full min-w-[640px] text-left text-sm">
            <thead className="bg-slate-50 text-xs text-slate-500">
              <tr>
                <th className="p-3">No.</th>
                <th className="p-3">Akun</th>
                <th className="p-3">Deskripsi</th>
                <th className="p-3 text-right">Debit</th>
                <th className="p-3 text-right">Kredit</th>
              </tr>
            </thead>
            <tbody className="divide-y">
              {journal.lines.map(line => (
                <tr key={line.lineNumber}>
                  <td className="p-3 text-slate-400">{line.lineNumber}</td>
                  <td className="p-3">
                    <span className="font-mono text-xs text-slate-500">{line.accountCode}</span>
                    <p className="font-medium">{line.accountName}</p>
                  </td>
                  <td className="p-3 text-slate-600">{line.description ?? "—"}</td>
                  <td className="p-3 text-right font-mono text-xs">{line.debit ? rupiah(line.debit) : "—"}</td>
                  <td className="p-3 text-right font-mono text-xs">{line.credit ? rupiah(line.credit) : "—"}</td>
                </tr>
              ))}
              {journal.lines.length === 0 && (
                <tr>
                  <td colSpan={5} className="p-8 text-center text-slate-500">Jurnal tidak memiliki baris.</td>
                </tr>
              )}
            </tbody>
            <tfoot className="bg-slate-50">
              <tr>
                <td colSpan={3} className="p-3 font-semibold">Total</td>
                <td className="p-3 text-right font-mono text-xs font-semibold">{rupiah(journal.totalDebit)}</td>
                <td className="p-3 text-right font-mono text-xs font-semibold">{rupiah(journal.totalCredit)}</td>
              </tr>
            </tfoot>
          </table>
        </div>
        <div
          role="status"
          aria-label="Indikator keseimbangan jurnal"
          className={`mt-3 rounded-lg px-4 py-3 text-sm font-semibold ${balanced ? "bg-emerald-50 text-emerald-800" : "bg-amber-50 text-amber-800"}`}
        >
          {balanced
            ? "Jurnal seimbang — total debit sama dengan total kredit."
            : journal.status === "Draft"
              ? `Jurnal belum seimbang — selisih ${rupiah(Math.abs(journal.totalDebit - journal.totalCredit))}. Posting akan ditolak sampai seimbang.`
              : "Jurnal tidak seimbang."}
        </div>
      </div>

      {isAdmin && (
        <div className="border-t p-5">
          <h2 className="font-semibold">Riwayat audit</h2>
          <p className="mt-1 text-xs text-slate-500">Hanya Administrator yang dapat melihat riwayat audit.</p>
          <div className="mt-3 overflow-x-auto rounded-xl border">
            <table className="w-full min-w-[640px] text-left text-sm">
              <thead className="bg-slate-50 text-xs text-slate-500">
                <tr>
                  <th className="p-3">Waktu</th>
                  <th className="p-3">Aksi</th>
                  <th className="p-3">Pengguna</th>
                  <th className="p-3">Keterangan</th>
                </tr>
              </thead>
              <tbody className="divide-y">
                {audit?.map(row => (
                  <tr key={row.id}>
                    <td className="whitespace-nowrap p-3 text-xs text-slate-500">{new Date(row.createdAt).toLocaleString("id-ID")}</td>
                    <td className="p-3"><span className="rounded-full bg-slate-100 px-2.5 py-1 text-xs font-semibold text-slate-700">{row.action}</span></td>
                    <td className="p-3 text-xs">{row.userName ?? "Sistem"}</td>
                    <td className="p-3 text-slate-600">{row.description}</td>
                  </tr>
                ))}
                {audit?.length === 0 && (
                  <tr>
                    <td colSpan={4} className="p-6 text-center text-slate-500">Belum ada riwayat audit.</td>
                  </tr>
                )}
                {audit === null && (
                  <tr>
                    <td colSpan={4} className="p-6 text-center text-slate-500">Memuat riwayat audit…</td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
        </div>
      )}
    </section>
  );
}

function Info({ label, value }: { label: string; value: ReactNode }) {
  return (
    <div>
      <p className="text-xs font-medium uppercase tracking-wide text-slate-400">{label}</p>
      <p className="mt-1 text-sm text-slate-700">{value}</p>
    </div>
  );
}
