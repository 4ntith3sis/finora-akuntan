import { Suspense } from "react";
import { JournalDetailPageClient } from "@/components/journal/journal-detail";

// Halaman [id] adalah Server Component: params bersifat runtime (tanpa generateStaticParams),
// sehingga akses useParams() dari client child wajib berada di dalam Suspense (cacheComponents).
export default function JournalDetailPage() {
  return (
    <Suspense
      fallback={
        <main className="grid min-h-screen place-items-center bg-slate-50 p-6 text-slate-600">
          Memuat jurnal…
        </main>
      }
    >
      <JournalDetailPageClient />
    </Suspense>
  );
}
