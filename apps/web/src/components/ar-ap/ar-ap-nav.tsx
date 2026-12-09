"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";

const items = {
  AR: [
    { href: "/receivables", label: "Transaksi" },
    { href: "/reports/ar-aging", label: "Aging" },
    { href: "/reports/ar-reconciliation", label: "Rekonsiliasi" },
  ],
  AP: [
    { href: "/payables", label: "Transaksi" },
    { href: "/reports/ap-aging", label: "Aging" },
    { href: "/reports/ap-reconciliation", label: "Rekonsiliasi" },
  ],
} as const;

/** Strip tab bagian Piutang (AR) / Utang (AP) — transaksi · aging · rekonsiliasi. */
export function ArApNav({ kind }: { kind: "AR" | "AP" }) {
  const pathname = usePathname();
  return (
    <nav aria-label={kind === "AR" ? "Bagian Piutang" : "Bagian Utang"} className="flex flex-wrap gap-1 border-b border-slate-200 px-5 pt-4">
      {items[kind].map(item => {
        const active = pathname === item.href;
        return (
          <Link
            key={item.href}
            href={item.href}
            aria-current={active ? "page" : undefined}
            className={`rounded-t-lg border-b-2 px-4 py-2 text-sm font-semibold transition-colors ${
              active
                ? "border-teal-700 bg-teal-50 text-teal-900"
                : "border-transparent text-slate-500 hover:text-slate-800"
            }`}
          >
            {item.label}
          </Link>
        );
      })}
    </nav>
  );
}
