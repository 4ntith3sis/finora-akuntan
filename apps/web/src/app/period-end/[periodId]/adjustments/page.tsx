import { Suspense } from "react";
import { PeriodEndAdjustmentsPageClient } from "@/components/period-end/period-end-adjustments";

export default function Page() {
  return <Suspense fallback={<main className="grid min-h-screen place-items-center bg-slate-50 p-6 text-slate-600">Memuat jurnal penyesuaian…</main>}>
    <PeriodEndAdjustmentsPageClient />
  </Suspense>;
}
