import { SystemStatus } from "@/components/shared/system-status";
import Link from "next/link";

export default function Home() {
  return <main className="min-h-screen bg-slate-50 text-slate-900">
    <header className="border-b border-slate-200 bg-white">
      <div className="mx-auto flex max-w-5xl items-center justify-between px-5 py-5 sm:px-8">
        <Link href="/" className="flex items-center gap-3" aria-label="Finora beranda">
          <span className="flex size-10 items-center justify-center rounded-xl bg-[#102a43] text-lg font-bold text-white">F</span>
          <span className="text-xl font-bold tracking-tight text-[#102a43]">finora</span>
        </Link>
        <Link href="/login" className="rounded-full bg-blue-50 px-3 py-1 text-xs font-semibold uppercase tracking-wide text-blue-800 hover:bg-blue-100">Masuk ke Finora</Link>
      </div>
    </header>
    <div className="mx-auto max-w-5xl px-5 py-14 sm:px-8 sm:py-20">
      <section className="max-w-2xl">
        <p className="text-sm font-semibold uppercase tracking-[0.18em] text-teal-700">Selamat datang di Finora</p>
        <h1 className="mt-4 text-4xl font-bold tracking-tight text-[#102a43] sm:text-5xl">Keuangan lebih tertata, dimulai dari fondasi yang kuat.</h1>
        <p className="mt-5 text-lg leading-8 text-slate-600">Accounting &amp; Financial Management System untuk membantu pengelolaan keuangan usaha.</p>
      </section>
      <section className="mt-12 rounded-2xl border border-slate-200 bg-white p-5 shadow-sm sm:p-8">
        <div className="mb-6">
          <h2 className="text-lg font-semibold text-[#102a43]">Status sistem</h2>
          <p className="mt-1 text-sm text-slate-500">Status diperbarui dari layanan Finora.</p>
        </div>
        <SystemStatus />
      </section>
      <p className="mt-8 text-center text-sm text-slate-500">Finora sedang dalam tahap pengembangan. Fitur bisnis belum tersedia.</p>
    </div>
  </main>;
}
