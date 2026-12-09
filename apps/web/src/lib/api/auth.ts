const apiBaseUrl = (process.env.NEXT_PUBLIC_API_BASE_URL ?? "http://localhost:5100").replace(/\/$/, "");

type Envelope<T> = { success: boolean; message: string; data: T | null; errors?: unknown };
export type SessionUser = { id: string; fullName: string; email: string; roles: string[]; isActive: boolean };

async function csrfToken(): Promise<string> {
  const response = await fetch(`${apiBaseUrl}/api/v1/auth/csrf`, { credentials: "include", cache: "no-store" });
  const body = (await response.json()) as Envelope<{ token: string }>;
  if (!response.ok || !body.data?.token) throw new Error("Tidak dapat memulai sesi aman.");
  return body.data.token;
}

async function mutate<T>(path: string, payload?: unknown, includeBody = true): Promise<T> {
  const token = await csrfToken();
  const response = await fetch(`${apiBaseUrl}${path}`, {
    method: "POST", credentials: "include", cache: "no-store",
    headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": token },
    ...(!includeBody || payload === undefined ? {} : { body: JSON.stringify(payload) }),
  });
  const body = (await response.json()) as Envelope<T>;
  if (!response.ok || !body.success || body.data === null) throw new Error(body.message || `Permintaan gagal (${response.status}).`);
  return body.data;
}

export const authApi = {
  login: (email: string, password: string) => mutate<SessionUser>("/api/v1/auth/login", { email, password }),
  logout: () => mutate<{ status: string }>("/api/v1/auth/logout", undefined, false),
  async me(): Promise<SessionUser | null> {
    const response = await fetch(`${apiBaseUrl}/api/v1/auth/me`, { credentials: "include", cache: "no-store" });
    if (response.status === 401) return null;
    const body = (await response.json()) as Envelope<SessionUser>;
    if (!response.ok || !body.data) throw new Error(body.message || "Gagal memeriksa sesi.");
    return body.data;
  },
};

export class ApiError extends Error {
  constructor(message: string, readonly status: number) {
    super(message);
    this.name = "ApiError";
  }
}

async function requestEnvelope<T>(path: string, options: { method?: "GET" | "POST" | "PUT" | "PATCH" | "DELETE"; body?: unknown } = {}): Promise<{ envelope: Envelope<T>; status: number }> {
  const method = options.method ?? "GET";
  const headers: Record<string, string> = {};
  if (options.body !== undefined) headers["Content-Type"] = "application/json";
  if (method !== "GET") headers["X-CSRF-TOKEN"] = await csrfToken();
  const response = await fetch(`${apiBaseUrl}/api/v1/${path}`, {
    method, credentials: "include", cache: "no-store", headers,
    ...(options.body === undefined ? {} : { body: JSON.stringify(options.body) }),
  });
  const text = await response.text();
  let envelope: Envelope<T> | null = null;
  try { envelope = JSON.parse(text) as Envelope<T>; } catch { envelope = null; }
  if (response.status === 401) throw new ApiError("Sesi berakhir. Silakan masuk kembali.", 401);
  if (response.status === 403) throw new ApiError("Anda tidak memiliki izin untuk melakukan aksi ini.", 403);
  if (!response.ok) throw new ApiError(envelope?.message || `Permintaan gagal (${response.status}).`, response.status);
  if (!envelope || !envelope.success) throw new ApiError(envelope?.message || "Permintaan gagal.", response.status);
  return { envelope, status: response.status };
}

export async function adminApi<T>(path: string, options: { method?: "GET" | "POST" | "PUT" | "PATCH" | "DELETE"; body?: unknown } = {}): Promise<T> {
  const { envelope, status } = await requestEnvelope<T>(path, options);
  if (envelope.data === null) throw new ApiError(envelope.message || "Permintaan gagal.", status);
  return envelope.data;
}

/**
 * Seperti adminApi, tetapi untuk endpoint sukses yang mengembalikan data:null
 * (mis. pembaruan tanpa perubahan atau penyelesaian rekonsiliasi). Mengembalikan
 * pesan dari envelope sehingga panel dapat menampilkannya sebagai pemberitahuan.
 */
export async function adminApiMessage(path: string, options: { method?: "GET" | "POST" | "PUT" | "PATCH" | "DELETE"; body?: unknown } = {}): Promise<string> {
  const { envelope } = await requestEnvelope(path, options);
  return envelope.message;
}

export const accountingApi = adminApi;
export const journalApi = adminApi;
