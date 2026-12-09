"use client";

import { ProtectedShell } from "@/components/auth/protected-shell";
import { TrialBalance } from "@/components/ledger/trial-balance";

export default function TrialBalancePage() {
  return (
    <ProtectedShell>
      <TrialBalance />
    </ProtectedShell>
  );
}
