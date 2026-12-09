import { ProtectedShell } from "@/components/auth/protected-shell";
import { AuditPanel } from "@/components/admin/audit-panel";

export default function AuditLogsPage() { return <ProtectedShell administratorOnly><AuditPanel /></ProtectedShell>; }
