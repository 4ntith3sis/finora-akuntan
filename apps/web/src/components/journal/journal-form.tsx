"use client";

import { useEffect, useState, type FormEvent } from "react";
import { useParams, useRouter } from "next/navigation";
import Link from "next/link";
import { authApi, journalApi, type SessionUser } from "@/lib/api/auth";
import { ProtectedShell } from "@/components/auth/protected-shell";
import { type AccountOption, type JournalDetail, type JournalPeriod, type Paged, rupiah } from "./journal-types";

type LineDraft = { accountId: string; description: string; debit: string; credit: string };

const emptyLine = (): LineDraft => ({ accountId: "", description: "", debit: "", credit: "" });
const amount = (value: string): number => {
  const parsed = Number(value);
  return Number.isFinite(parsed) && parsed > 0 ? parsed : 0;
};

/** Halaman ubah jurnal: membungkus form dengan ProtectedShell setelah sesi siap. */
export function JournalFormPageClient() {
  const params = useParams<{ id: string }>();
  const [user, setUser] = useState<SessionUser | null>(null);

  useEffect(() => {
    let active = true;
    void authApi.me().then(value => { if (active) setUser(value); }).catch(() => { if (active) setUser(null); });
    return () => { active = false; };
  }, []);

  return (
    <ProtectedShell>
      {user ? <JournalForm user={user} journalId={params.id} /> : <p className="text-slate-600">Memuat formulir jurnal…</p>}
    </ProtectedShell>
  );
}

export function JournalForm({ user, journalId }: { user: SessionUser; journalId?: string }) {
  const router = useRouter();
  const isEdit = Boolean(journalId);
  const canWrite = user.roles.includes("Administrator") || user.roles.includes("Accountant");

  const [periods, setPeriods] = useState<JournalPeriod[]>([]);
  const [accounts, setAccounts] = useState<AccountOption[]>([]);
  const [loading, setLoading] = useState(isEdit);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [nextNumber, setNextNumber] = useState("");

  const [journalDate, setJournalDate] = useState(() => {
    const now = new Date();
    const pad = (value: number) => String(value).padStart(2, "0");
    return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
  });
  const [fiscalPeriodId, setFiscalPeriodId] = useState("");
  const [description, setDescription] = useState("");
  const [referenceNumber, setReferenceNumber] = useState("");
  const [lines, setLines] = useState<LineDraft[]>([emptyLine(), emptyLine()]);

  // Data pendukung: periode + akun non-header.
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
      } catch (e) {
        if (active) setError(e instanceof Error ? e.message : "Gagal memuat data pendukung.");
      }
    })();
    return () => { active = false; };
  }, []);

  // Mode buat: tampilkan nomor jurnal berikutnya (pratinjau tanpa alokasi).
  useEffect(() => {
    if (isEdit) return;
    let active = true;
    void journalApi<{ journalNumber: string }>("journals/next-number")
      .then(value => { if (active) setNextNumber(value.journalNumber); })
      .catch(() => { /* pratinjau bersifat opsional */ });
    return () => { active = false; };
  }, [isEdit]);

  // Mode ubah: muat jurnal yang ada.
  useEffect(() => {
    if (!journalId) return;
    let active = true;
    void (async () => {
      try {
        const journal = await journalApi<JournalDetail>(`journals/${journalId}`);
        if (!active) return;
        setJournalDate(journal.journalDate);
        setFiscalPeriodId(journal.fiscalPeriod.id);
        setDescription(journal.description);
        setReferenceNumber(journal.referenceNumber ?? "");
        setLines(journal.lines.map(line => ({
          accountId: line.accountId,
          description: line.description ?? "",
          debit: line.debit ? String(line.debit) : "",
          credit: line.credit ? String(line.credit) : "",
        })));
      } catch (e) {
        if (active) setError(e instanceof Error ? e.message : "Jurnal gagal dimuat.");
      } finally {
        if (active) setLoading(false);
      }
    })();
    return () => { active = false; };
  }, [journalId]);

  // Jika tanggal tidak berada di periode terpilih, pilih periode penampung paling spesifik yang Open.
  useEffect(() => {
    const timer = window.setTimeout(() => {
      if (!periods.length || !journalDate) return;
      const current = periods.find(p => p.id === fiscalPeriodId);
      if (current && journalDate >= current.startDate && journalDate <= current.endDate) return;
      const span = (p: JournalPeriod) => new Date(p.endDate).getTime() - new Date(p.startDate).getTime();
      const covering = periods
        .filter(p => journalDate >= p.startDate && journalDate <= p.endDate)
        .sort((a, b) => span(a) - span(b));
      const pick = covering.find(p => p.status === "Open") ?? covering[0];
      if (pick) setFiscalPeriodId(pick.id);
    }, 0);
    return () => window.clearTimeout(timer);
  }, [journalDate, fiscalPeriodId, periods]);

  const totalDebit = lines.reduce((sum, line) => sum + amount(line.debit), 0);
  const totalCredit = lines.reduce((sum, line) => sum + amount(line.credit), 0);
  const balanced = totalDebit > 0 && totalDebit === totalCredit;
  const difference = Math.abs(totalDebit - totalCredit);

  function updateLine(index: number, patch: Partial<LineDraft>) {
    setLines(current => current.map((line, i) => (i === index ? { ...line, ...patch } : line)));
  }

  function onDebit(index: number, value: string) {
    // Satu baris hanya boleh mengisi satu sisi (aturan backend): mengisi debit mengosongkan kredit.
    updateLine(index, value ? { debit: value, credit: "" } : { debit: "" });
  }

  function onCredit(index: number, value: string) {
    updateLine(index, value ? { credit: value, debit: "" } : { credit: "" });
  }

  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setError("");
    if (!description.trim()) { setError("Deskripsi jurnal wajib diisi."); return; }
    if (!fiscalPeriodId) { setError("Pilih periode fiskal terlebih dahulu."); return; }
    if (lines.length === 0) { setError("Jurnal minimal memiliki satu baris."); return; }
    for (let i = 0; i < lines.length; i++) {
      const line = lines[i];
      if (!line.accountId) { setError(`Baris ${i + 1}: pilih akun.`); return; }
      if (amount(line.debit) === 0 && amount(line.credit) === 0) {
        setError(`Baris ${i + 1}: isi nilai debit atau kredit.`);
        return;
      }
    }
    setBusy(true);
    try {
      const body = {
        journalDate,
        description: description.trim(),
        referenceNumber: referenceNumber.trim() || null,
        fiscalPeriodId,
        lines: lines.map(line => ({
          accountId: line.accountId,
          description: line.description.trim() || null,
          debit: amount(line.debit),
          credit: amount(line.credit),
        })),
      };
      const saved = await journalApi<JournalDetail>(journalId ? `journals/${journalId}` : "journals", {
        method: journalId ? "PUT" : "POST",
        body,
      });
      router.push(`/accounting/general-journal/${saved.id}`);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Jurnal gagal disimpan.");
      setBusy(false);
    }
  }

  if (!canWrite) {
    return (
      <section role="alert" className="rounded-2xl border border-slate-200 bg-white p-8 text-center">
        <h1 className="text-xl font-bold text-[#102a43]">Akses ditolak</h1>
        <p className="mt-2 text-sm text-slate-600">Hanya Administrator dan Akuntan yang dapat membuat atau mengubah jurnal.</p>
        <Link href="/accounting/general-journal" className="mt-5 inline-block font-semibold text-teal-800">
          Kembali ke daftar jurnal
        </Link>
      </section>
    );
  }

  if (loading) return <p className="rounded-2xl border bg-white p-8 text-center text-slate-500">Memuat formulir jurnal…</p>;

  const inputClass = "rounded-lg border px-3 py-2 text-sm";

  return (
    <section className="rounded-2xl border border-slate-200 bg-white shadow-sm">
      <header className="flex flex-wrap items-center justify-between gap-3 border-b p-5">
        <div>
          <h1 className="text-xl font-bold text-[#102a43]">{isEdit ? "Ubah jurnal" : "Buat jurnal"}</h1>
          <p className="mt-1 text-sm text-slate-500">
            {isEdit ? "Nomor jurnal tetap dipertahankan saat ubah Draft." : "Jurnal disimpan sebagai Draft terlebih dahulu."}
          </p>
        </div>
        <Link href="/accounting/general-journal" className="rounded-lg border px-4 py-2 text-sm font-semibold text-slate-700">
          Kembali ke daftar
        </Link>
      </header>

      {error && <p role="alert" className="m-5 rounded-lg bg-rose-50 p-3 text-sm text-rose-800">{error}</p>}

      <form onSubmit={save} className="border-b p-5">
        <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
          <label className="grid gap-1 text-sm">
            Tanggal jurnal
            <input type="date" required value={journalDate} onChange={e => setJournalDate(e.target.value)} className={inputClass} />
          </label>
          <label className="grid gap-1 text-sm">
            Periode fiskal
            <select required value={fiscalPeriodId} onChange={e => setFiscalPeriodId(e.target.value)} className={inputClass}>
              <option value="">Pilih periode…</option>
              {periods.map(p => (
                <option key={p.id} value={p.id}>
                  {p.name}{p.status === "Closed" ? " (Ditutup)" : ""}
                </option>
              ))}
            </select>
          </label>
          <label className="grid gap-1 text-sm">
            Nomor referensi
            <input value={referenceNumber} onChange={e => setReferenceNumber(e.target.value)} maxLength={100} placeholder="Opsional" className={inputClass} />
          </label>
          <div className="grid gap-1 text-sm">
            <span className="text-slate-600">Nomor jurnal</span>
            <p className="rounded-lg border border-dashed px-3 py-2 font-mono text-sm text-slate-500">
              {isEdit ? "Dipertahankan" : nextNumber || "—"}
            </p>
          </div>
          <label className="grid gap-1 text-sm sm:col-span-2 lg:col-span-4">
            Deskripsi
            <input required maxLength={500} value={description} onChange={e => setDescription(e.target.value)} placeholder="Keterangan jurnal" className={inputClass} />
          </label>
        </div>

        <div className="mt-5 flex items-center justify-between">
          <h2 className="font-semibold">Baris jurnal</h2>
          <button
            type="button"
            onClick={() => setLines(current => [...current, emptyLine()])}
            className="rounded-lg border px-3 py-1.5 text-sm font-semibold text-slate-700"
          >
            Tambah baris
          </button>
        </div>

        <div className="mt-3 overflow-x-auto rounded-xl border">
          <table className="w-full min-w-[720px] text-left text-sm">
            <thead className="bg-slate-50 text-xs text-slate-500">
              <tr>
                <th className="p-3">Akun</th>
                <th className="p-3">Deskripsi baris</th>
                <th className="p-3 text-right">Debit</th>
                <th className="p-3 text-right">Kredit</th>
                <th className="p-3"><span className="sr-only">Hapus</span></th>
              </tr>
            </thead>
            <tbody className="divide-y">
              {lines.map((line, index) => (
                <tr key={index}>
                  <td className="p-3">
                    <select
                      aria-label={`Akun baris ${index + 1}`}
                      required
                      value={line.accountId}
                      onChange={e => updateLine(index, { accountId: e.target.value })}
                      className={`${inputClass} w-64`}
                    >
                      <option value="">Pilih akun…</option>
                      {accounts.map(account => (
                        <option key={account.id} value={account.id}>
                          {account.accountCode} — {account.accountName}{account.isActive ? "" : " (nonaktif)"}
                        </option>
                      ))}
                    </select>
                  </td>
                  <td className="p-3">
                    <input
                      aria-label={`Deskripsi baris ${index + 1}`}
                      value={line.description}
                      onChange={e => updateLine(index, { description: e.target.value })}
                      maxLength={500}
                      placeholder="Opsional"
                      className={`${inputClass} w-full`}
                    />
                  </td>
                  <td className="p-3 text-right">
                    <input
                      aria-label={`Debit baris ${index + 1}`}
                      type="number"
                      min="0"
                      step="0.01"
                      inputMode="decimal"
                      value={line.debit}
                      onChange={e => onDebit(index, e.target.value)}
                      className={`${inputClass} w-36 text-right`}
                    />
                  </td>
                  <td className="p-3 text-right">
                    <input
                      aria-label={`Kredit baris ${index + 1}`}
                      type="number"
                      min="0"
                      step="0.01"
                      inputMode="decimal"
                      value={line.credit}
                      onChange={e => onCredit(index, e.target.value)}
                      className={`${inputClass} w-36 text-right`}
                    />
                  </td>
                  <td className="p-3 text-right">
                    <button
                      type="button"
                      aria-label={`Hapus baris ${index + 1}`}
                      disabled={lines.length <= 1}
                      onClick={() => setLines(current => current.filter((_, i) => i !== index))}
                      className="rounded-lg border px-2.5 py-1.5 text-xs font-semibold text-slate-600 disabled:opacity-40"
                    >
                      Hapus
                    </button>
                  </td>
                </tr>
              ))}
            </tbody>
            <tfoot className="bg-slate-50 text-sm">
              <tr>
                <td colSpan={2} className="p-3 font-semibold">Total</td>
                <td className="p-3 text-right font-mono">{rupiah(totalDebit)}</td>
                <td className="p-3 text-right font-mono">{rupiah(totalCredit)}</td>
                <td />
              </tr>
            </tfoot>
          </table>
        </div>

        <div
          role="status"
          aria-label="Indikator keseimbangan jurnal"
          className={`mt-3 flex flex-wrap items-center justify-between gap-2 rounded-lg px-4 py-3 text-sm font-semibold ${
            balanced ? "bg-emerald-50 text-emerald-800" : "bg-amber-50 text-amber-800"
          }`}
        >
          <span>
            {balanced
              ? "Jurnal seimbang — total debit sama dengan total kredit."
              : `Jurnal belum seimbang — selisih ${rupiah(difference)}.`}
          </span>
          <span className="font-normal">
            Total debit {rupiah(totalDebit)} · Total kredit {rupiah(totalCredit)}
          </span>
        </div>

        <div className="mt-4 flex flex-wrap gap-2">
          <button disabled={busy} className="rounded-lg bg-teal-800 px-5 py-2.5 font-semibold text-white disabled:opacity-50">
            {busy ? "Menyimpan…" : isEdit ? "Simpan perubahan" : "Simpan sebagai Draft"}
          </button>
          <button
            type="button"
            onClick={() => router.push(isEdit && journalId ? `/accounting/general-journal/${journalId}` : "/accounting/general-journal")}
            className="rounded-lg border px-5 py-2.5 font-semibold text-slate-700"
          >
            Batal
          </button>
        </div>
        <p className="mt-3 text-xs text-slate-500">
          Jurnal disimpan sebagai Draft. Posting memerlukan minimal dua baris dengan total debit dan kredit seimbang.
        </p>
      </form>
    </section>
  );
}
