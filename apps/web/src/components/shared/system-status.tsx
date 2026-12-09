"use client";

import { useEffect, useState } from "react";
import { finoraApi } from "@/lib/api/client";
import type { SystemInfo } from "@/types/api";

type State = "checking" | "connected" | "disconnected";

function StatusCard({ label, state, detail }: { label: string; state: State; detail?: string }) {
  const styles: Record<State, string> = {
    checking: "bg-amber-50 text-amber-700 ring-amber-200",
    connected: "bg-emerald-50 text-emerald-700 ring-emerald-200",
    disconnected: "bg-rose-50 text-rose-700 ring-rose-200",
  };
  const text = { checking: "Memeriksa", connected: "Terhubung", disconnected: "Terputus" }[state];
  return <div className="rounded-xl border border-slate-200 bg-white p-5 shadow-sm">
    <div className="text-sm font-medium text-slate-500">{label}</div>
    <div className="mt-3 flex items-center gap-2">
      <span className={`inline-flex items-center rounded-full px-3 py-1 text-sm font-semibold ring-1 ring-inset ${styles[state]}`}>{text}</span>
    </div>
    {detail && <p className="mt-3 text-sm text-slate-500">{detail}</p>}
  </div>;
}

export function SystemStatus() {
  const [backend, setBackend] = useState<State>("checking");
  const [database, setDatabase] = useState<State>("checking");
  const [info, setInfo] = useState<SystemInfo | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    void Promise.allSettled([
      finoraApi.health(controller.signal),
      finoraApi.databaseHealth(controller.signal),
      finoraApi.systemInfo(controller.signal),
    ]).then(([apiResult, dbResult, infoResult]) => {
      if (controller.signal.aborted) return;
      setBackend(apiResult.status === "fulfilled" ? "connected" : "disconnected");
      setDatabase(dbResult.status === "fulfilled" ? "connected" : "disconnected");
      if (infoResult.status === "fulfilled") setInfo(infoResult.value);
    });
    return () => controller.abort();
  }, []);

  return <>
    <section aria-label="Status koneksi" className="grid gap-4 sm:grid-cols-2">
      <StatusCard label="Backend API" state={backend} detail={backend === "disconnected" ? "API belum dapat dihubungi. Pastikan backend berjalan." : undefined} />
      <StatusCard label="Database PostgreSQL" state={database} detail={database === "disconnected" ? "Database belum dapat dihubungi melalui backend." : undefined} />
    </section>
    <div className="mt-6 flex flex-wrap gap-x-6 gap-y-2 text-sm text-slate-500">
      <span>Environment: <strong className="font-semibold text-slate-700">{info?.environment ?? "Memuat…"}</strong></span>
      <span>Versi: <strong className="font-semibold text-slate-700">{info?.version ?? "Memuat…"}</strong></span>
    </div>
  </>;
}
