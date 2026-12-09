"use client";

import { useEffect, useState } from "react";
import { ProtectedShell } from "@/components/auth/protected-shell";
import { JournalList } from "@/components/journal/journal-list";
import { authApi, type SessionUser } from "@/lib/api/auth";

export default function GeneralJournalPage() {
  const [user, setUser] = useState<SessionUser | null>(null);
  useEffect(() => {
    let active = true;
    const timer = window.setTimeout(() => {
      void authApi.me().then(value => { if (active) setUser(value); });
    }, 0);
    return () => { active = false; window.clearTimeout(timer); };
  }, []);
  return <ProtectedShell>{user ? <JournalList user={user} /> : <p className="text-slate-600">Memuat jurnal…</p>}</ProtectedShell>;
}
