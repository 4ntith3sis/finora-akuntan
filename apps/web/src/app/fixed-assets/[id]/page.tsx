import { Suspense } from "react";
import { FixedAssetDetailPageClient } from "@/components/fixed-assets/fixed-asset-detail-page-client";

// Halaman [id] memakai params runtime; hook usePathname/useParams di child client
// wajib berada di dalam Suspense karena cacheComponents aktif.
export default function FixedAssetDetailPage() {
  return <Suspense fallback={<main className="grid min-h-screen place-items-center bg-slate-50 p-6 text-slate-600">
    Memuat detail aset tetap…
  </main>}>
    <FixedAssetDetailPageClient />
  </Suspense>;
}
