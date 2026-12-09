import { Suspense } from "react";
import { PeriodEndDetailPageClient } from "@/components/period-end/period-end-detail";

// Params [periodId] bersifat runtime; useParams() di child client wajib di dalam Suspense.
export default function Page() {
  return <Suspense fallback={<main className="grid min-h-screen place-items-center bg-slate-50 p-6 text-slate-600">Memuat detail tutup buku…</main>}>
    <PeriodEndDetailPageClient />
  </Suspense>;
}
