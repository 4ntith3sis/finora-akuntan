"use client";

import { ProtectedShell } from "@/components/auth/protected-shell";
import { AgingPanel } from "@/components/ar-ap/aging-panel";

export default function ApAgingPage() {
  return (
    <ProtectedShell>
      <AgingPanel kind="AP" />
    </ProtectedShell>
  );
}
