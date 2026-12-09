import Link from "next/link";
import { LoginForm } from "@/components/auth/login-form";

export default function LoginPage() {
  return (
    <main className="relative flex min-h-screen items-center justify-center overflow-hidden bg-slate-50 px-4 py-8 sm:px-6 sm:py-12">
      <div aria-hidden="true" className="pointer-events-none absolute inset-0 bg-[radial-gradient(ellipse_at_top_left,_var(--tw-gradient-stops))] from-teal-100/70 via-transparent to-transparent" />
      <section className="relative w-full max-w-md rounded-3xl border border-slate-200/80 bg-white p-6 shadow-xl shadow-slate-900/5 sm:p-10">
        <Link href="/" className="inline-flex items-center gap-3 rounded-lg focus-visible:outline-none focus-visible:ring-4 focus-visible:ring-teal-100" aria-label="Finora beranda">
          <span className="flex size-11 items-center justify-center rounded-xl bg-[#102a43] text-xl font-bold text-white">F</span>
          <span className="text-2xl font-bold tracking-tight text-[#102a43]">finora</span>
        </Link>
        <div className="mt-9 sm:mt-10">
          <p className="text-xs font-bold uppercase tracking-[0.18em] text-teal-700">Ruang kerja keuangan</p>
          <h1 className="mt-2 text-2xl font-bold tracking-tight text-[#102a43] sm:text-3xl">Selamat datang kembali</h1>
          <p className="mt-3 text-sm leading-6 text-slate-600">Masuk menggunakan akun yang diberikan Administrator.</p>
        </div>
        <LoginForm />
        <div className="mt-7 border-t border-slate-100 pt-5">
          <p className="text-center text-xs leading-5 text-slate-500">Akun hanya dapat dibuat oleh Administrator. Tidak ada pendaftaran publik.</p>
        </div>
      </section>
    </main>
  );
}
