import type { ApiEnvelope, HealthStatus, SystemInfo } from "@/types/api";

const apiBaseUrl = (process.env.NEXT_PUBLIC_API_BASE_URL ?? "http://localhost:5100").replace(/\/$/, "");

async function request<T>(path: string, signal?: AbortSignal): Promise<T> {
  const response = await fetch(`${apiBaseUrl}${path}`, { cache: "no-store", signal });
  const body = (await response.json()) as ApiEnvelope<T>;
  if (!response.ok || !body.success || body.data === null) {
    throw new Error(body.message || `API request failed (${response.status})`);
  }
  return body.data;
}

export const finoraApi = {
  health: (signal?: AbortSignal) => request<HealthStatus>("/api/health", signal),
  databaseHealth: (signal?: AbortSignal) => request<HealthStatus>("/api/health/database", signal),
  systemInfo: (signal?: AbortSignal) => request<SystemInfo>("/api/v1/system/info", signal),
};
