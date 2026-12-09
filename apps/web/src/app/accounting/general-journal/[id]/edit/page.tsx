import { Suspense } from "react";
import { JournalFormPageClient } from "@/components/journal/journal-form";

// Halaman [id]/edit adalah Server Component: params bersifat runtime (tanpa generateStaticParams),
// sehingga akses useParams() dari client child wajib berada di dalam Suspense (cacheComponents).
export default function EditJournalPage() {
  return (
    <Suspense
      fallback={
        <main className="grid min-h-screen place-items-center bg-slate-50 p-6 text-slate-600">
          Memuat formulir jurnal…
        </main>
      }
    >
      <JournalFormPageClient />
    </Suspense>
  );
}
