"use client";

import { useEffect, useState } from "react";
import { ProtectedShell } from "@/components/auth/protected-shell";
import { ReconciliationPanel } from "@/components/cash-bank/reconciliation-panel";
import { authApi, type SessionUser } from "@/lib/api/auth";

export default function BankReconciliationPage() {
  const [user, setUser] = useState<SessionUser | null>(null);
  useEffect(() => {
    let active = true;
    const timer = window.setTimeout(() => {
      void authApi.me().then(value => { if (active) setUser(value); }).catch(() => { if (active) setUser(null); });
    }, 0);
    return () => { active = false; window.clearTimeout(timer); };
  }, []);
  return <ProtectedShell>{user ? <ReconciliationPanel user={user} /> : <p className="text-slate-600">Memuat rekonsiliasi…</p>}</ProtectedShell>;
}
