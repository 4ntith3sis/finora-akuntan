"use client";

import { ProtectedShell } from "@/components/auth/protected-shell";
import { FinancialStatements } from "@/components/reports/financial-statements";

export default function FinancialStatementsPage() {
  return (
    <ProtectedShell>
      <FinancialStatements />
    </ProtectedShell>
  );
}
