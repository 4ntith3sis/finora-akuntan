"use client";

import Link from "next/link";
import { invoiceLabel, invoicePagePath, summaryPagePath, type InvoiceKind } from "./invoice-types";

const tabClass = (active: boolean): string =>
  active
    ? "rounded-lg bg-slate-900 px-3 py-2 text-sm font-medium text-white"
    : "rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm font-medium text-slate-700 hover:bg-slate-50";

/** Navigasi lokal modul faktur: daftar, buat draft, dan ringkasan. */
export function InvoiceNav({ kind, active }: { kind: InvoiceKind; active: "list" | "new" | "summary" }) {
  const base = invoicePagePath(kind);
  return (
    <nav className="mb-5 flex flex-wrap items-center gap-2" aria-label={`Navigasi ${invoiceLabel(kind)}`}>
      <Link href={base} className={tabClass(active === "list")}>Daftar faktur</Link>
      <Link href={`${base}/new`} className={tabClass(active === "new")}>Buat draft</Link>
      <Link href={summaryPagePath(kind)} className={tabClass(active === "summary")}>Ringkasan</Link>
    </nav>
  );
}
