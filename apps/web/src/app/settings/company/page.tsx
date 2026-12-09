"use client";

import { useEffect, useState } from "react";
import { ProtectedShell } from "@/components/auth/protected-shell";
import { CompanyPanel } from "@/components/accounting/company-panel";
import { authApi, type SessionUser } from "@/lib/api/auth";

export default function CompanyPage() {
  const [user, setUser] = useState<SessionUser | null>(null);
  useEffect(() => { let active = true; const timer = window.setTimeout(() => { void authApi.me().then(value => { if (active) setUser(value); }); }, 0); return () => { active = false; window.clearTimeout(timer); }; }, []);
  return <ProtectedShell>{user ? <CompanyPanel user={user}/> : <p className="text-slate-600">Memuat profil…</p>}</ProtectedShell>;
}
