"use client";

import { useEffect, useState } from "react";
import { ProtectedShell } from "@/components/auth/protected-shell";
import { authApi, type SessionUser } from "@/lib/api/auth";
import { InvoicesPanel } from "./invoice-list";
import { InvoiceCreatePanel } from "./invoice-form";
import { invoiceLabel, type InvoiceKind } from "./invoice-types";

function useSessionUser() {
  const [user, setUser] = useState<SessionUser | null>(null);
  useEffect(() => {
    let active = true;
    const timer = window.setTimeout(() => {
      void authApi.me()
        .then(value => { if (active) setUser(value); })
        .catch(() => { if (active) setUser(null); });
    }, 0);
    return () => { active = false; window.clearTimeout(timer); };
  }, []);
  return user;
}

export function InvoiceListPage({ kind }: { kind: InvoiceKind }) {
  const user = useSessionUser();
  return (
    <ProtectedShell>
      {user
        ? <InvoicesPanel kind={kind} user={user} />
        : <p className="text-slate-600">Memuat {invoiceLabel(kind).toLowerCase()}…</p>}
    </ProtectedShell>
  );
}

export function InvoiceCreatePage({ kind }: { kind: InvoiceKind }) {
  const user = useSessionUser();
  return (
    <ProtectedShell>
      {user
        ? <InvoiceCreatePanel kind={kind} user={user} />
        : <p className="text-slate-600">Memuat formulir…</p>}
    </ProtectedShell>
  );
}
