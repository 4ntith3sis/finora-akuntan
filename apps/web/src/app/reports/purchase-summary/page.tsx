import { ProtectedShell } from "@/components/auth/protected-shell";
import { InvoiceSummaryPanel } from "@/components/invoices/invoice-summary";

export default function PurchaseSummaryPage() {
  return (
    <ProtectedShell>
      <InvoiceSummaryPanel kind="purchase" />
    </ProtectedShell>
  );
}
