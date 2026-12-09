"use client";

import { ProtectedShell } from "@/components/auth/protected-shell";
import { ReconciliationPanel } from "@/components/ar-ap/reconciliation-panel";

export default function ArReconciliationPage() {
  return (
    <ProtectedShell>
      <ReconciliationPanel kind="AR" />
    </ProtectedShell>
  );
}
