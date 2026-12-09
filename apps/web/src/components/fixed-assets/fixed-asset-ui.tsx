"use client";

import Link from "next/link";
import { useEffect, useState, type ReactNode } from "react";
import { ProtectedShell } from "@/components/auth/protected-shell";
import { authApi, type SessionUser } from "@/lib/api/auth";
import { assetStatusBadgeClass, assetStatusLabel, type FixedAssetStatus } from "./fixed-asset-types";

export function FixedAssetPage({ children, loadingLabel }: {
  children: (user: SessionUser) => ReactNode;
  loadingLabel: string;
}) {
  const [user, setUser] = useState<SessionUser | null>(null);
  useEffect(() => {
    let active = true;
    const timer = window.setTimeout(() => {
      void authApi.me().then(value => { if (active) setUser(value); })
        .catch(() => { if (active) setUser(null); });
    }, 0);
    return () => { active = false; window.clearTimeout(timer); };
  }, []);
  return <ProtectedShell>{user ? children(user) : <p className="text-slate-600">{loadingLabel}</p>}</ProtectedShell>;
}

export function canWriteAssets(user: SessionUser): boolean {
  return user.roles.includes("Administrator") || user.roles.includes("Accountant");
}

const links = [
  { href: "/fixed-assets", label: "Register", active: "register" },
  { href: "/fixed-assets/categories", label: "Kategori", active: "categories" },
  { href: "/fixed-assets/depreciation", label: "Penyusutan", active: "depreciation" },
  { href: "/fixed-assets/disposals", label: "Pelepasan", active: "disposals" },
  { href: "/fixed-assets/reports/register", label: "Laporan register", active: "report-register" },
  { href: "/fixed-assets/reports/depreciation", label: "Laporan penyusutan", active: "report-depreciation" },
  { href: "/fixed-assets/reports/movements", label: "Mutasi aset", active: "report-movements" },
  { href: "/fixed-assets/reports/disposals", label: "Laporan pelepasan", active: "report-disposals" },
];

export function FixedAssetNav({ active }: { active: string }) {
  return <nav aria-label="Navigasi aset tetap" className="mb-5 flex flex-wrap gap-2 border-b border-slate-200 pb-3 text-sm">
    {links.map(link => <Link key={link.href} href={link.href}
      className={link.active === active
        ? "rounded-lg bg-[#102a43] px-3 py-2 font-semibold text-white"
        : "rounded-lg px-3 py-2 font-medium text-slate-600 hover:bg-slate-100 hover:text-slate-900"}>
      {link.label}
    </Link>)}
  </nav>;
}

export function StatusBadge({ status }: { status: FixedAssetStatus }) {
  return <span className={`inline-flex rounded-full px-2 py-1 text-xs font-medium ${assetStatusBadgeClass(status)}`}>
    {assetStatusLabel(status)}
  </span>;
}

export function FaError({ message }: { message: string }) {
  if (!message) return null;
  return <div role="alert" className="mb-4 rounded-lg border border-rose-200 bg-rose-50 p-3 text-sm text-rose-800">
    {message}
  </div>;
}

export function FaNotice({ message }: { message: string }) {
  if (!message) return null;
  return <div role="status" className="mb-4 rounded-lg border border-emerald-200 bg-emerald-50 p-3 text-sm text-emerald-800">
    {message}
  </div>;
}

export function StatCard({ label, value, note, tone = "slate" }: {
  label: string;
  value: string;
  note?: string;
  tone?: "slate" | "teal" | "amber" | "rose";
}) {
  const tones = {
    slate: "border-slate-200 bg-white",
    teal: "border-teal-200 bg-teal-50",
    amber: "border-amber-200 bg-amber-50",
    rose: "border-rose-200 bg-rose-50",
  };
  return <section className={`rounded-xl border p-4 shadow-sm ${tones[tone]}`}>
    <p className="text-xs font-semibold uppercase tracking-wide text-slate-500">{label}</p>
    <p className="mt-2 text-xl font-bold text-slate-900">{value}</p>
    {note ? <p className="mt-1 text-xs text-slate-500">{note}</p> : null}
  </section>;
}

export function EmptyRow({ colSpan, children }: { colSpan: number; children: ReactNode }) {
  return <tr><td colSpan={colSpan} className="px-4 py-8 text-center text-sm text-slate-500">{children}</td></tr>;
}
