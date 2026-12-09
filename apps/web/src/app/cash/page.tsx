"use client";

import { useEffect, useState } from "react";
import { ProtectedShell } from "@/components/auth/protected-shell";
import { CashPanel } from "@/components/cash-bank/cash-panel";
import { authApi, type SessionUser } from "@/lib/api/auth";

export default function CashPage() {
  const [user, setUser] = useState<SessionUser | null>(null);
  useEffect(() => {
    let active = true;
    const timer = window.setTimeout(() => {
      void authApi.me().then(value => { if (active) setUser(value); }).catch(() => { if (active) setUser(null); });
    }, 0);
    return () => { active = false; window.clearTimeout(timer); };
  }, []);
  return <ProtectedShell>{user ? <CashPanel user={user} /> : <p className="text-slate-600">Memuat kas…</p>}</ProtectedShell>;
}
