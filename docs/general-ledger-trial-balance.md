# General Ledger & Trial Balance (Phase 4)

General Ledger (Buku Besar) dan Trial Balance (Neraca Saldo) adalah dua laporan akuntansi pertama di Finora. Keduanya **hanya-baca**: dihitung saat diminta dari data jurnal Phase 3 yang sudah tercatat (bukan Draft), tanpa menyimpan saldo, tanpa tabel baru, dan tanpa pernah mengubah data. Laporan keuangan, kas & bank, piutang/hutang, penjualan/pembelian, aset tetap, penyusutan, dan periode penutupan **bukan** bagian Phase 4.

Dokumen ini menjelaskan cara perhitungan, konvensi, endpoint, ekspor CSV, dan contoh langkah demi langkah untuk pemula.

## Sumber kebenaran dan filter inklusi

Sumber kebenaran adalah `JournalEntries` + `JournalLines` dari Phase 3 (lihat `docs/general-journal.md`). Filter inklusi yang dipakai **semua** laporan Phase 4:

```sql
"JournalEntries"."Status" <> 0    -- 0 = Draft
```

| Status | Nilai | Masuk laporan? | Alasan |
|---|---|---|---|
| Draft | 0 | **Tidak** | Jurnal kerja, belum final |
| Posted | 1 | Ya | Jurnal final tercatat |
| Reversed | 2 | Ya | Baris jurnal asli tetap utuh setelah dibalik |

Konsekuensi penting (tanpa logika khusus reversal):

- Jurnal **asli** yang sudah dibalik (Reversed) **dan** jurnal **pembaliknya** (Posted) sama-sama masuk. Keduanya non-Draft, sehingga cukup satu filter `Status <> 0`.
- Karena itu pasangan asli + pembalik selalu tampil bersama: dua sisi terlihat, dan untuk pembalikan penuh saldonya **neto nol**. Tidak ada penghitungan ganda — jurnal pembalik sudah berdiri sendiri sebagai transaksi terbalik.
- Menghitung **hanya** `Status = Posted` akan menghilangkan jurnal asli (Reversed) dan hanya menyisakan reversal → saldo salah. `Status <> 0` adalah pendekatan yang dipakai dan diuji.

## Konvensi saldo (satu konvensi di semua laporan)

Saldo selalu ditampilkan sebagai **saldo normal**: nilai positif berada di sisi normal akun.

| Tipe akun | Saldo normal | Rumus saldo |
|---|---|---|
| Asset, Beban | Debit | Debit − Kredit |
| Liabilitas, Ekuitas, Pendapatan | Kredit | Kredit − Debit |

- **Saldo berjalan / saldo akhir** = saldo awal + mutasi signed (sisi normal).
- **Saldo negatif = saldo abnormal** (mis. utang yang berubah jadi debit). Saldo abnormal **tetap ditampilkan pada sisi lawan** dengan nilai absolut — tidak pernah disembunyikan, di-drop, atau dipaksa ke sisi normal.
- Konvensi ini dipakai konsisten di daftar akun, transaksi per akun, maupun Trial Balance, sehingga angka GL dan TB tidak mungkin berbeda interpretasi.

Aturan murni ini diimplementasikan di `Finora.Domain/Rules/LedgerRules.cs` (`SignedBalance`, `ClosingBalance`, `NextRunningBalance`, `PresentationColumns`, `ValidateRange`, `FormatRangeLabel`) tanpa akses database sehingga teruji unit.

## Perhitungan General Ledger

### Daftar akun (`GET /general-ledger/accounts`)

Satu baris per akun (termasuk akun induk — akun induk selalu menampilkan mutasi nol karena jurnal hanya menempel pada akun transaksional):

- **Saldo awal** = mutasi seluruh baris **non-Draft** (bukan Draft) **sebelum** `startDate` untuk akun itu (bila tidak ada `startDate`, berarti sejak awal → 0 bila memang belum ada riwayat).
- **Total debit / total kredit** = mutasi akun itu **di dalam** rentang (`SUM` per akun di database).
- **Saldo akhir** = saldo awal + mutasi signed.
- **Jumlah transaksi** = jumlah baris jurnal akun itu di dalam rentang.
- `totalDebit`/`totalCredit`/`difference` pada response adalah total **seluruh akun** pada rentang (mengabaikan pencarian akun), sehingga `difference == 0` selalu menjadi cek integritas data yang valid (jurnal seimbang = debit global = kredit global).

### Mutasi transaksi per akun (`GET /general-ledger/accounts/{id}/transactions`)

Kolom: `Tanggal | No. Jurnal | Deskripsi | Debit | Kredit | Saldo`, satu baris per **baris jurnal** akun itu.

- **Saldo awal** = mutasi akun itu yang **non-Draft** **sebelum** `startDate` (selalu berbasis tanggal; pencarian tidak memengaruhi saldo awal).
- **Saldo berjalan** per baris = saldo akun setelah baris tersebut, **secara kronologis**.
- **Saldo akhir** = saldo awal + mutasi signed pada rentang.
- Kartu ringkasan (saldo awal / total debit / total kredit / saldo akhir) mengikuti filter yang aktif; pencarian menyaring baris yang dihitung.

**Urutan deterministik** (§5.5): `JournalDate → JournalNumber → LineNumber`. `LineNumber` unik per jurnal sehingga tidak perlu tie-breaker. Sort `date` (default, menaik) atau `-date` (menurun).

**Saldo berjalan pada halaman mana pun**: sebelum menyusun halaman, layanan mengagregasi mutasi semua baris yang urutannya **sebelum** baris pertama halaman, lalu:

```
running = saldo awal + mutasi sebelum baris pertama halaman
```

- Urutan **menaik**: berjalan maju, setiap baris menambah mutasinya (`running + signed`).
- Urutan **menurun**: baris pertama (terbaru) menambah mutasinya → menunjukkan saldo akhir; baris berikutnya (lebih tua) **mengurangi** mutasi baris sebelumnya (`running − signed`) → setiap baris tetap menampilkan saldo kronologis setelah baris itu.

Jadi kolom `Saldo` selalu bermakna di kedua arah sort dan di halaman mana pun (bukan akumulasi halaman).

### Filter tampilan transaksi

- `search` → cocok di `JournalNumber`, deskripsi jurnal, `ReferenceNumber`, atau deskripsi baris (case-insensitive, `Contains`).
- `journalNumber` / `referenceNumber` → filter khusus (prefix-free `Contains`).
- Filter tanggal **tidak pernah** mengubah status jurnal; hanya membatasi baris mana yang masuk.

## Perhitungan Trial Balance

Trial Balance menampilkan **satu baris per akun transaksional** (tanpa akun induk, tanpa pagination — jumlah baris dibatasi ukuran COA), urut `AccountCode`.

Untuk setiap akun pada rentang laporan:

1. Hitung `Debit` dan `Kredit` total mutasi akun (non-Draft saja, di dalam rentang).
2. `signed = SignedBalance(saldo normal, debit, kredit)` — lihat konvensi di atas.
3. **Penempatan kolom** (`PresentationColumns`):
   - `signed ≥ 0` → masuk kolom sisi normal (akun Debit-normal → kolom Debit; Credit-normal → kolom Kredit).
   - `signed < 0` (abnormal) → masuk **kolom sisi lawan** dengan nilai absolut — tidak pernah disembunyikan.
4. `totalDebit` / `totalCredit` = jumlah kedua kolom; `difference = totalDebit − totalCredit`; `isBalanced = (difference == 0)`.
5. **Akun tanpa saldo** (`signed == 0`): tidak ditampilkan secara default; centang `includeZeroBalance=true` untuk menampilkan. `accountCount` = jumlah baris yang ditampilkan; `zeroBalanceCount` = jumlah akun tanpa saldo pada hasil filter `accountType`.

**Tidak pernah menyeimbangkan otomatis** (§6.4): bila `difference ≠ 0`, laporan **menampilkan selisih** dan memunculkan peringatan integritas. Tidak ada entri penyesuaian, tidak ada pembulatan, tidak ada penyuntingan jurnal — perbaikan data adalah tanggung jawab pengguna. Status "Seimbang" hanya ditampilkan bila selisihnya benar-benar 0.

Trial Balance bersifat **kumulatif "hingga tanggal"** secara default (lihat bagian rentang), sehingga selalu sejalan dengan saldo akhir GL pada tanggal yang sama karena keduanya memakai agregasi dan konvensi yang sama.

## Filter tanggal dan periode fiskal

Aturan rentang (§7), diimplementasikan di `ResolveLedgerRangeAsync` / `ResolveTrialBalanceRangeAsync`:

| Parameter | General Ledger | Trial Balance |
|---|---|---|
| `startDate`, `endDate` | Mengisi kedua sisi bila diisi eksplisit | `endDate` = tanggal laporan (kumulatif "hingga"); `startDate` eksplisit membatasi sisi awal sehingga saldo menjadi saldo mutasi dalam rentang |
| `asOfDate` | — | Alias `endDate` (`endDate` menang bila keduanya diisi) |
| `fiscalPeriodId` | Mengisi **kedua** sisi rentang yang kosong: transaksi di dalam periode, saldo awal sebelum periode | Mengisi **hanya** `endDate` (akhir periode); tidak memotong saldo sebelum periode |
| `startDate > endDate` | 400 `Tanggal awal tidak boleh lebih besar dari tanggal akhir.` | sama |

- Tidak ada asumsi tahun buku Jan–Desember; rentang tanggal bebas dan periode fiskal apa pun (dari Phase 2) bisa dipakai.
- `fiscalPeriodId` tidak ditemukan → 400 `Periode fiskal tidak ditemukan.`
- Label rentang (`period.label`) dihitung `FormatRangeLabel`: `Semua tanggal`, `Hingga {tanggal}`, `Sejak {tanggal}`, atau `{mulai} s/d {akhir}`; frontend menambahkan ` · {nama periode}` bila memakai `fiscalPeriodId`.
- Tanggal hanya membatasi **baris mana yang dihitung** — tidak pernah mengubah status jurnal.

## Endpoint dan bentuk respons

Semua endpoint Phase 4 adalah **GET** di bawah `/api/v1`, policy `Authenticated` (Administrator, Accountant, Viewer boleh membaca), tanpa CSRF (tidak ada tulisan), dan memakai envelope standar `{ success, message, data, errors }`.

### General Ledger — `/api/v1/general-ledger`

| Path | Parameter | Data `items` | Metadata |
|---|---|---|---|
| `/accounts` | `startDate`, `endDate`, `fiscalPeriodId`, `search`, `page` (default 1), `pageSize` (default 20, maks 100), `sort` (`code`/`name`/`type`, awalan `-` = menurun) | `LedgerAccountDto` | `total`, `page`, `pageSize`, `period`, `totalDebit`, `totalCredit`, `difference` (global) |
| `/accounts/{id}` | — | — (bukan list) | `LedgerAccountInfoDto` |
| `/accounts/{id}/transactions` | `startDate`, `endDate`, `fiscalPeriodId`, `search`, `journalNumber`, `referenceNumber`, `page`, `pageSize`, `sort` (`date`/`-date`) | `LedgerTransactionDto` | `total`, `page`, `pageSize`, `account`, `period`, `openingBalance`, `totalDebit`, `totalCredit`, `difference`, `closingBalance` |
| `/accounts/{id}/summary` | `startDate`, `endDate`, `fiscalPeriodId` | — | `LedgerSummaryDto` (account + saldo awal/mutasi/selisih/saldo akhir/jumlah + period) |
| `/accounts/{id}/transactions/export` | sama dengan `transactions` | CSV | — |

Bentuk baris (camelCase JSON):

```jsonc
// GET /api/v1/general-ledger/accounts/…/transactions
{
  "success": true,
  "message": "Mutasi transaksi General Ledger.",
  "data": {
    "items": [
      {
        "journalId": "…", "journalLineId": "…",
        "journalDate": "2026-11-28", "journalNumber": "JV-2026-000001",
        "description": "E2E Phase 4 laporan", "referenceNumber": null,
        "lineDescription": null,
        "debit": 1500000, "credit": 0,
        "runningBalance": 1500000, "status": "Posted", "lineNumber": 1
      }
      // …urutan JournalDate → JournalNumber → LineNumber
    ],
    "total": 3, "page": 1, "pageSize": 20,
    "account": { "id": "…", "accountCode": "1-1100", "accountName": "Kas",
                 "accountType": "Asset", "normalBalance": "Debit",
                 "isActive": true, "isHeader": false },
    "period": { "startDate": null, "endDate": null, "fiscalPeriodId": null,
                "fiscalPeriodName": null, "label": "Semua tanggal" },
    "openingBalance": 0, "totalDebit": 3500000, "totalCredit": 2000000,
    "difference": 1500000, "closingBalance": 1500000
  },
  "errors": null
}
```

Tidak ada endpoint transaksi tanpa pagination (tidak ada dump tanpa batas); `pageSize` di-clamp 1–100, `page` minimal 1.

### Trial Balance — `/api/v1/trial-balance`

| Path | Parameter | Data |
|---|---|---|
| `/trial-balance` (root) | `startDate`, `endDate`, `asOfDate`, `fiscalPeriodId`, `accountType` (`Asset`/`Liability`/`Equity`/`Revenue`/`Expense`), `includeZeroBalance` (default `false`) | `items[]` + `totalDebit`, `totalCredit`, `difference`, `isBalanced`, `accountCount`, `zeroBalanceCount`, `period`, `includeZeroBalance`, `accountType` |
| `/summary` | sama | `TrialBalanceSummaryDto` (tanpa baris) |
| `/export` | sama | CSV |

```jsonc
// GET /api/v1/trial-balance?endDate=2026-11-30
{
  "success": true,
  "message": "Trial Balance.",
  "data": {
    "items": [
      { "accountId": "…", "accountCode": "1-1100", "accountName": "Kas",
        "accountType": "Asset", "normalBalance": "Debit",
        "debitBalance": 1500000, "creditBalance": 0, "signedBalance": 1500000 },
      { "accountId": "…", "accountCode": "4-1000", "accountName": "Pendapatan Usaha",
        "accountType": "Revenue", "normalBalance": "Credit",
        "debitBalance": 0, "creditBalance": 1500000, "signedBalance": 1500000 }
      // …urut AccountCode; akun tanpa saldo tidak ada bila includeZeroBalance=false
    ],
    "totalDebit": 1500000, "totalCredit": 1500000,
    "difference": 0, "isBalanced": true,
    "accountCount": 2, "zeroBalanceCount": 18,
    "period": { "startDate": null, "endDate": "2026-11-30", "fiscalPeriodId": null,
                "fiscalPeriodName": null, "label": "Hingga 2026-11-30" },
    "includeZeroBalance": false, "accountType": null
  },
  "errors": null
}
```

Kesalahan konsisten dengan fase sebelumnya: `400` validasi rentang/enum/periode (message standar), `401` anonim, `404` akun tidak ditemukan (`Akun tidak ditemukan.`).

## Ekspor CSV

Ekspor memakai **filter yang sama** dengan tampilan, mengikuti otorisasi `Authenticated`, dan tidak pernah menghasilkan data dummy.

| | General Ledger | Trial Balance |
|---|---|---|
| Path | `/general-ledger/accounts/{id}/transactions/export` | `/trial-balance/export` |
| Isi | Header + baris **Saldo Awal** + seluruh mutasi + (bila terpotong) catatan + baris **Saldo Akhir** + baris Rentang/Periode | Header + satu baris per akun + baris `TOTAL` + baris `Selisih` + baris meta (Rentang, Periode, Akun ditampilkan, Tanpa saldo) |
| Kolom | `Tanggal, No. Jurnal, Deskripsi, No. Referensi, Deskripsi Baris, Debit, Kredit, Saldo Berjalan, Status, ID Jurnal` | `Kode Akun, Nama Akun, Tipe Akun, Saldo Normal, Debit, Kredit` |
| Batas | Maks 10.000 baris (tanpa pagination); bila lebih → baris `Dipotong: menampilkan …` | Tanpa batas khusus (satu baris per akun) |
| Nama file | `general-ledger_{kode}_{startDate\|awal}_{endDate\|akhir}.csv` → mis. `general-ledger_1-1100_awal_akhir.csv` | `trial-balance_{startDate\|awal}_{endDate\|akhir}.csv` → mis. `trial-balance_awal_akhir.csv` |

Konvensi teknis (`Finora.API/Endpoints/ReportCsv.cs`): escaping RFC 4180, angka **invariant** (titik desimal, tanpa pemisah ribuan — `1500000`), **UTF-8 dengan BOM** agar kompatibel spreadsheet, nama file disanitasi (hanya huruf/angka/dash/underscore), `Content-Disposition` diekspos lewat CORS agar browser bisa membaca nama file otoritatif. CSV **hanya menampilkan** — tidak pernah menghitung ulang dengan logika berbeda dari API.

## Otorisasi

- Semua endpoint laporan memakai policy **`Authenticated`**: Administrator, Accountant, dan Viewer sama-sama **boleh membaca** laporan.
- Permintaan anonim mendapat **401** (dan frontend mengalihkan ke halaman login).
- Semua endpoint Phase 4 adalah **GET dan read-only**: tidak ada endpoint yang membuat/mengubah/menghapus jurnal atau data lain, tidak ada CSRF yang diperlukan, dan tidak ada endpoint yang memodifikasi database untuk "menyeimbangkan" laporan.
- Frontend tidak menyembunyikan apa pun berdasarkan role untuk laporan (semua role boleh melihat), dan tidak ada kontrol tulis sama sekali di halaman laporan.

## Contoh perhitungan (langkah demi langkah)

Data contoh (hasil bootstrapping COA + periode 2026 lewat UI, lalu tiga jurnal pada 2026-11-28):

| No. Jurnal | Status | Isi |
|---|---|---|
| JV-2026-000001 (`E2E Phase 4 laporan`) | Posted | Kas (1-1100) Debit 1.500.000 / Pendapatan Usaha (4-1000) Kredit 1.500.000 |
| JV-2026-000002 (`E2E Phase 4 balik`) | Reversed | Kas Debit 2.000.000 / Pendapatan Usaha Kredit 2.000.000 |
| JV-2026-000003 (`Reversal dari JV-2026-000002: …`) | Posted | Kas Kredit 2.000.000 / Pendapatan Usaha Debit 2.000.000 |
| JV-2026-000004 (`E2E Phase 4 draft`) | **Draft** | Kas 500.000 / 500.000 — **tidak ikut laporan** |

### Contoh 1 — Buku Besar akun Kas (tanpa filter tanggal)

1. Filter inklusi: ketiga jurnal non-Draft masuk; Draft JV-2026-000004 keluar.
2. Saldo awal = 0 (tanpa `startDate` berarti tidak ada baris "sebelum").
3. Urut kronologis (semua tanggal sama → `JournalNumber`): JV-2026-000001 → JV-2026-000002 → JV-2026-000003.

| Tanggal | No. Jurnal | Deskripsi | Debit | Kredit | Saldo |
|---|---|---|---|---|---|
| 2026-11-28 | JV-2026-000001 | E2E Phase 4 laporan | 1.500.000 | – | **1.500.000** |
| 2026-11-28 | JV-2026-000002 | E2E Phase 4 balik | 2.000.000 | – | **3.500.000** |
| 2026-11-28 | JV-2026-000003 | Reversal dari JV-2026-000002 | – | 2.000.000 | **1.500.000** |

Kartu ringkasan: Saldo awal `Rp0,00` · Total debit `Rp3.500.000,00` · Total kredit `Rp2.000.000,00` · Saldo akhir `Rp1.500.000,00` (= 0 + 3.500.000 − 2.000.000). Jurnal pembalik **terlihat** dan menetralkan B — bukan disembunyikan.

### Contoh 2 — Saldo awal dengan tanggal mulai di masa depan

`startDate = 2027-01-01` (tanpa `endDate`):

- Mutasi **di dalam** rentang = 0 baris → tabel menampilkan `Belum ada transaksi pada rentang ini.`
- Saldo awal = **semua** baris Posted **sebelum** 2027-01-01 = 1.500.000 (A + B − reversal; Draft tetap keluar).
- Kartu: Saldo awal `Rp1.500.000,00`, mutasi nol, Saldo akhir `Rp1.500.000,00`.

Inti aturannya: **tanggal mulai tidak membuang riwayat** — riwayat sebelum tanggal masuk sebagai saldo awal.

### Contoh 3 — Trial Balance hingga 2026-11-30

1. Akun transaksional non-header (20 akun), urut kode.
2. Per akun, hitung signed lalu tempatkan kolom:
   - **1-1100 Kas** (Debit-normal): signed = (1.500.000 + 2.000.000) − 2.000.000 = **+1.500.000** → kolom **Debit** `Rp1.500.000,00`.
   - **4-1000 Pendapatan Usaha** (Kredit-normal): kredit = 1.500.000 + 2.000.000 = 3.500.000, debit = 2.000.000 (reversal) → signed = 3.500.000 − 2.000.000 = **+1.500.000** → kolom **Kredit** `Rp1.500.000,00`.
   - 18 akun lain = 0 → tidak tampil (centang `Tampilkan akun tanpa saldo` untuk melihatnya).
3. TOTAL Debit `Rp1.500.000,00` = TOTAL Kredit `Rp1.500.000,00` → selisih `Rp0,00` → banner **"Seimbang — total debit sama dengan total kredit."**
4. JV-2026-000004 (Draft) tidak ikut. (Kalau ikut pun TB tetap seimbang — 500.000/500.000 — tapi angkanya salah, karena itu Draft selalu dikeluarkan.)

`2026-11-30` dipilih sebagai tanggal laporan karena semua mutasi terjadi di November 2026; pada `Hingga …` tanpa `startDate` saldo bersifat kumulatif sejak awal.

### Contoh 4 — Saldo abnormal (tidak pernah disembunyikan)

Misal akun **2-1100 Utang Usaha** (Kredit-normal) pada suatu rentang hanya punya mutasi Debit 400.000:

1. signed = 0 − 400.000 = **−400.000** (negatif → abnormal).
2. Karena negatif, TB menempatkannya di **kolom Debit** senilai `Rp400.000,00` (sisi lawan, nilai absolut) — **bukan** di kolom Kredit dengan nilai −400.000, dan **bukan** dihapus.
3. Nilai itu tetap ikut dihitung ke `totalDebit`, sehingga selisih yang jujur terlihat.

### Contoh 5 — Data tidak seimbang (§6.4, tanpa auto-balance)

Sisipkan langsung di database sebuah jurnal `JV-2026-999999` berstatus Posted dengan `TotalDebit = TotalCredit = 1.000` (memenuhi `CHECK` di level jurnal) tetapi **barisnya** tidak seimbang: Kas Debit **1.500** dan Utang Usaha Kredit **1.000**.

1. Laporan membaca **baris** (`JournalLines`): totalDebit = 1.500.000 + 1.500 = **1.501.500**, totalCredit = 1.500.000 + 1.000 = **1.501.000**.
2. `difference = 500` → status `isBalanced = false`.
3. UI menampilkan peringatan `role="alert"`: **"TIDAK SEIMBANG — selisih Rp500,00. Periksa integritas data jurnal; …"** dan baris footer `Rp500,00 · TIDAK SEIMBANG`. Status "Seimbang" **tidak** ditampilkan sama sekali.
4. Tidak ada entri penyesuaian yang dibuat, tidak ada jurnal yang diedit, jumlah jurnal tetap 5. Perbaikan sepenuhnya di tangan pengguna.

## Frontend

Dua rute baru di bawah shell login yang sudah ada (tipe DTO di `apps/web/src/components/ledger/ledger-types.ts`, selalu mengikuti `ReportContracts.cs`):

### `/accounting/general-ledger` (`general-ledger.tsx`)

- **Mode daftar akun**: tabel `Kode | Nama | Saldo awal | Debit | Kredit | Saldo akhir`, kartu total global dengan indikator `selisih Rp0,00 (seimbang)`, pencarian akun, pagination (`{n} akun · Halaman {x} dari {y}`), sort kode/nama/tipe. Klik baris / pilih akun dari combobox → mode transaksi (state di URL `?accountId=…`).
- **Mode transaksi per akun**: kartu `Saldo awal | Total debit | Total kredit | Saldo akhir`, tabel `Tanggal | No. Jurnal | Deskripsi | Debit | Kredit | Saldo` dengan saldo berjalan, filter tanggal + periode, pencarian, sort (`Tanggal ↑/↓`), pagination (`{n} baris · Halaman {x} dari {y}`), dan **tautan baris ke detail jurnal** (`/accounting/general-journal/{journalId}`) — kembali mempertahankan `accountId`.
- Tombol **Ekspor CSV** hanya di mode transaksi (memakai filter yang sedang aktif).

### `/accounting/trial-balance` (`trial-balance.tsx`)

- Filter: rentang tanggal (mulai/akhir), tanggal laporan, periode fiskal, tipe akun, centang **Tampilkan akun tanpa saldo**.
- Tabel `Kode | Nama | Debit | Kredit` + baris `TOTAL`, ringkasan `{n} akun ditampilkan · {m} akun tanpa saldo`, label `Periode laporan: …`, dan status keseimbangan: banner hijau **"Seimbang — total debit sama dengan total kredit."** hanya bila selisih = 0; bila tidak, banner `role="alert"` merah **"TIDAK SEIMBANG — selisih Rp…"**.
- Klik baris akun → drill-down ke General Ledger akun itu (`/accounting/general-ledger?accountId=…`).

Kualitas yang dijaga di kedua halaman:

- **Tanpa data hardcoded** — semua dari API; format Rupiah `rupiah()` (contoh `Rp1.500.000,00`) konsisten dengan laporan lain.
- **State loading / kosong / error** yang jelas (`Belum ada transaksi pada rentang ini.`, `Tidak ada akun yang cocok dengan filter.`, `Tidak ada data Trial Balance.`, pesan gagal memuat).
- **Validasi filter** di sisi klien: rentang terbalik menampilkan peringatan amber `Tanggal mulai tidak boleh lebih besar dari tanggal akhir.` tanpa memicu permintaan (dan tanpa duplikasi pesan error merah), konsisten dengan pesan 400 backend.
- **Guard respons basi**: penghitung `requestIdRef` memastikan hanya respons terakhir yang diterapkan — perpindahan filter cepat tidak pernah menampilkan data lama.
- **Tabel aksesibel** (`scope="col"` pada header), responsif, dan tetap memakai design system yang ada.

## Pengujian

Ringkasan (detail di `docs/TESTING.md`):

- **Unit** (`LedgerRulesTests`): matematika saldo Debit-normal/Kredit-normal, saldo abnormal, langkah saldo berjalan, validasi rentang, label rentang deterministik.
- **Integrasi** (`Phase4GeneralLedgerTests`): saldo awal/mutasi/akhir per akun; urutan deterministik + sort menurun; Draft keluar, Posted masuk; pasangan reversal **dua-duanya** terhitung (neto nol, tanpa double counting); filter tanggal & periode (GL mengisi dua sisi, TB hanya sisi akhir); saldo normal + abnormal; akun tanpa saldo dan `includeZeroBalance`; filter `accountType`; totals/selisih TB seimbang **dan** tidak seimbang (jurnal rusak disisipkan via SQL: `difference` dilaporkan, tidak ada auto-balance, jumlah jurnal tidak berubah); presisi decimal; otorisasi (tiga role baca, anonim 401, tidak ada endpoint tulis); validasi filter 400; referensi drill-down; ekspor CSV (BOM, header, angka invariant, nama file); ledger kosong; pagination.
- **End-to-end** (headless Chrome): **96/96 pemeriksaan lolos** — daftar akun (paginasi, pencarian, peringatan rentang, label periode, `selisih Rp0,00`), Kas transaksi (kartu, saldo berjalan, sort, pencarian, kondisi kosong, saldo awal rentang masa depan, tautan jurnal), ekspor CSV GL (nama file + BOM + baris Saldo Awal/Akhir), TB (baris/totals/`Seimbang`, `includeZeroBalance`, filter tipe, label periode), ekspor CSV TB, drill-down TB → GL, Viewer read-only, anonim 401 + redirect, dan data rusak → `TIDAK SEIMBANG — selisih Rp500,00` tanpa auto-balance.

Performa: semua agregasi lewat SQL (`SUM`/`GROUP BY`/`COUNT` dengan predikat rentang) — tanpa N+1, tanpa menarik seluruh baris ke memori; `decimal` di mana-mana; GL dan TB memakai **satu** layanan perhitungan bersama (`AccountingReportService`) sehingga keduanya mustahil berbeda angka; tidak ada saldo tersimpan dan tidak ada lapisan cache (tanpa invalidasi).

## Di luar ruang lingkup

Phase 4 **tidak** mencakup: laporan keuangan (neraca, laba rugi, arus kas), modul kas & bank, piutang/hutang, penjualan/pembelian, aset tetap & penyusutan, periode penutupan (closing), dan dashboard lanjutan. Perubahan pada data Phase 0–3 tidak diperlukan untuk laporan ini. Fase berikutnya memerlukan persetujuan eksplisit pengguna.
