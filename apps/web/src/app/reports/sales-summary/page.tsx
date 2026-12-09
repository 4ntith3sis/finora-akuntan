import { ProtectedShell } from "@/components/auth/protected-shell";
import { InvoiceSummaryPanel } from "@/components/invoices/invoice-summary";

export default function SalesSummaryPage() {
  return (
    <ProtectedShell>
      <InvoiceSummaryPanel kind="sales" />
    </ProtectedShell>
  );
}
