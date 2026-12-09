# General Journal (Phase 3)

Jurnal umum adalah satu-satunya sumber entri akuntansi pada Finora. Phase 3 mengimplementasikan siklus hidup Draft → Posted → Dibalik (reversal), penomoran JV yang aman konkurensi, posting dengan validasi penuh, audit, otorisasi, dan antarmuka web. General Ledger, Trial Balance, laporan keuangan, serta modul transaksi lain **bukan** bagian Phase 3.

## Siklus hidup status

| Status | Nilai | Arti | Dapat diubah | Dapat dihapus | Mempengaruhi |
|---|---|---|---|---|---|
| Draft | 0 | Jurnal kerja, belum final | Ya (seluruh field + baris) | Ya (hapus permanen) | Tidak ada (tidak masuk GL) |
| Posted | 1 | Jurnal final tercatat | Tidak (immutable) | Tidak | Menjadi dasar GL Phase 4 |
| Reversed | 2 | Jurnal asli sudah dibalik | Tidak | Tidak | Baris asli tetap utuh; metadatat ReversedAt/ReversedBy diisi |

Aturan mutlak:

- Draft boleh diedit dan dihapus permanen; nomor jurnal **tetap** selama edit Draft.
- Posted tidak pernah kembali menjadi Draft (tidak ada konversi Posted → Draft).
- Reversal hanya bisa dilakukan pada Posted; satu jurnal asli maksimal satu reversal (unique index parsial).
- Jurnal reversal dibuat **langsung berstatus Posted** dengan nilai debit/credit bertukar, `ReversalOfJournalId` menunjuk jurnal asli.
- Jurnal asli tetap tersimpan (tidak dihapus) dengan status Reversed.

## Penomoran

- Format: `JV-{tahun}-{urut6digit}` contoh `JV-2026-000012`, tahun = tahun kalender `JournalDate`.
- Dihasilkan **backend saja**; frontend hanya menampilkan pratinjau `GET /api/v1/journals/next-number`.
- Counter per tahun disimpan di tabel `JournalSequences` (PK `Year`, `LastNumber`), dialokasikan di dalam transaksi pembuatan Draft (`INSERT ... ON CONFLICT DO NOTHING` lalu `UPDATE LastNumber + 1`), sehingga aman dari balapan konkurensi.
- Edit Draft **mempertahankan** nomor; reversal memakai nomor baru (dialokasikan saat pembuatan jurnal reversal).
- Nomor bersifat **unik global** (unique index) dan boleh melompat (gap) jika transaksi pembatalan — gap diizinkan dan bukan cacat.

## Skema database (migrasi `20261125075912_AddGeneralJournal`)

Tabel baru (additive penuh; tidak ada perubahan tabel lama):

### `JournalEntries`

Kolom utama: `Id` UUID PK, `JournalNumber` varchar(32) unique, `JournalDate` date, `Description` varchar(500), `ReferenceNumber` varchar(100)?, `Status` int (0/1/2), `TotalDebit`/`TotalCredit` numeric(20,2), `FiscalPeriodId` UUID NOT NULL, `CreatedBy`/`PostedBy`/`ReversedBy` UUID? → AspNetUsers, `PostedAt`/`ReversedAt` timestamptz?, `ReversalOfJournalId` UUID? → JournalEntries (self), `CreatedAt`/`UpdatedAt` timestamptz.

Check constraints:

- `CK_JournalEntries_Status` — `Status BETWEEN 0 AND 2`
- `CK_JournalEntries_TotalsNonNegative` — `TotalDebit >= 0 AND TotalCredit >= 0`
- `CK_JournalEntries_PostedBalanced` — `Status <> 1 OR (TotalDebit > 0 AND TotalDebit = TotalCredit AND PostedAt IS NOT NULL)` (menjamin setiap Posted selalu seimbang & bertanggal posting di level database)
- `CK_JournalEntries_ReversedMetadata` — `Status <> 2 OR ReversedAt IS NOT NULL`

Index: unique `IX_JournalEntries_JournalNumber`; unique parsial `IX_JournalEntries_ReversalOfJournalId` **filter `ReversalOfJournalId IS NOT NULL`** (teknis: satu reversal per jurnal asli); non-unique pada `JournalDate`, `Status`, `FiscalPeriodId`, `CreatedBy`, `PostedBy`, `ReversedBy`.

FK: `FK_JournalEntries_FiscalPeriods_FiscalPeriodId` (Restrict), `FK_JournalEntries_JournalEntries_ReversalOfJournalId` (Restrict), tiga FK ke `AspNetUsers` (SetNull).

### `JournalLines`

Kolom: `Id` UUID PK, `JournalEntryId` (FK Cascade ke JournalEntries), `AccountId` (FK Restrict ke Accounts), `Description` varchar(500)?, `Debit`/`Credit` numeric(20,2), `LineNumber` int, `CreatedAt`/`UpdatedAt`.

Check constraints:

- `CK_JournalLines_LineNumberPositive` — `LineNumber >= 1`
- `CK_JournalLines_NonNegative` — `Debit >= 0 AND Credit >= 0`
- `CK_JournalLines_OneSide` — `(Debit > 0 AND Credit = 0) OR (Credit > 0 AND Debit = 0)` (satu baris hanya satu sisi)

Index: unique `IX_JournalLines_JournalEntryId_LineNumber` (nomor baris unik per jurnal), plus index pada `JournalEntryId` dan `AccountId`.

### `JournalSequences`

Kolom: `Year` int PK, `LastNumber` int, `UpdatedAt` timestamptz. Check `CK_JournalSequences_LastNumber` — `LastNumber >= 0`.

### Proteksi trigger (level database)

- `trg_journal_entries_protect` (BEFORE DELETE ON `JournalEntries`, fungsi `finora_protect_journal_entries`): menolak penghapusan fisik jurnal non-Draft dengan pesan Indonesia `Jurnal berstatus % tidak dapat dihapus secara fisik.` (ERRCODE 23514).
- `trg_journal_lines_protect` (BEFORE DELETE OR UPDATE ON `JournalLines`, fungsi `finora_protect_journal_lines`): menolak perubahan/penghapusan baris milik jurnal non-Draft dengan pesan `Baris jurnal berstatus % tidak dapat diubah atau dihapus.` (ERRCODE 23514).

Lapisan pertahanan ganda: service memeriksa status di aplikasi, trigger menegakkan kaidah walau ada akses SQL langsung.

## Validasi

### Saat simpan Draft (`POST`/`PUT`)

- Nomor jurnal tidak boleh diisi klien (diabaikan/ditolak); dihitung backend.
- Tanggal, deskripsi (wajib, maks 500), referensi opsional, `fiscalPeriodId` wajib valid.
- Minimal satu baris; setiap baris: akun wajib aktif **dan bukan header**, tepat satu sisi terisi (debit **atau** credit, bukan keduanya, bukan keduanya kosong), jumlah > 0.
- Jurnal Draft **boleh belum seimbang** (indikator frontend hanya menampilkan selisih, tidak pernah memperbaiki otomatis).

### Saat posting (`POST /{id}/post`)

Validasi penuh dijalankan **sebelum** ada tulisan apa pun (gagal = 400, nol perubahan):

1. Jurnal harus berstatus Draft (404 bila tidak ada; 409 bila sudah Posted/Reversed).
2. Minimal dua baris — `Jurnal yang akan diposting minimal memiliki dua baris.`
3. Total debit & credit > 0 — `Total debit dan total credit harus lebih besar dari nol.`
4. Total debit = total credit — `Total debit dan total credit harus sama. Selisih Rp{N}.`
5. Setiap baris merujuk akun aktif non-header.
6. Periode fiskal berstatus **Open** dan tanggal jurnal berada di dalam rentang periode.

Mekanisme klaim: setelah validasi lolos, transaksi melakukan UPDATE kondisional `WHERE Status = Draft AND UpdatedAt = {nilai terbaca}` yang sekaligus menulis total tervalidasi, `PostedBy`, `PostedAt`, `UpdatedAt`. Bila baris klaim = 0 (ada pihak lain memposting di antaranya), service membaca ulang → 409 konflik. `UpdatedAt` adalah token konkurensi optimistik. Menulis total tervalidasi di klaim menjamin `CK_JournalEntries_PostedBalanced` terpenuhi.

### Saat reversal (`POST /{id}/reverse`)

- Jurnal harus berstatus **Posted** (Draft → 400, sudah Reversed → 409 anti-duplikat; tidak pernah mengubah Posted → Draft).
- Tanggal reversal (default hari ini) wajib berada di periode **Open**; bila beberapa periode menampung tanggal, dipakai yang **paling sempit** (`EndDate − StartDate` terkecil).
- Satu transaksi: jurnal asli → status Reversed + isi `ReversedAt/ReversedBy`; buat jurnal reversal **baru berstatus Posted** dengan baris nilai bertukar, `ReversalOfJournalId` → asli, nomor JV baru.
- Dua baris audit ditulis: `JournalReversed` pada id jurnal asli **dan** `JournalCreated` pada id jurnal reversal.

### Penghapusan

- Hanya Draft yang dapat dihapus; hapus = penghapusan fisik (baris ikut cascade) + audit `JournalDeleted`.
- Posted/Reversed ditolak service (409) dan trigger database.

## Endpoint (`/api/v1/journals`)

Semua response memakai envelope `{ success, message, data, errors }`. Daftar **selalu terpaginasi** (default sort `-journaldate`; `pageSize` maks 100).

| Method | Path | Otorisasi | CSRF | Kode |
|---|---|---|---|---|
| GET | `` (list; `search, startDate, endDate, fiscalPeriodId, accountId, status, createdBy, page, pageSize, sort`) | Authenticated | – | 200 |
| GET | `/next-number` | Authenticated | – | 200 |
| GET | `/{id}` | Authenticated | – | 200/404 |
| POST | `` (buat Draft) | AccountingWriter | ya | 201/400/401/403/409 |
| PUT | `/{id}` (edit Draft) | AccountingWriter | ya | 200/400/401/403/404/409 |
| DELETE | `/{id}` (Draft saja) | AccountingWriter | ya | 200/401/403/404/409 |
| POST | `/{id}/post` | AccountingWriter | ya | 200/400/401/403/404/409 |
| POST | `/{id}/reverse` | AccountingWriter | ya | 200/400/401/403/404/409 |
| GET | `/{id}/audit-history` | **Administrator** | – | 200/401/403/404 |

`AccountingWriter` = `RequireRole("Administrator", "Accountant")`. Semua pesan galat berbahasa Indonesia. DTO hanya (`JournalContracts.cs`), tidak ada entity yang bocor ke respons.

## Matriks otorisasi

| Aksi | Administrator | Accountant | Viewer |
|---|---|---|---|
| Melihat daftar/detail | ✓ | ✓ | ✓ |
| Buat / ubah / hapus Draft | ✓ | ✓ | ✗ |
| Posting | ✓ | ✓ | ✗ |
| Reversal | ✓ | ✓ | ✗ |
| Riwayat audit jurnal | ✓ | ✗ | ✗ |

Backend otoritatif: pengekakan dilakukan di endpoint (bukan hanya menyembunyikan tombol di frontend).

## Audit

Aksi: `JournalCreated`, `JournalUpdated`, `JournalDeleted`, `JournalPosted`, `JournalReversed` (ditulis lewat `AuditWriter` pada tabel `AuditLogs`, append-only). Kredensial/kata sandi tidak pernah disimpan. Reversal menulis dua audit seperti dijelaskan di atas.

## Frontend

Rute di `apps/web/src/app/accounting/general-journal/`:

| Rute | Halaman | Catatan |
|---|---|---|
| `/accounting/general-journal` | Daftar (client page) | filter pencarian/tanggal/periode/akun/status/pembuat (Administrator), sort header, pagination, format Rupiah |
| `/accounting/general-journal/create` | Form buat (client page) | pratinjau nomor berikutnya, auto-pilih periode penampung ter sempit yang Open, indikator seimbang |
| `/accounting/general-journal/[id]` | Detail (Server Component + `Suspense` → `JournalDetailPageClient`) | aksi Posting/Hapus/Ubah/Balik dengan `window.confirm`, tanggal reversal inline, riwayat audit khusus Administrator |
| `/accounting/general-journal/[id]/edit` | Edit (Server Component + `Suspense` → `JournalFormPageClient`) | form sama dengan buat, terisi data, nomor tidak berubah |

Komponen di `apps/web/src/components/journal/`: `journal-types.ts` (tipe + format Rupiah/status/tanggal), `journal-list.tsx`, `journal-form.tsx`, `journal-detail.tsx`. Nav "Jurnal" tampil untuk ketiga role.

Perilaku penting:

- Indikator keseimbangan **hanya menampilkan** selisih; tidak pernah menulis ulang angka baris.
- Satu sisi per baris: mengetik debit membersihkan credit (dan sebaliknya).
- Konfirmasi `window.confirm` untuk Posting, Hapus, dan Reversal (termasuk tampilnya dialog ditangani CDP pada E2E).
- State loading/empty/error konsisten dengan modul lain; route `[id]` adalah Server Component yang membungkus client child dalam `Suspense` (wajib pada `cacheComponents` tanpa `generateStaticParams`).

## Perubahan lintas fase (cross-phase)

Perubahan pada kode yang sudah ada, terdokumentasi sesuai ketentuan scope:

1. **`tests/Finora.IntegrationTests/Phase2FoundationTests.cs`** — `InitializeAsync` kini men-truncate `JournalLines` dan `JournalEntries` **sebelum** penghapusan `FiscalPeriods`/`Accounts`/`Companies`. Sebelumnya test Phase 2 yang meninggalkan jurnal gagal dengan pelanggaran FK (PostgreSQL 23503) setelah Phase 3 memperkenalkan jurnal. Truncate hanya menyangkut data uji pada DB uji terisolasi (`finora_phase1_test`); tidak pernah menyentuh `finora_dev`.
2. **`PostJournalAsync` (JournalEndpoints)** — disusun ulang menjadi "baca + validasi penuh dulu (nol tulisan bila gagal) → transaksi klaim kondisional". Prinsipnya sama dengan spesifikasi, agar 400 tidak pernah meninggalkan tulisan parsial dan 409 menangani balapan posting.
3. **Pola penambahan baris saat edit** — baris baru memakai `db.JournalLines.AddRange(...)` (bukan `entry.Lines.Add(...)`) untuk menghindari perilaku EF Core pada generated key pada nav collection yang dapat menghasilkan UPDATE 0-baris lalu 409 keliru.
4. **`JournalForm` loading awal** — `useState(isEdit)` (dulu `!isEdit`, terbalik): mode buat pernah menampilkan "Memuat formulir jurnal…" tanpa akhir; ditemukan lewat E2E headless dan diperbaiki.

## Catatan untuk Phase 4 (General Ledger & Trial Balance)

**Status: terimplementasi — lihat `docs/general-ledger-trial-balance.md`.** Poin yang terbukti diimplementasikan:

- Jurnal berstatus **Posted maupun Reversed** dihitung dalam laporan: filter inklusi GL/TB adalah `JournalEntries.Status <> 0` (Draft = 0 dikeluarkan; Posted = 1 **dan** Reversed = 2 masuk). Karena jurnal reversal dibuat langsung Posted, pasangan asli (Reversed) + reversal (Posted) sama-sama tercatat → dua sisi terlihat dan bersih (neto nol) untuk pembalikan penuh — tanpa logika reversal khusus dan tanpa penghitungan ganda. (Catatan: menghitung **hanya** `Status = Posted` akan menghilangkan jurnal asli yang sudah dibalik dan hanya menyisakan reversal → saldo salah; `Status <> 0` adalah pendekatan setara yang dipakai.)
- `FiscalPeriodId` pada jurnal reversal adalah periode tanggal reversal (bukan periode jurnal asli).
- Total pada `JournalEntries` untuk Draft boleh belum seimbang; laporan selalu membaca data Posted/Reversed (dan baris pada level `JournalLines`).
- Laporan Phase 4 bersifat **hanya-baca** (GET saja); tidak ada tulisan apa pun ke tabel jurnal.

## Verifikasi

Rincian hasil uji (unit, integrasi, E2E headless Chrome, gate mutu) tercatat di `docs/TESTING.md`.
