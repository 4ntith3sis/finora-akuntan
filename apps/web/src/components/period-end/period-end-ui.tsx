"use client";

import Link from "next/link";
import { useEffect, useState, type ReactNode } from "react";
import { ProtectedShell } from "@/components/auth/protected-shell";
import { authApi, type SessionUser } from "@/lib/api/auth";
import {
  checklistBadgeClass,
  checklistLabel,
  type ChecklistItem,
  type Closing,
  closingBadgeClass,
  closingLabel,
  type PeriodEndStatus,
  staleLabel,
  type Validation,
  validationBadgeClass,
  validationLabel,
  type ValidationSummary,
  waktu,
  workflowBadgeClass,
  workflowLabel,
} from "./period-end-types";

export function PeriodEndPage({ children, loadingLabel }: {
  children: (user: SessionUser) => ReactNode;
  loadingLabel: string;
}) {
  const [user, setUser] = useState<SessionUser | null>(null);
  useEffect(() => {
    let active = true;
    const timer = window.setTimeout(() => {
      void authApi.me()
        .then(value => { if (active) setUser(value); })
        .catch(() => { if (active) setUser(null); });
    }, 0);
    return () => { active = false; window.clearTimeout(timer); };
  }, []);
  return (
    <ProtectedShell>
      {user ? children(user) : <p className="text-slate-600">{loadingLabel}</p>}
    </ProtectedShell>
  );
}

export function PeriodEndNav({ active }: { active: "dashboard" | "history" | "year-end" }) {
  const links = [
    { key: "dashboard", href: "/period-end", label: "Tutup bulanan" },
    { key: "history", href: "/period-end/history", label: "Riwayat & pembukaan" },
    { key: "year-end", href: "/year-end", label: "Tutup tahun" },
  ] as const;
  return (
    <nav aria-label="Navigasi tutup buku" className="mb-6 flex flex-wrap gap-2 border-b border-slate-200 pb-3 text-sm">
      {links.map(link => (
        <Link
          key={link.key}
          href={link.href}
          className={link.key === active
            ? "rounded-lg bg-[#102a43] px-3 py-2 font-semibold text-white"
            : "rounded-lg px-3 py-2 font-medium text-slate-600 hover:bg-slate-100 hover:text-slate-900"}
        >
          {link.label}
        </Link>
      ))}
    </nav>
  );
}

export function PageTitle({ eyebrow, title, description, actions }: {
  eyebrow?: string;
  title: string;
  description?: string;
  actions?: ReactNode;
}) {
  return (
    <header className="mb-6 flex flex-wrap items-start justify-between gap-4">
      <div>
        {eyebrow ? <p className="text-xs font-semibold uppercase tracking-[0.16em] text-teal-700">{eyebrow}</p> : null}
        <h1 className="mt-1 text-2xl font-bold tracking-tight text-[#102a43]">{title}</h1>
        {description ? <p className="mt-2 max-w-3xl text-sm leading-6 text-slate-600">{description}</p> : null}
      </div>
      {actions ? <div className="flex flex-wrap gap-2">{actions}</div> : null}
    </header>
  );
}

export function ErrorNotice({ message }: { message: string }) {
  if (!message) return null;
  return <div role="alert" className="mb-4 rounded-lg border border-rose-200 bg-rose-50 p-3 text-sm text-rose-800">{message}</div>;
}

export function SuccessNotice({ message }: { message: string }) {
  if (!message) return null;
  return <div role="status" className="mb-4 rounded-lg border border-emerald-200 bg-emerald-50 p-3 text-sm text-emerald-800">{message}</div>;
}

export function StaleNotice({ stale }: { stale: boolean }) {
  if (!stale) return null;
  return <div role="alert" className="mb-4 rounded-lg border border-amber-300 bg-amber-50 p-3 text-sm text-amber-900">
    <strong>Validasi basi.</strong> {staleLabel}
  </div>;
}

export function SummaryCard({ label, value, note, tone = "slate" }: {
  label: string;
  value: string;
  note?: string;
  tone?: "slate" | "teal" | "amber" | "rose" | "emerald";
}) {
  const tones = {
    slate: "border-slate-200 bg-white",
    teal: "border-teal-200 bg-teal-50",
    amber: "border-amber-200 bg-amber-50",
    rose: "border-rose-200 bg-rose-50",
    emerald: "border-emerald-200 bg-emerald-50",
  };
  return <section className={`rounded-xl border p-4 shadow-sm ${tones[tone]}`}>
    <p className="text-xs font-semibold uppercase tracking-wide text-slate-500">{label}</p>
    <p className="mt-2 text-xl font-bold text-slate-900">{value}</p>
    {note ? <p className="mt-1 text-xs leading-5 text-slate-500">{note}</p> : null}
  </section>;
}

export function WorkflowBadge({ status }: { status: PeriodEndStatus }) {
  return <span className={`inline-flex rounded-full px-2.5 py-1 text-xs font-semibold ${workflowBadgeClass(status)}`}>
    {workflowLabel(status)}
  </span>;
}

export function ValidationBadge({ status }: { status: Validation["overallStatus"] }) {
  return <span className={`inline-flex rounded-full px-2.5 py-1 text-xs font-semibold ${validationBadgeClass(status)}`}>
    {validationLabel(status)}
  </span>;
}

export function ChecklistStatusBadge({ status }: { status: ChecklistItem["status"] }) {
  return <span className={`inline-flex rounded-full px-2.5 py-1 text-xs font-semibold ${checklistBadgeClass(status)}`}>
    {checklistLabel(status)}
  </span>;
}

export function ProgressSteps({ status }: { status: PeriodEndStatus }) {
  const steps: { key: PeriodEndStatus; label: string }[] = [
    { key: "InProgress", label: "Mulai" },
    { key: "ReadyForReview", label: "Review" },
    { key: "ReadyToClose", label: "Siap tutup" },
    { key: "Closed", label: "Ditutup" },
  ];
  const order: PeriodEndStatus[] = ["NotStarted", "InProgress", "ReadyForReview", "ReadyToClose", "Closed"];
  const current = status === "Reopened" ? -1 : order.indexOf(status);
  return (
    <ol className="mb-5 grid gap-2 sm:grid-cols-4" aria-label="Tahapan tutup buku">
      {steps.map((step, index) => {
        const reached = current >= order.indexOf(step.key);
        return <li key={step.key} className={`rounded-lg border px-3 py-2 text-xs font-semibold ${
          reached ? "border-teal-200 bg-teal-50 text-teal-900" : "border-slate-200 bg-white text-slate-500"
        }`}>
          <span className="mr-2 inline-flex size-5 items-center justify-center rounded-full bg-current/10">{index + 1}</span>
          {step.label}
        </li>;
      })}
    </ol>
  );
}

export function ValidationSummaryCard({ validation, title = "Validasi terakhir" }: {
  validation: Validation | ValidationSummary | null;
  title?: string;
}) {
  if (!validation) {
    return <section className="rounded-xl border border-dashed border-slate-300 bg-white p-4 text-sm text-slate-600">
      {title}: belum ada validasi backend.
    </section>;
  }
  return <section className="rounded-xl border border-slate-200 bg-white p-4 shadow-sm">
    <div className="flex flex-wrap items-center justify-between gap-2">
      <p className="text-xs font-semibold uppercase tracking-wide text-slate-500">{title}</p>
      <ValidationBadge status={validation.overallStatus} />
    </div>
    <p className="mt-3 text-sm text-slate-700">
      {validation.passedCount} lulus · {validation.warningCount} peringatan · {validation.failedCount} gagal
    </p>
    <p className="mt-1 text-xs text-slate-500">
      Dijalankan {waktu(validation.runAt)} oleh {validation.runByName ?? "sistem"}
      {validation.isStale ? " · hasil basi" : ""}
    </p>
  </section>;
}

export function ChecklistTable({ items }: { items: ChecklistItem[] }) {
  if (items.length === 0) {
    return <p className="rounded-xl border border-dashed border-slate-300 bg-white p-8 text-center text-sm text-slate-500">
      Belum ada butir checklist. Jalankan validasi backend terlebih dahulu.
    </p>;
  }
  return <div className="overflow-x-auto rounded-xl border border-slate-200 bg-white shadow-sm">
    <table className="w-full min-w-[980px] text-left text-sm">
      <thead className="border-b bg-slate-50 text-xs text-slate-500">
        <tr>
          <th className="p-3">Area</th>
          <th className="p-3">Status</th>
          <th className="p-3">Aktual</th>
          <th className="p-3">Diharapkan</th>
          <th className="p-3 text-right">Selisih</th>
          <th className="p-3">Pesan / referensi</th>
          <th className="p-3">Dievaluasi</th>
        </tr>
      </thead>
      <tbody className="divide-y">
        {items.map(item => (
          <tr key={`${item.areaCode}-${item.sortOrder}`} className={
            item.status === "Failed" && item.isBlocker ? "bg-rose-50/60" : item.status === "Warning" ? "bg-amber-50/50" : ""
          }>
            <td className="p-3">
              <p className="font-semibold text-slate-900">{item.areaCode} · {item.areaName}</p>
              <p className="mt-1 text-xs text-slate-500">{item.isBlocker ? "Blocker" : "Non-blocker"}</p>
            </td>
            <td className="p-3">
              <div className="flex flex-wrap items-center gap-1">
                <ChecklistStatusBadge status={item.status} />
                {item.status === "Failed" && item.isBlocker
                  ? <span className="rounded-full bg-rose-700 px-2 py-1 text-[11px] font-bold text-white">BLOCKER</span>
                  : null}
              </div>
            </td>
            <td className="p-3 text-slate-700">{item.actualValue}</td>
            <td className="p-3 text-slate-700">{item.expectedValue}</td>
            <td className="p-3 text-right font-mono text-xs text-slate-700">
              {item.difference === null ? "—" : new Intl.NumberFormat("id-ID", { maximumFractionDigits: 2 }).format(item.difference)}
            </td>
            <td className="max-w-80 p-3 text-xs leading-5 text-slate-600">
              <p>{item.message}</p>
              {item.reference ? <p className="mt-1 font-mono text-[11px] text-slate-500">{item.reference}</p> : null}
            </td>
            <td className="whitespace-nowrap p-3 text-xs text-slate-500">{waktu(item.evaluatedAt)}</td>
          </tr>
        ))}
      </tbody>
    </table>
  </div>;
}

export function ClosingSummary({ closing }: { closing: Closing }) {
  return <section className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
    <div className="flex flex-wrap items-center justify-between gap-2">
      <div>
        <p className="text-xs font-semibold uppercase tracking-wide text-slate-500">Penutupan</p>
        <p className="mt-1 text-lg font-bold text-slate-900">{closing.fiscalPeriodName}</p>
      </div>
      <span className={`rounded-full px-2.5 py-1 text-xs font-semibold ${closingBadgeClass(closing.status)}`}>
        {closingLabel(closing.status)}{closing.isActive ? " · aktif" : ""}
      </span>
    </div>
    <dl className="mt-4 grid gap-3 text-sm sm:grid-cols-2">
      <div><dt className="text-xs text-slate-500">Jenis</dt><dd className="font-medium text-slate-800">{closing.closingType === "PeriodEnd" ? "Tutup bulanan" : "Tutup tahun"}</dd></div>
      <div><dt className="text-xs text-slate-500">Ditutup oleh</dt><dd className="font-medium text-slate-800">{closing.closedByName ?? "—"} · {waktu(closing.closedAt)}</dd></div>
      <div><dt className="text-xs text-slate-500">Dibuka kembali oleh</dt><dd className="font-medium text-slate-800">{closing.reopenedByName ?? "—"} · {waktu(closing.reopenedAt)}</dd></div>
      <div><dt className="text-xs text-slate-500">Alasan pembukaan</dt><dd className="font-medium text-slate-800">{closing.reopenReason ?? "—"}</dd></div>
    </dl>
    <p className="mt-4 text-xs leading-5 text-slate-500">{closing.notes ?? ""}</p>
  </section>;
}
