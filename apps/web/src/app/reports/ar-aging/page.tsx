"use client";

import { ProtectedShell } from "@/components/auth/protected-shell";
import { AgingPanel } from "@/components/ar-ap/aging-panel";

export default function ArAgingPage() {
  return (
    <ProtectedShell>
      <AgingPanel kind="AR" />
    </ProtectedShell>
  );
}
