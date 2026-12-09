# Sales & Purchase Management (Phase 8)

Dokumen ini menjelaskan implementasi Phase 8 Finora: faktur penjualan dan pembelian, siklus Draft → Posted → Reversed, posting ke piutang/utang dan jurnal umum, reversal, integrasi pembayaran, ringkasan laporan, API, otorisasi/audit, frontend, batasan, dan bukti verifikasi.

## 1. Ruang lingkup

Phase 8 menambahkan dokumen komersial di atas fondasi yang sudah ada:

- Faktur penjualan (`SalesInvoices`) dan barisnya.
- Faktur pembelian (`PurchaseInvoices`) dan barisnya.
- Posting satu piutang (AR) atau satu utang (AP) plus satu jurnal umum multi-baris per faktur.
- Reversal melalui jurnal pembalik tanpa menghapus jurnal asli.
- Ringkasan penjualan dan pembelian yang hanya menghitung faktur `Posted`.
- Frontend daftar, create/edit Draft, detail, posting, reversal, cetak, dan ringkasan.

Di luar ruang lingkup Phase 8:

- Persediaan, stok, FIFO, average cost, atau valuasi persediaan.
- Aset tetap dan penyusutan.
- Perhitungan/pelaporan pajak otomatis atau akun pajak.
- Tutup buku periode (period-end closing).
- Multi-perusahaan dan multi-mata uang.
- E2E browser otomatis (tidak ada harness yang di-commit di repository ini).

## 2. Prinsip desain

1. **Backend adalah sumber kebenaran.** Klien mengirim input mentah (tanggal, pihak, akun, kuantitas, harga, diskon). Backend menghitung ulang total baris, subtotal, total faktur, alokasi diskon header, dan nilai jurnal.
2. **Double-entry.** Setiap posting menghasilkan jurnal yang seimbang. Faktur tidak memiliki kolom saldo atau nilai jurnal yang dapat dipakai sebagai sumber kedua.
3. **Uang memakai `decimal`/`numeric(20,2)`.** Kuantitas memakai `numeric(18,4)`. Tidak ada floating point untuk uang.
4. **Additive dan tidak destruktif.** Migrasi Phase 8 hanya membuat empat tabel baru. Tidak ada drop/reset data lama.
5. **Immutable setelah Posted.** Tidak ada endpoint edit/delete untuk faktur `Posted`; satu-satunya koreksi adalah reversal.
6. **Integrasi, bukan duplikasi.** Pembayaran memakai mekanisme Phase 6/7. Alokasi pembayaran tidak membuat transaksi kas/bank atau jurnal baru.

## 3. Model data

Migrasi: `20261205005732_AddSalesPurchaseInvoices`.

### 3.1 `SalesInvoices`

| Kolom | Tipe / aturan | Catatan |
|---|---|---|
| `Id` | `uuid` PK | |
| `InvoiceNumber` | `varchar(32)`, unique | `SI-{yyyy}-{6digit}`, immutable |
| `CustomerId` | FK `Customers`, restrict | pelanggan aktif |
| `InvoiceDate` / `DueDate` | `date` | `DueDate >= InvoiceDate` |
| `Description` | `varchar(500)` | wajib |
| `ReferenceNumber` | `varchar(100)` | opsional |
| `Subtotal` | `numeric(20,2)` | jumlah total baris |
| `DiscountAmount` | `numeric(20,2)` | diskon header |
| `TotalAmount` | `numeric(20,2)` | `Subtotal - DiscountAmount` |
| `Status` | integer | 0 Draft, 1 Posted, 2 Reversed |
| `ReceivableAccountId` | FK `Accounts`, restrict | akun piutang; default dari pelanggan |
| `ReceivableId` | FK `Receivables`, unique bila tidak null | dibuat saat posting |
| `JournalEntryId` | FK `JournalEntries`, unique bila tidak null | jurnal asli |
| `ReversalJournalId` | FK `JournalEntries`, unique bila tidak null | jurnal pembalik |
| `CreatedBy`, `PostedBy`, `ReversedBy` | FK `AspNetUsers`, set null | aktor |
| `CreatedAt`, `UpdatedAt` | `timestamptz` | UTC |
| `PostedAt`, `ReversedAt` | `timestamptz` nullable | stempel lifecycle |

Check constraint utama:

- `Status` 0–2.
- `Subtotal > 0`, `0 <= DiscountAmount <= Subtotal`, `TotalAmount = Subtotal - DiscountAmount`, `TotalAmount > 0`.
- `DueDate >= InvoiceDate`.
- Draft tidak memiliki AR, jurnal, jurnal pembalik, `PostedAt`, atau `ReversedAt`.
- Posted memiliki AR + jurnal asli, tidak memiliki jurnal pembalik, memiliki `PostedAt`, dan belum `ReversedAt`.
- Reversed memiliki AR + jurnal asli + jurnal pembalik + `PostedAt` + `ReversedAt`.

Index: unique nomor faktur; unique non-null AR/jurnal/jurnal pembalik; `(CustomerId, InvoiceDate)`; `Status`; `InvoiceDate`; `ReceivableAccountId`.

### 3.2 `SalesInvoiceLines`

Satu baris per akun pendapatan: `LineNumber`, `Description` (`varchar(300)`), `Unit` (`varchar(20)` opsional), `Quantity numeric(18,4)`, `UnitPrice numeric(20,2)`, `DiscountAmount numeric(20,2)`, `LineTotal numeric(20,2)`, `RevenueAccountId` FK `Accounts`.

Check: nomor baris ≥ 1, kuantitas > 0, harga satuan ≥ 0, `0 <= diskon baris <= kuantitas × harga satuan`, dan `LineTotal > 0`. Unique `(SalesInvoiceId, LineNumber)`. Baris ikut terhapus bila faktur dihapus (`CASCADE`), tetapi faktur `Posted` tidak dapat dihapus.

### 3.3 `PurchaseInvoices` dan `PurchaseInvoiceLines`

Bentuknya mirror penjualan:

- Nomor `PI-{yyyy}-{6digit}`.
- `SupplierId`, `PayableAccountId` (harus akun Liabilitas), `PayableId`.
- `SupplierInvoiceReference` opsional, unik per pemasok bila diisi (filtered unique index).
- Baris memakai `AccountId` dan harus akun Beban atau Aset yang aktif/non-header.
- Check constraint, index lifecycle, dan unique link sama dengan sisi penjualan.

### 3.4 Hubungan dengan tabel lama

- `Receivables` / `Payables` tetap menjadi subledger Phase 7.
- `JournalEntries` / `JournalLines` tetap menjadi sumber GL Phase 3.
- `PaymentAllocations` tetap menjadi penghubung pembayaran Phase 6/7.
- Faktur hanya menyimpan link ke AR/AP dan jurnal; tidak menyimpan saldo kedua.

## 4. Nomor faktur

Format:

```
SI-2026-000001   (penjualan)
PI-2026-000001   (pembelian)
```

Aturan:

- Prefix `SI` atau `PI`, tahun dari `InvoiceDate`, urutan 6 digit.
- Nomor dialokasikan backend di dalam transaksi database yang sama dengan insert Draft, memakai allocator `TransactionSequences` yang sudah dipakai Phase 6.
- Nomor tidak berubah saat Draft diedit.
- Unique index mencegah duplikat. Race/konflik nomor ditangkap dan dikembalikan sebagai HTTP 409, bukan dua nomor sama.
- Nomor bukan input klien.

## 5. Perhitungan

### 5.1 Baris

```
lineTotal = round(quantity × unitPrice − lineDiscount, 2)
```

Pembulatan memakai `MidpointRounding.AwayFromZero`. Harga satuan dan diskon maksimal dua desimal; kuantitas maksimal empat desimal. Total baris harus > 0 agar tidak ada baris jurnal bernilai nol.

### 5.2 Subtotal dan diskon header

```
subtotal = Σ lineTotal
total    = subtotal − headerDiscount
```

`headerDiscount` harus `>= 0`, maksimal dua desimal, dan `<= subtotal`. Total harus > 0.

Diskon header dialokasikan proporsional ke setiap baris memakai **largest remainder**:

1. Hitung porsi mentah tiap baris: `lineTotal × discount / subtotal`.
2. Bulatkan ke bawah per sen.
3. Distribusikan sisa sen ke baris dengan pecahan terbesar, lalu berdasarkan urutan baris.
4. Pastikan jumlah nilai bersih baris tepat sama dengan `total` dan tidak ada nilai negatif.

Nilai bersih baris inilah yang dipakai untuk jurnal pendapatan/beban per akun. Jika beberapa baris memakai akun yang sama, nilai bersihnya digabung menjadi satu baris jurnal per akun; baris dengan nilai nol tidak dibuat.

### 5.3 Pajak

Pajak **tidak diimplementasikan**. Tidak ada kolom pajak, akun pajak, atau perhitungan PPN. `TotalAmount` adalah nilai komersial setelah diskon header, bukan nilai termasuk pajak. Ini batasan yang disengaja sampai ada konfigurasi akun pajak yang sah.

### 5.4 Contoh

Faktur penjualan:

| Baris | Kuantitas | Harga | Diskon baris | Total baris |
|---|---:|---:|---:|---:|
| Jasa konsultasi | 2 | 500.000 | 0 | 1.000.000 |
| Lisensi | 1 | 500.000 | 0 | 500.000 |
| | | | **Subtotal** | **1.500.000** |

Diskon header = 150.000 → total = 1.350.000. Alokasi 10%:

- Baris 1 bersih = 900.000.
- Baris 2 bersih = 450.000.
- Jumlah = 1.350.000.

Jika kedua baris memakai akun pendapatan berbeda, jurnal posting:

```
Debit  Piutang Usaha                       1.350.000
Credit Pendapatan Jasa                      900.000
Credit Pendapatan Lisensi                   450.000
```

Jika keduanya memakai akun pendapatan yang sama, backend menggabungkannya menjadi satu kredit 1.350.000.

## 6. Siklus hidup

```
                 posting                     reversal
Draft ───────────────────────► Posted ───────────────────────► Reversed
  │                               │                                │
  │ update header/baris           │ tidak dapat diedit/dihapus     │ final
  │ nomor tetap                   │ reversal hanya bila:           │
  │ belum ada AR/AP/jurnal        │ - tidak ada alokasi            │
  │                               │ - periode reversal Open        │
  │                               │ - status AR/AP masih Open      │
```

### Draft

- Dibuat dengan nomor final.
- Dapat diubah (header dan seluruh baris diganti) selama masih Draft.
- Tidak memiliki AR/AP, jurnal, atau pembayaran.
- Boleh berada di periode yang sudah ditutup saat dibuat, tetapi posting akan ditolak bila periode faktur tidak Open.
- Tidak ada endpoint delete.

### Posted

- Dibuat hanya oleh endpoint posting.
- Memiliki tepat satu AR/AP dan satu jurnal asli.
- Tidak dapat diubah atau dihapus.
- Dapat di-reverse bila belum ada alokasi pembayaran dan periode reversal Open.

### Reversed

- Final.
- Memiliki jurnal asli dan jurnal pembalik.
- AR/AP berstatus `Reversed` dan outstanding 0.
- Tidak dapat diposting ulang atau di-reverse lagi.

## 7. Posting penjualan

Endpoint: `POST /api/v1/sales/invoices/{id}/post`.

Dalam satu transaksi database:

1. Baca faktur Draft beserta baris, pelanggan, dan akun.
2. Validasi ulang data tersimpan (bukan hanya input create).
3. Pastikan periode fiskal tanggal faktur ada dan `Open`.
4. Alokasikan diskon header ke nilai bersih baris.
5. Kelompokkan nilai bersih per akun pendapatan.
6. Alokasikan nomor jurnal `JV-{year}-{6digit}`.
7. Buat satu `Receivable` Open dengan `OriginalAmount = OutstandingAmount = TotalAmount`, nomor `AR-{year}-{6digit}`.
8. Buat satu jurnal Posted multi-baris:
   - Debit akun piutang sebesar `TotalAmount`.
   - Kredit tiap akun pendapatan sebesar nilai bersih gabungan.
9. Klaim `Draft → Posted` dengan kondisi `Status = Draft` dan `UpdatedAt` yang dibaca (optimistic concurrency).
10. Simpan link AR + jurnal, `PostedBy`, `PostedAt`.
11. Tulis audit `SalesInvoicePosted`, `ReceivableCreated`, `ReceivablePosted`, `JournalCreated`, `JournalPosted` dalam `SaveChanges` yang sama.
12. Commit.

Jika klaim gagal (misalnya dua request posting bersamaan), transaksi di-rollback dan endpoint mengembalikan 409. Test konkuren membuktikan hanya satu yang berhasil dan hanya satu AR/jurnal terbentuk.

## 8. Posting pembelian

Endpoint: `POST /api/v1/purchases/invoices/{id}/post`.

Alurnya sama, dengan arah jurnal:

```
Debit  Beban/Aset (per akun, nilai bersih)     ...
Credit Utang Usaha                             TotalAmount
```

Satu `Payable` Open dibuat dengan nominal total faktur. Jurnal asli tetap satu jurnal multi-baris. Audit menulis `PurchaseInvoicePosted`, `PayableCreated`, `PayablePosted`, `JournalCreated`, `JournalPosted`.

## 9. Reversal

Endpoint: `POST /api/v1/sales/invoices/{id}/reverse` dan `POST /api/v1/purchases/invoices/{id}/reverse`.

Body opsional:

```json
{ "reversalDate": "2026-12-31" }
```

Field `reversalDate` opsional; bila field tidak dikirim atau bernilai null, tanggal faktur dipakai.

Guard:

- Faktur harus `Posted`.
- AR/AP harus masih `Open` (belum menjadi `PartiallyPaid`, `Paid`, atau `Reversed`).
- Tidak boleh ada `PaymentAllocation` yang menunjuk AR/AP tersebut.
- Periode fiskal tanggal reversal harus ada dan `Open`.
- Jurnal asli harus `Posted`.

Dalam satu transaksi:

1. Klaim faktur dan AR/AP dengan status yang diharapkan.
2. Buat jurnal pembalik Posted dengan sisi debit/kredit ditukar.
3. Set jurnal asli menjadi `Reversed`.
4. Set AR/AP menjadi `Reversed`, outstanding 0.
5. Set faktur `Reversed`, `ReversalJournalId`, `ReversedBy`, `ReversedAt`.
6. Tulis audit `SalesInvoiceReversed`/`PurchaseInvoiceReversed`, `ReceivableReversed`/`PayableReversed`, `JournalReversed`, dan `JournalCreated` untuk jurnal pembalik.

Jurnal pembalik disimpan lebih dulu sebelum `ReversalJournalId` di-set agar FK self-reference valid. Contoh untuk jurnal penjualan di atas:

```
Debit  Pendapatan Jasa                       900.000
Debit  Pendapatan Lisensi                    450.000
Credit Piutang Usaha                       1.350.000
```

## 10. Integrasi pembayaran dan status pembayaran

Faktur tidak membuat pembayaran sendiri. Alur yang benar:

1. Buat transaksi kas/bank Phase 6 (receipt untuk penjualan, payment untuk pembelian), lalu posting.
2. Alokasikan pembayaran ke AR/AP faktur melalui endpoint Phase 7.
3. Alokasi tidak membuat jurnal atau transaksi kas/bank baru.
4. Outstanding AR/AP berkurang sesuai alokasi; status AR/AP berubah `Open → PartiallyPaid → Paid`.

Status pembayaran faktur **diturunkan** dari AR/AP:

| Status AR/AP | Status faktur |
|---|---|
| `Open` | `Unpaid` |
| `PartiallyPaid` | `PartiallyPaid` |
| `Paid` | `Paid` |
| Draft/Reversed/tidak ada | `Unpaid` |

`outstandingAmount` pada DTO faktur adalah sisa AR/AP, bukan total faktur. Reversal faktur ditolak selama masih ada alokasi; pembayaran yang sudah dialokasikan juga tidak dapat di-reverse sebelum alokasinya dilepas (guard Phase 7).

## 11. Ringkasan penjualan dan pembelian

Endpoint:

- `GET /api/v1/reports/sales-summary`
- `GET /api/v1/reports/purchase-summary`

Filter: `startDate`, `endDate`, `customerId`/`supplierId`, `page`, `pageSize`.

Aturan:

- Hanya faktur `Posted` dengan AR/AP non-null yang dihitung.
- `totals`, `byPeriod`, dan `totalCustomers`/`totalSuppliers` mencakup seluruh filter.
- Hanya daftar per pihak (`byCustomer`/`bySupplier`) yang dipaginasi, diurutkan berdasarkan total nilai menurun.
- `paidCount/paidAmount`, `partiallyPaidCount/partiallyPaidAmount`, `unpaidCount/unpaidAmount` adalah jumlah/nilai faktur dalam kategori status AR/AP.
- `outstandingAmount` adalah total sisa AR/AP.
- Periode dikelompokkan per bulan dengan key `YYYY-MM`.
- `endDate < startDate` menghasilkan 400.

Contoh pembacaan: jika satu faktur 1.350.000 telah dibayar 350.000, maka `partiallyPaidAmount` mencatat **1.350.000** (nilai faktur), sedangkan `outstandingAmount` mencatat **1.000.000** (sisa). Ini konsisten dengan test Phase 8.

## 12. API

| Method | Path | Akses | Fungsi |
|---|---|---|---|
| GET | `/api/v1/sales/invoices` | Authenticated | Daftar + filter + paginasi |
| GET | `/api/v1/sales/invoices/{id}` | Authenticated | Detail |
| POST | `/api/v1/sales/invoices` | AccountingWriter + CSRF | Buat Draft (201) |
| PUT | `/api/v1/sales/invoices/{id}` | AccountingWriter + CSRF | Ubah Draft |
| POST | `/api/v1/sales/invoices/{id}/post` | AccountingWriter + CSRF | Posting |
| POST | `/api/v1/sales/invoices/{id}/reverse` | AccountingWriter + CSRF | Reversal |
| GET | `/api/v1/purchases/invoices` | Authenticated | Daftar + filter + paginasi |
| GET | `/api/v1/purchases/invoices/{id}` | Authenticated | Detail |
| POST | `/api/v1/purchases/invoices` | AccountingWriter + CSRF | Buat Draft (201) |
| PUT | `/api/v1/purchases/invoices/{id}` | AccountingWriter + CSRF | Ubah Draft |
| POST | `/api/v1/purchases/invoices/{id}/post` | AccountingWriter + CSRF | Posting |
| POST | `/api/v1/purchases/invoices/{id}/reverse` | AccountingWriter + CSRF | Reversal |
| GET | `/api/v1/reports/sales-summary` | Authenticated | Ringkasan penjualan |
| GET | `/api/v1/reports/purchase-summary` | Authenticated | Ringkasan pembelian |

Filter daftar: `search`, `customerId`/`supplierId`, `status`, `paymentStatus`, `startDate`, `endDate`, `page`, `pageSize` (1–100). Semua respons memakai envelope `{ success, message, data }`; tidak ada entity database yang diekspos.

Status code: 200 sukses baca/update/post/reverse; 201 create; 400 validasi/periode tertutup; 401 anonim; 403 Viewer/missing CSRF; 404 id tidak dikenal; 409 konflik lifecycle/nomor/konkurensi.

## 13. Otorisasi dan audit

- Semua GET faktur dan ringkasan: `Authenticated` (Administrator, Accountant, Viewer).
- Create/update/post/reverse: `AccountingWriter` (Administrator atau Accountant) + CSRF.
- Viewer hanya baca; tidak ada tombol mutasi di frontend dan endpoint tetap menolak 403.

Audit yang ditambahkan:

- `SalesInvoiceCreated`, `SalesInvoiceUpdated`, `SalesInvoicePosted`, `SalesInvoiceReversed`.
- `PurchaseInvoiceCreated`, `PurchaseInvoiceUpdated`, `PurchaseInvoicePosted`, `PurchaseInvoiceReversed`.
- Ditambah audit AR/AP dan jurnal yang sudah ada pada saat posting/reversal.

Setiap audit ditulis dalam `SaveChanges` yang sama dengan perubahan data, sehingga tidak ada audit "berhasil" yang tertinggal saat transaksi gagal. Deskripsi audit memakai nomor faktur/jurnal/AR/AP dan nominal, bukan konten sensitif.

## 14. Frontend

Rute:

- `/sales/invoices`
- `/sales/invoices/new`
- `/sales/invoices/[id]`
- `/purchases/invoices`
- `/purchases/invoices/new`
- `/purchases/invoices/[id]`
- `/reports/sales-summary`
- `/reports/purchase-summary`

Komponen di `apps/web/src/components/invoices/`:

- `invoice-types.ts` — tipe, normalizer, format, preview, badge.
- `invoice-nav.tsx` — navigasi daftar/create/ringkasan.
- `invoice-list.tsx` — filter, tabel, paginasi, tautan jurnal.
- `invoice-form.tsx` — create/edit Draft, pemuatan opsi, pratinjau total.
- `invoice-detail.tsx` — detail, edit Draft inline, posting, reversal, cetak, riwayat pembayaran, tautan AR/AP dan jurnal.
- `invoice-summary.tsx` — kartu totals, tabel per pihak, tabel per periode.
- `invoice-pages.tsx` — shell sesi untuk halaman list/create.

Detail page memakai Server Component + `<Suspense>` dan `useParams` di client, mengikuti pola rute dinamis yang sudah ada. Form hanya mengirim input mentah; total otoritatif diambil dari respons backend setelah simpan.

## 15. Persyaratan data dan validasi

- Pelanggan/pemasok harus ada dan aktif.
- Minimal 1 dan maksimal 100 baris.
- Deskripsi faktur wajib (≤ 500), deskripsi baris wajib (≤ 300), unit ≤ 20, referensi ≤ 100.
- Tanggal faktur wajib; `DueDate` tidak boleh sebelum `InvoiceDate`; `DueDate` kosong dihitung dari termin pihak.
- Akun kontrol harus aktif, non-header, dan bertipe benar (AR: Aset; AP: Liabilitas).
- Akun baris penjualan harus Revenue aktif/non-header.
- Akun baris pembelian harus Expense atau Asset aktif/non-header.
- Nilai uang maksimal dua desimal; kuantitas maksimal empat desimal.
- Diskon baris tidak boleh melebihi nilai kotor baris; diskon header tidak boleh melebihi subtotal.
- Total baris dan total faktur harus > 0.
- Periode fiskal tanggal faktur harus ada saat create/update; status Open diperiksa saat posting.
- `SupplierInvoiceReference` unik per pemasok bila diisi.

## 16. Konkurensi dan integritas

- Nomor faktur memakai allocator transaksional; unique index menjadi pengaman terakhir.
- Posting memakai klaim kondisional `Status` + `UpdatedAt`; hanya satu request yang dapat mengubah Draft menjadi Posted.
- Reversal memakai klaim serupa untuk faktur dan AR/AP.
- Unique filtered index memastikan satu AR/jurnal/jurnal pembalik tidak dipakai dua faktur.
- Check constraint database menjaga kombinasi status dan link tetap konsisten, termasuk saat kode aplikasi salah.
- Test konkuren Phase 8 memverifikasi hanya satu posting yang berhasil.

## 17. Batasan yang disengaja

1. **Tanpa pajak.** Tidak ada PPN, faktur pajak, atau akun pajak. Penambahan pajak membutuhkan desain akun dan aturan pajak tersendiri.
2. **Tanpa persediaan.** Baris faktur tidak mengurangi stok dan tidak memakai HPP/FIFO.
3. **Tanpa aset tetap.**
4. **Tanpa delete faktur Draft.** Koreksi Draft dilakukan lewat edit; tidak ada endpoint hapus.
5. **Tanpa E2E browser.** Repository tidak memiliki Playwright/Puppeteer/Chrome harness yang dapat dijalankan ulang. Verifikasi Phase 8 memakai integration test HTTP dan gate frontend, bukan klaim browser E2E.
6. **Satu perusahaan, IDR, akrual, SAK EMKM.** Tidak ada multi-company atau multi-currency.

## 18. Verifikasi

Backend:

- `dotnet build Finora.sln --no-restore` → **Build succeeded, 0 Warning(s), 0 Error(s)**.
- Unit test: **164 passed, 0 failed, 0 skipped** (37 test case baru di `InvoiceRulesTests`).
- Integration test: **217 passed, 0 failed, 0 skipped** (25 test Phase 8: 11 sales, 11 purchase, 3 summary; 192 regression Phase 0–7).
- Test dijalankan terhadap database terisolasi `finora_phase1_test`, bukan `finora_dev`.

Frontend (`apps/web`):

- `npm run lint` → 0 masalah.
- `npx tsc --noEmit` → exit 0.
- `npm run build` → sukses, 38 route, termasuk delapan route Phase 8.

Database:

- Migrasi diuji di `finora_phase1_test`, lalu diterapkan ke `finora_dev` dengan `dotnet ef database update` dan koneksi eksplisit.
- `finora_dev` memiliki 8 baris riwayat migrasi; semua tabel Phase 8 ada.
- Count pasca-migrasi: `Companies=0`, `Accounts=0`, `JournalEntries=0`, `Receivables=0`, `Payables=0`, `SalesInvoices=0`, `PurchaseInvoices=0`.
- Migrasi hanya berisi `CreateTable`/`CreateIndex`; tidak ada reset, drop, truncate, atau delete.

Cakupan integration test:

- Penjualan: create/update Draft, nomor dan due date, validasi, posting satu AR + jurnal multi-baris, periode tertutup, reversal + audit, status pembayaran mengikuti AR, guard alokasi, post konkuren, filter/paginasi, constraint database.
- Pembelian: mirror penjualan plus unique `SupplierInvoiceReference` per pemasok dan satu AP.
- Ringkasan: hanya Posted, filter tanggal/pihak, totals penuh, paginasi per pihak, status pembayaran, periode, otorisasi.

## 19. Dokumen terkait

- `docs/DATABASE.md` — skema dan riwayat migrasi.
- `docs/API.md` — kontrak endpoint.
- `docs/ARCHITECTURE.md` — arsitektur dan alur.
- `docs/TESTING.md` — bukti pengujian.
- `docs/accounts-receivable-payable.md` — subledger AR/AP dan alokasi pembayaran.
- `docs/cash-bank-management.md` — transaksi kas/bank yang dialokasikan.
- `docs/general-journal.md` — jurnal dan reversal.
