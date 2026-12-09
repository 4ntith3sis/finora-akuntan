import { Suspense } from "react";
import { PeriodEndClosingDetailPage } from "@/components/period-end/period-end-closing-detail";

export default function Page() {
  return <Suspense fallback={<main className="grid min-h-screen place-items-center bg-slate-50 p-6 text-slate-600">Memuat laporan penutupan…</main>}>
    <PeriodEndClosingDetailPage />
  </Suspense>;
}
