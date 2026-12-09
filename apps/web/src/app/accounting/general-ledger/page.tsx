"use client";

import { ProtectedShell } from "@/components/auth/protected-shell";
import { GeneralLedger } from "@/components/ledger/general-ledger";

export default function GeneralLedgerPage() {
  return (
    <ProtectedShell>
      <GeneralLedger />
    </ProtectedShell>
  );
}
