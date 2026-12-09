import { Suspense } from "react";
import { InvoiceDetailPageClient } from "@/components/invoices/invoice-detail";

// Halaman detail faktur pembelian memakai params runtime (useParams di client child).
export default function PurchaseInvoiceDetailPage() {
  return (
    <Suspense fallback={<p className="p-6 text-slate-600">Memuat faktur pembelian…</p>}>
      <InvoiceDetailPageClient kind="purchase" />
    </Suspense>
  );
}
