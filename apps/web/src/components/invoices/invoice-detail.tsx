"use client";

import { useCallback, useEffect, useState } from "react";
import Link from "next/link";
import { useParams } from "next/navigation";
import { authApi, adminApi, type SessionUser } from "@/lib/api/auth";
import { ProtectedShell } from "@/components/auth/protected-shell";
import { rupiah, tanggal } from "@/components/journal/journal-types";
import {
  subledgerStatusBadgeClass,
  subledgerStatusLabel,
} from "@/components/ar-ap/ar-ap-types";
import { InvoiceEditor } from "./invoice-form";
import { InvoiceNav } from "./invoice-nav";
import {
  type InvoiceDetailDto,
  type InvoiceKind,
  type InvoiceRecord,
  invoiceApiPath,
  invoiceLabel,
  invoicePagePath,
  invoiceStatusBadgeClass,
  invoiceStatusLabel,
  normalizeInvoiceDetail,
  partyLabel,
  paymentStatusBadgeClass,
  paymentStatusLabel,
} from "./invoice-types";

const message = (cause: unknown, fallback: string): string =>
  cause instanceof Error ? cause.message : fallback;

/** Halaman detail faktur: Draft dapat diedit inline, Posted dapat di-reverse, dan Cetak memakai browser. */
export function InvoiceDetailPageClient({ kind }: { kind: InvoiceKind }) {
  const params = useParams<{ id: string }>();
  const [user, setUser] = useState<SessionUser | null>(null);

  useEffect(() => {
    let active = true;
    void authApi.me()
      .then(value => { if (active) setUser(value); })
      .catch(() => { if (active) setUser(null); });
    return () => { active = false; };
  }, []);

  return (
    <ProtectedShell>
      {user
        ? <InvoiceDetailPanel kind={kind} user={user} invoiceId={params.id} />
        : <p className="text-slate-600">Memuat {invoiceLabel(kind).toLowerCase()}…</p>}
    </ProtectedShell>
  );
}

function InvoiceDetailPanel({ kind, user, invoiceId }: {
  kind: InvoiceKind;
  user: SessionUser;
  invoiceId: string;
}) {
  const canWrite = user.roles.includes("Administrator") || user.roles.includes("Accountant");
  const [record, setRecord] = useState<InvoiceRecord | null>(null);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [editing, setEditing] = useState(false);
  const [reversalDate, setReversalDate] = useState("");

  const load = useCallback(async () => {
    setLoading(true); setError("");
    try {
      const dto = await adminApi<InvoiceDetailDto>(`${invoiceApiPath(kind)}/${invoiceId}`);
      setRecord(normalizeInvoiceDetail(kind, dto));
    } catch (cause) {
      setError(message(cause, `Detail ${invoiceLabel(kind).toLowerCase()} gagal dimuat.`));
    } finally {
      setLoading(false);
    }
  }, [invoiceId, kind]);

  useEffect(() => {
    const timer = window.setTimeout(() => { void load(); }, 0);
    return () => window.clearTimeout(timer);
  }, [load]);

  async function postInvoice() {
    setBusy(true); setError(""); setNotice("");
    try {
      const dto = await adminApi<InvoiceDetailDto>(`${invoiceApiPath(kind)}/${invoiceId}/post`,
        { method: "POST" });
      setRecord(normalizeInvoiceDetail(kind, dto));
      setNotice("Faktur diposting. Satu subledger dan satu jurnal multi-baris dibuat.");
    } catch (cause) {
      setError(message(cause, "Faktur gagal diposting."));
    } finally {
      setBusy(false);
    }
  }

  async function reverseInvoice() {
    if (!record) return;
    if (!window.confirm(`Reverse ${record.invoiceNumber}? Jurnal pembalik dibuat otomatis dan seluruh alokasi pembayaran harus sudah dilepas.`)) return;
    setBusy(true); setError(""); setNotice("");
    try {
      const dto = await adminApi<InvoiceDetailDto>(`${invoiceApiPath(kind)}/${invoiceId}/reverse`, {
        method: "POST",
        body: { reversalDate: reversalDate || null },
      });
      setRecord(normalizeInvoiceDetail(kind, dto));
      setNotice(`Faktur di-reverse. Jurnal pembalik: ${dto.reversalJournalNumber ?? "-"}.`);
    } catch (cause) {
      setError(message(cause, "Faktur gagal di-reverse."));
    } finally {
      setBusy(false);
    }
  }

  if (loading && !record) {
    return <p className="text-slate-600">Memuat detail {invoiceLabel(kind).toLowerCase()}…</p>;
  }

  if (!record) {
    return (
      <div className="rounded-xl border border-rose-200 bg-rose-50 p-5 text-sm text-rose-800">
        {error || "Faktur tidak ditemukan."}
      </div>
    );
  }

  const subledgerPath = kind === "sales"
    ? `/receivables?customerId=${record.partyId}`
    : `/payables?supplierId=${record.partyId}`;

  return (
    <div>
      <div className="print:hidden">
        <InvoiceNav kind={kind} active="list" />
      </div>

      <div className="mb-5 flex flex-wrap items-start justify-between gap-3">
        <div>
          <div className="flex flex-wrap items-center gap-2">
            <h1 className="text-2xl font-semibold text-slate-900">{record.invoiceNumber}</h1>
            <span className={`inline-flex rounded-full px-2 py-1 text-xs font-medium ${invoiceStatusBadgeClass(record.status)}`}>
              {invoiceStatusLabel(record.status)}
            </span>
            <span className={`inline-flex rounded-full px-2 py-1 text-xs font-medium ${paymentStatusBadgeClass(record.paymentStatus)}`}>
              {paymentStatusLabel(record.paymentStatus)}
            </span>
            {record.isOverdue ? (
              <span className="inline-flex rounded-full bg-rose-50 px-2 py-1 text-xs font-medium text-rose-700">
                Lewat jatuh tempo
              </span>
            ) : null}
          </div>
          <p className="mt-1 text-sm text-slate-600">
            {invoiceLabel(kind)} · {record.partyCode} — {record.partyName}
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-2 print:hidden">
          {record.status === "Draft" && canWrite && !editing ? (
            <button type="button" onClick={() => { setEditing(true); setError(""); setNotice(""); }}
              className="rounded-lg border border-slate-300 px-3 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50">
              Ubah draft
            </button>
          ) : null}
          {record.status === "Draft" && canWrite && !editing ? (
            <button type="button" onClick={() => { void postInvoice(); }} disabled={busy}
              className="rounded-lg bg-emerald-700 px-3 py-2 text-sm font-semibold text-white hover:bg-emerald-600 disabled:opacity-50">
              {busy ? "Memproses…" : "Posting"}
            </button>
          ) : null}
          {record.status === "Posted" && canWrite ? (
            <>
              <label className="text-xs font-medium text-slate-500">
                Tanggal reversal
                <input type="date" value={reversalDate} onChange={event => setReversalDate(event.target.value)}
                  className="ml-1 rounded-lg border border-slate-300 px-2 py-1.5 text-sm text-slate-900" />
              </label>
              <button type="button" onClick={() => { void reverseInvoice(); }} disabled={busy}
                className="rounded-lg border border-rose-300 px-3 py-2 text-sm font-semibold text-rose-700 hover:bg-rose-50 disabled:opacity-50">
                {busy ? "Memproses…" : "Reversal"}
              </button>
            </>
          ) : null}
          <button type="button" onClick={() => window.print()}
            className="rounded-lg border border-slate-300 px-3 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50">
            Cetak
          </button>
          <Link href={invoicePagePath(kind)}
            className="rounded-lg border border-slate-300 px-3 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50">
            Kembali
          </Link>
        </div>
      </div>

      {error ? <div className="mb-4 rounded-lg border border-rose-200 bg-rose-50 p-3 text-sm text-rose-800 print:hidden">{error}</div> : null}
      {notice ? <div className="mb-4 rounded-lg border border-emerald-200 bg-emerald-50 p-3 text-sm text-emerald-800 print:hidden">{notice}</div> : null}

      {editing ? (
        <section className="print:hidden">
          <h2 className="mb-3 text-lg font-semibold text-slate-900">Ubah draft {record.invoiceNumber}</h2>
          <InvoiceEditor kind={kind} user={user} initial={record}
            onSaved={saved => {
              setRecord(saved);
              setEditing(false);
              setNotice("Draft diperbarui. Total otoritatif berasal dari respons backend.");
            }}
            onCancel={() => setEditing(false)} />
        </section>
      ) : (
        <>
          <section className="mb-5 grid gap-4 rounded-xl border border-slate-200 bg-white p-5 shadow-sm md:grid-cols-2 lg:grid-cols-3">
            <Info label={partyLabel(kind)} value={`${record.partyCode} — ${record.partyName}`} />
            <Info label="Tanggal faktur" value={tanggal(record.invoiceDate)} />
            <Info label="Jatuh tempo" value={tanggal(record.dueDate)} />
            <Info label="Keterangan" value={record.description} />
            <Info label="Referensi" value={record.referenceNumber ?? "—"} />
            {kind === "purchase" ? (
              <Info label="Referensi pemasok" value={record.supplierInvoiceReference ?? "—"} />
            ) : null}
            <Info label={kind === "sales" ? "Akun piutang" : "Akun utang"}
              value={`${record.subledgerAccountCode} — ${record.subledgerAccountName}`} />
            <Info label="Dibuat" value={`${record.createdByName ?? "—"} · ${formatDateTime(record.createdAt)}`} />
            {record.postedAt ? (
              <Info label="Diposting" value={`${record.postedByName ?? "—"} · ${formatDateTime(record.postedAt)}`} />
            ) : null}
            {record.reversedAt ? (
              <Info label="Di-reverse" value={`${record.reversedByName ?? "—"} · ${formatDateTime(record.reversedAt)}`} />
            ) : null}
          </section>

          <section className="mb-5 overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
            <div className="border-b border-slate-200 px-5 py-4">
              <h2 className="text-lg font-semibold text-slate-900">Baris faktur</h2>
            </div>
            <div className="overflow-x-auto">
              <table className="w-full min-w-[880px] text-left text-sm">
                <thead className="border-b border-slate-200 bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                  <tr>
                    <th className="px-4 py-3">#</th>
                    <th className="px-4 py-3">Keterangan</th>
                    <th className="px-4 py-3">Akun</th>
                    <th className="px-4 py-3 text-right">Qty</th>
                    <th className="px-4 py-3">Satuan</th>
                    <th className="px-4 py-3 text-right">Harga</th>
                    <th className="px-4 py-3 text-right">Diskon</th>
                    <th className="px-4 py-3 text-right">Jumlah</th>
                  </tr>
                </thead>
                <tbody>
                  {record.lines.map(line => (
                    <tr key={line.lineNumber} className="border-b border-slate-100">
                      <td className="px-4 py-3 text-slate-500">{line.lineNumber}</td>
                      <td className="px-4 py-3 text-slate-800">{line.description}</td>
                      <td className="px-4 py-3 text-slate-600">{line.accountCode} — {line.accountName}</td>
                      <td className="px-4 py-3 text-right text-slate-800">{line.quantity}</td>
                      <td className="px-4 py-3 text-slate-600">{line.unit ?? "—"}</td>
                      <td className="px-4 py-3 text-right text-slate-800">{rupiah(line.unitPrice)}</td>
                      <td className="px-4 py-3 text-right text-slate-800">{rupiah(line.discountAmount)}</td>
                      <td className="px-4 py-3 text-right font-medium text-slate-900">{rupiah(line.lineTotal)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div className="grid gap-2 border-t border-slate-200 px-5 py-4 text-sm sm:grid-cols-[1fr_auto] sm:justify-items-end">
              <span className="text-slate-600">Subtotal</span>
              <span className="font-medium text-slate-900 sm:text-right">{rupiah(record.subtotal)}</span>
              <span className="text-slate-600">Diskon header</span>
              <span className="font-medium text-slate-900 sm:text-right">{rupiah(record.discountAmount)}</span>
              <span className="text-base font-semibold text-slate-900">Total</span>
              <span className="text-lg font-semibold text-slate-900 sm:text-right">{rupiah(record.totalAmount)}</span>
              <span className="text-slate-600">Sisa {kind === "sales" ? "piutang" : "utang"}</span>
              <span className="font-medium text-slate-900 sm:text-right">{rupiah(record.outstandingAmount)}</span>
            </div>
          </section>

          <div className="grid gap-5 lg:grid-cols-2">
            <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
              <h2 className="text-lg font-semibold text-slate-900">
                {kind === "sales" ? "Piutang" : "Utang"} terkait
              </h2>
              {record.subledgerId ? (
                <div className="mt-3 space-y-2 text-sm">
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="font-medium text-slate-900">{record.subledgerNumber}</span>
                    {record.subledgerStatus ? (
                      <span className={`inline-flex rounded-full px-2 py-1 text-xs font-medium ${subledgerStatusBadgeClass(record.subledgerStatus)}`}>
                        {subledgerStatusLabel(record.subledgerStatus)}
                      </span>
                    ) : null}
                  </div>
                  <p className="text-slate-600">
                    Sisa {rupiah(record.outstandingAmount)}. Pembayaran memakai mekanisme Phase 6/7;
                    alokasi tidak membuat jurnal atau transaksi kas/bank tambahan.
                  </p>
                  <Link href={subledgerPath} className="inline-flex text-sm font-medium text-slate-800 underline-offset-2 hover:underline">
                    Buka {kind === "sales" ? "piutang" : "utang"} & alokasi pembayaran →
                  </Link>
                </div>
              ) : (
                <p className="mt-3 text-sm text-slate-600">
                  Draft belum memiliki {kind === "sales" ? "piutang" : "utang"}. Subledger dibuat saat posting.
                </p>
              )}
            </section>

            <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
              <h2 className="text-lg font-semibold text-slate-900">Jurnal</h2>
              <div className="mt-3 space-y-2 text-sm">
                {record.journalId ? (
                  <div>
                    <span className="text-slate-600">Jurnal faktur: </span>
                    <Link href={`/accounting/general-journal/${record.journalId}`}
                      className="font-medium text-slate-800 underline-offset-2 hover:underline">
                      {record.journalNumber}
                    </Link>
                  </div>
                ) : <p className="text-slate-600">Draft belum memengaruhi GL.</p>}
                {record.reversalJournalId ? (
                  <div>
                    <span className="text-slate-600">Jurnal pembalik: </span>
                    <Link href={`/accounting/general-journal/${record.reversalJournalId}`}
                      className="font-medium text-slate-800 underline-offset-2 hover:underline">
                      {record.reversalJournalNumber}
                    </Link>
                  </div>
                ) : null}
              </div>
            </section>
          </div>

          <section className="mt-5 overflow-hidden rounded-xl border border-slate-200 bg-white shadow-sm">
            <div className="border-b border-slate-200 px-5 py-4">
              <h2 className="text-lg font-semibold text-slate-900">Riwayat pembayaran</h2>
              <p className="mt-1 text-sm text-slate-600">
                Alokasi pembayaran yang tertaut ke {kind === "sales" ? "piutang" : "utang"} faktur ini.
              </p>
            </div>
            <div className="overflow-x-auto">
              <table className="w-full min-w-[820px] text-left text-sm">
                <thead className="border-b border-slate-200 bg-slate-50 text-xs uppercase tracking-wide text-slate-500">
                  <tr>
                    <th className="px-4 py-3">Pembayaran</th>
                    <th className="px-4 py-3">Jenis</th>
                    <th className="px-4 py-3">Tanggal bayar</th>
                    <th className="px-4 py-3">Tanggal alokasi</th>
                    <th className="px-4 py-3 text-right">Nominal alokasi</th>
                    <th className="px-4 py-3">Status</th>
                  </tr>
                </thead>
                <tbody>
                  {record.payments.length > 0 ? record.payments.map(payment => (
                    <tr key={payment.id} className="border-b border-slate-100">
                      <td className="px-4 py-3 font-medium text-slate-800">{payment.paymentNumber}</td>
                      <td className="px-4 py-3 text-slate-600">{payment.paymentKind === "Cash" ? "Kas" : "Bank"}</td>
                      <td className="px-4 py-3 text-slate-600">{tanggal(payment.paymentDate)}</td>
                      <td className="px-4 py-3 text-slate-600">{tanggal(payment.allocationDate)}</td>
                      <td className="px-4 py-3 text-right font-medium text-slate-900">{rupiah(payment.amount)}</td>
                      <td className="px-4 py-3 text-slate-600">{payment.paymentStatus}</td>
                    </tr>
                  )) : (
                    <tr><td colSpan={6} className="px-4 py-6 text-center text-slate-500">
                      Belum ada alokasi pembayaran.
                    </td></tr>
                  )}
                </tbody>
              </table>
            </div>
          </section>
        </>
      )}
    </div>
  );
}

function Info({ label, value }: { label: string; value: string }) {
  return (
    <div>
      <div className="text-xs font-medium uppercase tracking-wide text-slate-500">{label}</div>
      <div className="mt-1 text-sm text-slate-800">{value}</div>
    </div>
  );
}

function formatDateTime(value: string): string {
  return new Date(value).toLocaleString("id-ID", {
    day: "2-digit", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit",
  });
}
