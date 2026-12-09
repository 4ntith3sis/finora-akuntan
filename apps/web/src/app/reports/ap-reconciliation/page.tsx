"use client";

import { ProtectedShell } from "@/components/auth/protected-shell";
import { ReconciliationPanel } from "@/components/ar-ap/reconciliation-panel";

export default function ApReconciliationPage() {
  return (
    <ProtectedShell>
      <ReconciliationPanel kind="AP" />
    </ProtectedShell>
  );
}
