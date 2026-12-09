# Cash & Bank Management (Phase 6)

Phase 6 mengelola kas dan bank: registry rekening, transaksi penerimaan/pengeluaran, transfer tiga jenis, dan rekonsiliasi bank manual — semuanya terhubung ke General Journal sebagai satu-satunya sumber kebenaran akuntansi. **Tidak ada saldo kas/bank terpisah yang disimpan**: setiap saldo dihitung dari jurnal Posted, sehingga modul ini, General Ledger, Trial Balance, dan laporan keuangan tidak dapat saling bertentangan. Ruang lingkup di luar Phase 6: AR/AP, pelanggan/pemasok, faktur, aset tetap, closing, integrasi bank API/login, serta multi-perusahaan dan multi-mata uang. Impor CSV mutasi bank **bukan** bagian Phase 6 — rekening koran dicatat manual (§9.3).

## Registry rekening (kas & bank)

Registry bersifat tipis: sebuah rekening kas/bank hanyalah **daftar COA (leaf) plus field tampilan**, bukan entitas saldo.

- `CashAccounts`: `Id`, `AccountId` (FK unik ke `Accounts`), `Description`, `IsActive`. Label ditampilkan sebagai Kode + Nama COA (join saat baca).
- `BankAccounts`: `Id`, `AccountId` (FK unik), `BankName` (≤100), `AccountName` (≤200), `BranchName`, `Description`, `IsActive`, dan `AccountNumber` (mentah, ≤34).
- **Satu COA hanya boleh terdaftar di satu registry** — create memeriksa kedua tabel sehingga sebuah akun tidak bisa menjadi kas sekaligus bank.
- **Pemetaan ulang `AccountId` hanya diizinkan selama rekening belum punya transaksi** (nol baris), agar riwayat jurnal tidak kehilangan makna.
- **Tidak ada operasi hapus** — deaktivasi adalah perubahan status (`IsActive`) sehingga riwayat tetap utuh. Mutasi registry memerlukan Administrator + CSRF.

## Nomor rekening dan masking

- Validasi input (`CashBankRules.ValidateAccountNumber`): wajib diisi, 8–34 digit angka ASCII saja.
- Masking (`MaskAccountNumber`): hanya **4 digit terakhir** yang terlihat — `9876543210` → `****3210` (≤4 digit menjadi semua bintang).
- **Nomor penuh tidak pernah keluar server**: DTO hanya membawa `AccountNumberMasked`, setiap deskripsi audit memakai mask, dan UI hanya merender mask. Nomor mentah disimpan di `BankAccounts.AccountNumber` semata-matanya untuk referensi penyimpanan.
- Angka rekening juga **tidak pernah** muncul di query URL atau pesan galat.

## Siklus hidup transaksi

```
Draft ──post──► Posted ──reverse──► Reversed
  │                 │
  └── edit/hapus    └── TIDAK BISA diubah/dihapus (409)
      (hanya Draft)     koreksi HANYA lewat reversal
```

- **Nomor transaksi dialokasikan saat pembuatan Draft**, di dalam transaksi database yang sama dengan insert baris: `{CR|CP|BR|BP|TR}-{tahun}-{urut 6 digit}` (contoh `CR-2026-000001`). Pengalokasian memakai baris `TransactionSequences (Year, Prefix) → LastNumber`, sehingga aman konkurensi; bentrok nomor dipetakan ke HTTP 409, bukan nomor ganda.
- **Edit dan hapus hanya untuk Draft.** Baris Posted mengembalikan 409 dengan pesan `Transaksi berstatus Posted tidak dapat diubah. Gunakan reversal untuk koreksi.` (serupa untuk hapus dan posting: `Hanya transaksi Draft yang dapat diposting.`) — karenanya post ulang tidak pernah bisa membuat jurnal kedua (idempoten secara struktural).
- **Posting** membangun jurnal Phase 3 (dua sisi, seimbang) dalam satu transaksi database bersama penulisan audit; posting juga menolak rekening yang tidak aktif (`Rekening bank tidak aktif. Aktifkan kembali sebelum posting.`).
- **Reversal** meng-claim baris Posted dan membangun jurnal pengimbang lewat `CashBankPosting.BuildReversalJournal` (baris ditukar, `ReversalOf` dijaga unique index Phase 3 sehingga reversal ganda selalu ditolak). Hasilnya: status `Reversed`, jurnal original tetap utuh, dan pasangan original + reversal bersifat net nol untuk semua laporan.
- Penerimaan/pengeluaran memakai pasangan `CR`/`CP` (kas) dan `BR`/`BP` (bank) dengan `CounterpartAccount` sebagai akun lawan; validasi nominal: **> 0 dan maksimal dua desimal**.

## Transfer (tiga jenis)

`BankTransferType` menutup tiga kasus: **kas → bank**, **bank → kas**, dan **antar bank**.

- Satu baris `BankTransaction` (`Type = Transfer`) membawa **kedua sisi**: `TransferSourceAccountId` dan `TransferDestinationAccountId`, dengan `BankAccountId` menunjuk rekening bank yang terlibat (tujuan untuk kas → bank, sumber untuk dua jenis lainnya).
- Sisi wajib berbeda: `Akun sumber dan tujuan harus berbeda.` (mencegah transfer ke diri sendiri).
- Transfer dibuat sebagai Draft dengan nomor `TR-…` (ketiga jenis berbagi penghitung `TR`); **Draft transfer tidak dapat diedit** — perubahan dilakukan dengan menghapus lalu membuat ulang (`Transfer Draft dihapus dengan menghapus dan membuatnya kembali.`).
- **Posting bersifat atomik**: satu jurnal dua sisi dibangun untuk kas → bank, bank → kas, atau antar bank, dan audit `BankTransferPosted` ditulis dalam `SaveChanges` yang sama. Transfer bank → bank menggerakkan kedua COA bank dalam satu jurnal — tanpa jurnal perantara dan tanpa saldo tersimpan.
- **Riwayat kas menurunkan** baris `TransferIn`/`TransferOut` dari `BankTransactions` yang menyentuh registry kas (klasifikasi: `TransferSourceAccountId` milik registry kas → `TransferOut`, selain itu → `TransferIn`) — kas tidak menyimpan baris duplikat, sehingga mutasi kas di layar selalu berasal dari data yang sama dengan jurnal.

## Integrasi jurnal — satu sumber kebenaran

- Semua saldo = agregat jurnal **Posted** (`Status <> 0`, sama dengan filter Phase 4/5) pada COA rekening terkait; tidak ada kolom saldo di tabel mana pun.
- Pembuatan Draft + nomor terjadi dalam satu transaksi database; posting membangun jurnal dalam satu transaksi database; audit selalu ikut dalam `SaveChanges` yang sama (data dan audit tidak dapat gagal setengah jalan).
- Idempotensi posting dijamin oleh guard Draft-only (409 pada upaya kedua), bukan oleh lock: tidak ada skenario di mana dua jurnal terbentuk untuk satu transaksi.
- Satu-satunya koreksi data Posted adalah **reversal** — tidak ada endpoint mengedit atau menghapus jurnal/transaksi yang sudah diposting (diawasi juga oleh trigger proteksi Phase 3 di tingkat database).

## Rekonsiliasi bank

Rekonsiliasi mencocokkan **mutasi rekening koran (statement)** dengan **mutasi modul internal** untuk satu rekening bank dan satu periode, lalu membandingkan keduanya dengan mutasi jurnal. Status: `Draft → InProgress → Completed`.

### Pembuatan

`POST /api/v1/bank/reconciliations` mencatat rekening, periode, serta **saldo awal dan saldo akhir statement** (`OpeningBalance`/`ClosingBalance`). Rekonsiliasi ganda untuk rekening + periode yang sama ditolak. Edit hanya selama belum `Completed`.

### Entri baris statement — konvensi tanda

Setiap baris diisi **tepat satu sisi** dari sudut pandang rekening koran:

- **Credit = setoran** (menambah saldo), **Debit = penarikan** (mengurangi saldo).
- Pesan validasi: `Isi salah satu sisi saja: Debit (penarikan) ATAU Credit (setoran).` dan `Nominal penarikan/setoran tidak boleh negatif.`
- Mutasi statement dihitung sebagai **Σ (Credit − Debit)** (`statementMovement`) — setoran positif, penarikan negatif.
- Konsistensi statement dijaga: `saldo awal + mutasi baris = saldo akhir` (`statementConsistent`); ketidakcocokan menjadi blokir penyelesaikan.
- Karena jurnal memakai pembukuan debit-normal (setoran = **Debit** pada COA bank), efek statement dan efek jurnal selalu **cermin**; karenanya pembandingan memakai sudut "terhadap saldo" di kedua sisi agar arahnya selalu sejajar.

### Pencocokan (match)

- Kandidat = transaksi modul pada rekening tersebut (Posted, dalam periode); baris tanpa kandidat menampilkan `Tidak ada kandidat cocok` dan select dinonaktifkan.
- Aturan `CashBankRules.ValidateMatch`: **efek baris statement (Credit − Debit) harus sama persis dengan efek transaksi internal (+ pemasukan / − pengeluaran)** — nominal **dan** arah. Tidak ada toleransi, pembulatan, atau penyesuaian otomatis; pesan kegagalan: `Nominal atau arah transaksi tidak sesuai dengan baris statement.`
- Match mencatat `MatchedTransactionId`, `MatchedBy`, `MatchedAt`; **unmatch** membatalkannya. Keduanya tercatat dalam audit (`BankTransactionMatched`/`BankTransactionUnmatched`).

### Selisih dan Variance GL

Ringkasan (`summary`) setiap rekonsiliasi memuat:

| Field | Makna |
|---|---|
| `statementOpeningBalance` / `statementClosingBalance` | Saldo awal/akhir statement yang dicatat |
| `statementMovement` | Σ (Credit − Debit) baris statement |
| `statementConsistent` | `saldo awal + mutasi = saldo akhir` |
| `internalModuleMovement` | Mutasi transaksi modul internal pada periode |
| `glMovement` | Mutasi jurnal (COA rekening) pada periode |
| `ledgerVariance` | `glMovement − internalModuleMovement` — nol berarti semua mutasi jurnal berasal dari modul |
| `difference` | `statementMovement − internalModuleMovement` — **selisih rekonsiliasi** |
| `canComplete` / `blockers` | Boleh diselesaikan + daftar penghalang |

### Blokir penyelesaikan (enam kondisi)

`POST …/complete` hanya berhasil bila semua kondisi bersih; jika tidak, respons 400 membawa daftar lengkap (UI menampilkan tombol *Selesaikan* dinonaktifkan):

1. `N baris statement belum di-match.`
2. `M transaksi internal belum di-match.`
3. `Selisih rekonsiliasi harus nol (selisih saat ini RpX).`
4. `Saldo statement tidak konsisten: saldo awal + mutasi baris ≠ saldo akhir.`
5. `Terdapat mutasi jurnal pada rekening bank di luar modul Cash & Bank (RpX). Catat melalui modul Cash & Bank atau balikkan jurnalya.` (mutasi jurnal yang bukan berasal dari modul — `ledgerVariance ≠ 0`).
6. `Ada baris statement yang cocok dengan transaksi yang sudah di-reverse atau di luar periode. Batalkan match tersebut terlebih dahulu.`

### Completed = final

Setelah penyelesaian sukses, `CompletedBy`/`CompletedAt` terisi dan rekonsiliasi menjadi **final**: setiap upaya edit, tambah/hapus baris, match, unmatch, maupun complete ulang mengembalikan **409** (`Rekonsiliasi yang sudah Completed tidak dapat diubah.` / `Rekonsiliasi sudah Completed.`). Tidak ada jalan kembali ke status terbuka.

## Otorisasi

| Aksi | Kebijakan |
|---|---|
| Semua baca (`GET`) | `Authenticated` — Administrator, Accountant, dan Viewer (Viewer read-only) |
| Mutasi registry (create/update/status) | `Administrator` + CSRF (Accountant/Viewer → 403) |
| Mutasi transaksi & rekonsiliasi | `AccountingWriter` + CSRF (Viewer → 403) |
| Tanpa sesi | 401 (body kosong dari cookie auth) |

Frontend tidak pernah merender kontrol tulis untuk Viewer, dan setiap rute membutuhkan sesi (anonim dialihkan ke `/login`).

## Audit

Whitelist `AuditWriter` bertambah **tepat 22 aksi** Phase 6, semuanya ditulis dalam `SaveChanges` yang sama dengan data yang ia deskripsikan (atomik) dan selalu memakai nomor tersamar:

`CashAccountCreated`, `CashAccountUpdated`, `CashTransactionCreated`, `CashTransactionUpdated`, `CashTransactionDeleted`, `CashTransactionPosted`, `CashTransactionReversed`, `BankAccountCreated`, `BankAccountUpdated`, `BankTransactionCreated`, `BankTransactionUpdated`, `BankTransactionDeleted`, `BankTransactionPosted`, `BankTransferPosted`, `BankTransactionReversed`, `BankReconciliationCreated`, `BankReconciliationUpdated`, `BankStatementLineAdded`, `BankStatementLineDeleted`, `BankTransactionMatched`, `BankTransactionUnmatched`, `BankReconciliationCompleted`.

## Endpoint

36 rute di tiga grup — tabel lengkap (rute, kebijakan, tujuan) terdokumentasi di `docs/API.md` §Phase 6:

- `/api/v1/cash` — 13 rute (registry kas + transaksi kas + receipts/payments).
- `/api/v1/bank` — 14 rute (registry bank + transaksi bank + receipts/payments/transfers).
- `/api/v1/bank/reconciliations` — 9 rute (daftar/detail/create/edit, baris statement, match, unmatch, complete).

## Frontend

- Rute: `/cash`, `/bank/accounts`, `/bank/transactions`, `/bank/reconciliation` — `page.tsx` tipis yang membungkus panel klien di `apps/web/src/components/cash-bank/` (`cash-panel`, `bank-accounts-panel`, `bank-transactions-panel`, `reconciliation-panel`, `bank-nav`, tipe bersama `cash-bank-types.ts`).
- Sidebar memuat **Kas** dan **Bank** saja; ketiga halaman `/bank/*` berbagi strip tab `Rekening · Transaksi · Rekonsiliasi` (`BankNav`).
- Seluruh angka memakai format IDR (`Intl` id-ID), nomor rekening selalu tersamar, tabel punya header aksesibel serta status loading/empty/error, Viewer tidak melihat tombol mutasi, dan setiap baris menyediakan drill-down jurnal ke `/accounting/general-journal/{id}`.
- Nama field form mengikuti konvensi backend (`transferType` sebagai radio, sisi Debet/Kredit berlabel `Debet (penarikan, Rp)` / `Kredit (setoran, Rp)`), dan semua daftar menjaga hasil respons terbaru lewat penjaga `requestIdRef`.

## Keterbatasan yang disengaja

- **Tanpa impor CSV** mutasi bank — rekening koran dimasukkan manual per baris (keputusan §9.3; dapat ditinjau pada fase berikutnya).
- **Tanpa kredensial bank**: tidak ada API bank, login, PIN, atau nomor rekening penuh di mana pun di permukaan aplikasi.
- **Tanpa AR/AP, pelanggan/pemasok, faktur, aset tetap, closing** — itu scope Phase 7+.
- Single company, mata uang IDR tunggal, dan basis akrual, konsisten dengan seluruh aplikasi.

## Verifikasi

- **192 test backend lulus** (64 unit + 128 integrasi, 0 gagal/0 lompat): 29 case `CashBankRulesTests` + 13 `Phase6CashBankTests` + 10 `Phase6ReconciliationTests` baru; 105 integrasi Phase 0–5 tetap hijau.
- **E2E 137/137 checks passed** (headless Chrome): siklus kas lengkap (Draft → posting → reversal → hapus + filter), ketiga jenis transfer dengan label `Lawan` tersamar dan lima link jurnal, saldo akhir (Kas `Rp1.050.000,00`, BCA `Rp2.100.000,00`, Mandiri `Rp100.000,00`), siklus rekonsiliasi penuh (5 baris + baris kandidat-kosong ditambah lalu dihapus, blockers 400, lima match, unmatch + re-match, `Selisih Rp0,00`, complete, complete ulang 409), Viewer read-only + anonim 401, 14 aksi audit dengan delta, dan pemindaian nomor penuh di deskripsi audit = 0.
- **Gerbang frontend**: lint 0 masalah, TypeScript 0 galat, build produksi 22 halaman.
- **`finora_dev`**: migrasi `20261201015734_AddCashBankManagement` diterapkan lewat jalur migrasi startup (`Database:ApplyMigrationsOnStartup`); 6 baris history, tujuh tabel Phase 6 hadir dengan 0 baris, tanpa pernyataan destruktif, tabel Phase 1–5 tidak tersentuh.

Rincian pengujian di `docs/TESTING.md`; status fase di `docs/ROADMAP.md`.
