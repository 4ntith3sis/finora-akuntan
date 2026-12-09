"use client";

import { useEffect, useState, type ReactNode } from "react";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { authApi, type SessionUser } from "@/lib/api/auth";

export function ProtectedShell({ children, administratorOnly = false }: { children: ReactNode; administratorOnly?: boolean }) {
  const router = useRouter();
  const pathname = usePathname();
  const [user, setUser] = useState<SessionUser | null>(null);
  const [state, setState] = useState<"loading" | "ready" | "forbidden" | "error">("loading");
  const [message, setMessage] = useState("");
  const [menuOpen, setMenuOpen] = useState(false);

  const navigation = [
    { label: "Beranda", href: "/dashboard", links: [{ label: "Dashboard", href: "/dashboard" }] },
    { label: "Akuntansi", href: "/accounting/general-journal", links: [
      { label: "Daftar akun", href: "/accounting/chart-of-accounts" },
      { label: "Periode fiskal", href: "/accounting/fiscal-periods" },
      { label: "Jurnal umum", href: "/accounting/general-journal" },
      { label: "Buku besar", href: "/accounting/general-ledger" },
      { label: "Neraca saldo", href: "/accounting/trial-balance" },
    ] },
    { label: "Penjualan & pembelian", href: "/sales/invoices", links: [
      { label: "Faktur penjualan", href: "/sales/invoices" },
      { label: "Faktur pembelian", href: "/purchases/invoices" },
      { label: "Pelanggan", href: "/customers" },
      { label: "Pemasok", href: "/suppliers" },
      { label: "Piutang", href: "/receivables" },
      { label: "Utang", href: "/payables" },
    ] },
    { label: "Kas & bank", href: "/cash", links: [
      { label: "Kas", href: "/cash" },
      { label: "Rekening bank", href: "/bank/accounts" },
      { label: "Transaksi bank", href: "/bank/transactions" },
      { label: "Rekonsiliasi bank", href: "/bank/reconciliation" },
    ] },
    { label: "Laporan & aset", href: "/reports/financial-statements", links: [
      { label: "Laporan keuangan", href: "/reports/financial-statements" },
      { label: "Aset tetap", href: "/fixed-assets" },
      { label: "Tutup buku", href: "/period-end" },
      { label: "Tutup tahun", href: "/year-end" },
    ] },
    ...(user?.roles.includes("Administrator") ? [{ label: "Pengaturan", href: "/settings/company", links: [
      { label: "Profil perusahaan", href: "/settings/company" },
      { label: "Pengguna", href: "/admin/users" },
      { label: "Audit log", href: "/admin/audit-logs" },
    ] }] : []),
  ];

  function isCurrent(href: string) {
    return pathname === href || (href !== "/dashboard" && pathname.startsWith(`${href}/`));
  }

  useEffect(() => {
    let active = true;
    authApi.me().then(current => {
      if (!active) return;
      if (!current) { router.replace(`/login?returnTo=${encodeURIComponent(pathname)}`); return; }
      setUser(current);
      if (administratorOnly && !current.roles.includes("Administrator")) { setState("forbidden"); return; }
      setState("ready");
    }).catch(error => { if (active) { setMessage(error instanceof Error ? error.message : "Layanan tidak tersedia."); setState("error"); } });
    return () => { active = false; };
  }, [administratorOnly, pathname, router]);

  async function logout() {
    try { await authApi.logout(); router.replace("/login"); router.refresh(); }
    catch (error) { setMessage(error instanceof Error ? error.message : "Logout gagal."); }
  }

  if (state === "loading") return <main className="grid min-h-screen place-items-center bg-slate-50 text-slate-600">Memeriksa sesi…</main>;
  if (state === "forbidden") return <main className="grid min-h-screen place-items-center bg-slate-50 p-6"><section className="max-w-md rounded-2xl border bg-white p-8 text-center"><p className="text-sm font-bold uppercase tracking-widest text-rose-700">403 · Akses ditolak</p><h1 className="mt-3 text-2xl font-bold text-slate-900">Area Administrator</h1><p className="mt-3 text-slate-600">Akun ini tidak memiliki izin untuk membuka halaman tersebut.</p><Link href="/dashboard" className="mt-6 inline-block font-semibold text-teal-800">Kembali ke dashboard</Link></section></main>;
  if (state === "error") return <main className="grid min-h-screen place-items-center bg-slate-50 p-6"><section role="alert" className="max-w-md rounded-2xl border border-rose-200 bg-white p-8 text-center"><h1 className="text-xl font-bold text-slate-900">Sesi tidak dapat diperiksa</h1><p className="mt-3 text-slate-600">{message}</p><button onClick={() => window.location.reload()} className="mt-5 rounded-lg bg-slate-900 px-4 py-2 font-semibold text-white">Coba lagi</button></section></main>;

  return <main className="min-h-screen bg-slate-50 text-slate-900">
    <header className="sticky top-0 z-40 border-b border-slate-200 bg-white/95 shadow-sm backdrop-blur">
      <div className="mx-auto flex min-h-16 max-w-[1440px] items-center justify-between gap-4 px-4 sm:px-6 lg:px-8">
        <Link href="/dashboard" className="flex shrink-0 items-center gap-2.5 rounded-lg focus-visible:outline-none focus-visible:ring-4 focus-visible:ring-teal-100" aria-label="Finora dashboard">
          <span className="flex size-9 items-center justify-center rounded-lg bg-[#102a43] font-bold text-white">F</span>
          <span className="text-xl font-bold tracking-tight text-[#102a43]">finora</span>
        </Link>

        <nav aria-label="Navigasi utama" className="hidden min-w-0 items-center gap-1 lg:flex">
          {navigation.map(group => {
            const active = group.links.some(link => isCurrent(link.href));
            return <div key={group.label} className="group relative">
              <Link href={group.href} aria-current={active ? "page" : undefined}
                className={`inline-flex min-h-10 items-center gap-1 rounded-lg px-3 text-sm font-semibold transition focus-visible:outline-none focus-visible:ring-4 focus-visible:ring-teal-100 ${active ? "bg-teal-50 text-teal-900" : "text-slate-600 hover:bg-slate-100 hover:text-slate-950"}`}>
                <span>{group.label}</span>
                <svg aria-hidden="true" viewBox="0 0 16 16" fill="none" className="size-3.5 shrink-0 text-slate-400 transition-transform duration-200 group-hover:rotate-180 group-focus-within:rotate-180">
                  <path d="m4 6 4 4 4-4" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" />
                </svg>
              </Link>
              <div className="invisible absolute left-0 top-full z-50 min-w-56 translate-y-1 rounded-xl border border-slate-200 bg-white p-2 opacity-0 shadow-xl transition group-hover:visible group-hover:translate-y-0 group-hover:opacity-100 group-focus-within:visible group-focus-within:translate-y-0 group-focus-within:opacity-100">
                {group.links.map(link => <Link key={link.href} href={link.href} aria-current={isCurrent(link.href) ? "page" : undefined}
                  className={`block rounded-lg px-3 py-2.5 text-sm transition focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-teal-700 ${isCurrent(link.href) ? "bg-teal-50 font-semibold text-teal-900" : "text-slate-700 hover:bg-slate-50 hover:text-slate-950"}`}>
                  {link.label}
                </Link>)}
              </div>
            </div>;
          })}
        </nav>

        <div className="hidden shrink-0 items-center gap-3 lg:flex">
          <div className="max-w-48 text-right">
            <p className="truncate text-sm font-semibold text-slate-800">{user?.fullName}</p>
            <p className="truncate text-xs text-slate-500">{user?.roles.join(", ")}</p>
          </div>
          <button onClick={logout} className="min-h-10 rounded-lg border border-slate-300 px-3 text-sm font-semibold text-slate-700 transition hover:bg-slate-50 focus-visible:outline-none focus-visible:ring-4 focus-visible:ring-teal-100">Keluar</button>
        </div>

        <button type="button" onClick={() => setMenuOpen(value => !value)} aria-expanded={menuOpen} aria-controls="mobile-navigation" aria-label={menuOpen ? "Tutup menu" : "Buka menu"}
          className="inline-flex size-11 items-center justify-center rounded-lg border border-slate-300 text-slate-700 hover:bg-slate-50 focus-visible:outline-none focus-visible:ring-4 focus-visible:ring-teal-100 lg:hidden">
          <span aria-hidden="true" className="text-xl">{menuOpen ? "×" : "☰"}</span>
        </button>
      </div>

      {menuOpen && <div id="mobile-navigation" className="border-t border-slate-200 bg-white px-4 pb-4 pt-3 shadow-lg lg:hidden">
        <div className="mb-3 rounded-lg bg-slate-50 px-3 py-2">
          <p className="text-sm font-semibold text-slate-900">{user?.fullName}</p>
          <p className="text-xs text-slate-600">{user?.email} · {user?.roles.join(", ")}</p>
        </div>
        <nav aria-label="Navigasi seluler" className="max-h-[65vh] space-y-4 overflow-y-auto">
          {navigation.map(group => <section key={group.label}>
            <h2 className="px-2 pb-1 text-xs font-bold uppercase tracking-wider text-slate-500">{group.label}</h2>
            <div className="grid grid-cols-1 gap-1 sm:grid-cols-2">
              {group.links.map(link => <Link key={link.href} href={link.href} onClick={() => setMenuOpen(false)} aria-current={isCurrent(link.href) ? "page" : undefined}
                className={`rounded-lg px-3 py-2.5 text-sm font-medium ${isCurrent(link.href) ? "bg-teal-50 text-teal-900" : "text-slate-700 hover:bg-slate-50"}`}>
                {link.label}
              </Link>)}
            </div>
          </section>)}
        </nav>
        <button onClick={logout} className="mt-4 min-h-11 w-full rounded-lg border border-slate-300 px-3 text-sm font-semibold text-slate-700 hover:bg-slate-50">Keluar</button>
      </div>}
    </header>
    <div className="mx-auto max-w-[1440px] px-4 py-6 sm:px-6 sm:py-8 lg:px-8 lg:py-10">
      <div className="mb-6 flex flex-wrap items-center justify-between gap-2">
        <p className="text-sm text-slate-500">Masuk sebagai <span className="font-medium text-slate-700">{user?.email}</span></p>
        {message && <p role="alert" className="text-sm text-rose-700">{message}</p>}
      </div>
      {children}
    </div>
  </main>;
}
