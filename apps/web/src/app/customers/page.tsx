"use client";

import { useEffect, useState } from "react";
import { ProtectedShell } from "@/components/auth/protected-shell";
import { PartiesPanel } from "@/components/ar-ap/parties-panel";
import { authApi, type SessionUser } from "@/lib/api/auth";

export default function CustomersPage() {
  const [user, setUser] = useState<SessionUser | null>(null);
  useEffect(() => {
    let active = true;
    const timer = window.setTimeout(() => {
      void authApi.me().then(value => { if (active) setUser(value); }).catch(() => { if (active) setUser(null); });
    }, 0);
    return () => { active = false; window.clearTimeout(timer); };
  }, []);
  return <ProtectedShell>{user ? <PartiesPanel kind="customer" user={user} /> : <p className="text-slate-600">Memuat pelanggan…</p>}</ProtectedShell>;
}
