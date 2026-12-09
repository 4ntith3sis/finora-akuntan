// Pengunduh CSV laporan Phase 4: mengambil lampiran CSV dari API dengan sesi (credentials),
// lalu menyimpannya sebagai berkas. Nama berkas memakai pola yang sama dengan backend.
const apiBaseUrl = (process.env.NEXT_PUBLIC_API_BASE_URL ?? "http://localhost:5100").replace(/\/$/, "");

type Envelope = { success?: boolean; message?: string };

/** Unduh CSV dari path API (tanpa prefix /api/v1) dengan filter pada query string. */
export async function downloadCsv(apiPath: string, fallbackFileName: string): Promise<void> {
  const response = await fetch(`${apiBaseUrl}/api/v1/${apiPath}`, { credentials: "include", cache: "no-store" });
  if (!response.ok) {
    let message = `Permintaan gagal (${response.status}).`;
    try {
      const body = (await response.json()) as Envelope;
      if (body.message) message = body.message;
    } catch { /* respons bukan JSON — pakai pesan default */ }
    throw new Error(message);
  }
  const blob = await response.blob();
  const disposition = response.headers.get("content-disposition") ?? "";
  const match = /filename="?([^";]+)"?/i.exec(disposition);
  const fileName = match?.[1] ?? fallbackFileName;
  const url = URL.createObjectURL(blob);
  const anchor = document.createElement("a");
  anchor.href = url;
  anchor.download = fileName;
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  URL.revokeObjectURL(url);
}
