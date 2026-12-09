import { Suspense } from "react";
import { InvoiceDetailPageClient } from "@/components/invoices/invoice-detail";

// Halaman detail faktur penjualan memakai params runtime (useParams di client child).
export default function SalesInvoiceDetailPage() {
  return (
    <Suspense fallback={<p className="p-6 text-slate-600">Memuat faktur penjualan…</p>}>
      <InvoiceDetailPageClient kind="sales" />
    </Suspense>
  );
}
