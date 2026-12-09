"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";

const items = [
  { href: "/bank/accounts", label: "Rekening" },
  { href: "/bank/transactions", label: "Transaksi" },
  { href: "/bank/reconciliation", label: "Rekonsiliasi" },
];

/** Strip tab untuk bagian Bank — menandai rute aktif (rekening / transaksi / rekonsiliasi). */
export function BankNav() {
  const pathname = usePathname();
  return (
    <nav aria-label="Bagian Bank" className="flex flex-wrap gap-1 border-b border-slate-200 px-5 pt-4">
      {items.map(item => {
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
