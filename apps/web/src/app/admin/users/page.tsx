import { ProtectedShell } from "@/components/auth/protected-shell";
import { UsersPanel } from "@/components/admin/users-panel";

export default function UsersPage() { return <ProtectedShell administratorOnly><UsersPanel /></ProtectedShell>; }
