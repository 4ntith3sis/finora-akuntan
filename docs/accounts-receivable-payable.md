# Accounts Receivable & Accounts Payable (Phase 7)

Phase 7 menambahkan subledger piutang (AR) dan utang (AP): pengelolaan pelanggan/pemasok, transaksi piutang/utang manual, posting ke General Journal, alokasi pembayaran, aging, dan rekonsiliasi subledger ↔ GL. **General Journal tetap menjadi satu-satunya sumber kebenaran akuntansi**: setiap transaksi AR/AP yang diposting memiliki jurnal Phase 3, dan saldo subledger tidak pernah menjadi angka lepas yang tidak dapat ditelusuri. Alokasi pembayaran **tidak membuat jurnal baru** — ia hanya menautkan pembayaran kas/bank yang sudah Posted ke piutang/utang dan menurunkan outstanding tersimpan.

Ruang lingkup di luar Phase 7: faktur/penjualan, pesanan/pembelian, persediaan, otomasi pajak, aset tetap, tutup buku, multi-perusahaan, dan multi-mata uang. Tidak ada auto-write-off, tidak ada penyesuaian otomatis, dan tidak ada reversal parsial.

## Prinsip integritas

- **Subledger + GL harus setara.** Outstanding AR/AP tersimpan dihitung dari `OriginalAmount − Σ alokasi`; di sisi GL, nilai yang sama berasal dari jurnal Posted pada akun piutang/utang. Rekonsiliasi menampilkan selisih apa adanya dan tidak pernah mengoreksinya otomatis.
- **Alokasi bukan jurnal.** Pembayaran sudah memiliki jurnal saat diposting di modul kas/bank. Alokasi hanya menghubungkan pembayaran itu ke subjek AR/AP, sehingga tidak boleh membuat jurnal kedua.
- **Koreksi hanya lewat reversal.** Baris Posted tidak dapat diedit atau dihapus. AR/AP Posted direversal dengan jurnal pengimbang; pembayaran yang sudah dialokasikan harus dilepas dulu sebelum dapat direversal.
- **Status dan Overdue diturunkan.** `Overdue` tidak disimpan; ia dihitung dari `DueDate`, status berjalan, dan tanggal laporan.
- **Semua nominal `NUMERIC(20,2)`** dan seluruh agregasi dilakukan di database; tidak ada floating point dan tidak ada pemuatan seluruh transaksi ke memori untuk laporan.

## Pelanggan & pemasok

`Customers` dan `Suppliers` adalah master pihak yang tipis:

- Kode unik 2–32 karakter (`huruf/angka`, dash, underscore, slash), nama wajib ≤ 200 karakter, kontak/email/telepon/alamat/NPWP opsional.
- `ReceivableAccountId` / `PayableAccountId` opsional sebagai **pemetaan akun default**; transaksi dapat memilih akun lain selama akun tersebut valid. Akun harus aktif, non-header, dan bertipe Aset (AR) atau Liabilitas (AP).
- `PaymentTermsDays` 0–3650 hari; dipakai untuk menghitung jatuh tempo default saat transaksi dibuat tanpa `dueDate`.
- **Tidak ada endpoint hapus.** Deaktivasi adalah perubahan status (`IsActive`), sehingga riwayat transaksi dan jurnal tetap utuh; pihak nonaktif tidak dapat dipakai untuk transaksi baru.
- Daftar/detail menampilkan agregat subledger (`openCount`, `outstanding`) dari transaksi non-Draft/non-Reversed; satu `GROUP BY`, bukan N+1.
- Mutasi pelanggan/pemasok memerlukan **Administrator + CSRF**; pembacaan tersedia untuk semua peran.

## Nomor dan siklus hidup AR/AP

```
Draft ──post──► Open ──alokasi──► PartiallyPaid ──alokasi penuh──► Paid
  │               │                     │
  │               └──── reverse ────────┴──► Reversed (outstanding 0)
  └── (tidak ada edit/hapus setelah Posted; koreksi lewat reversal)
```

- Nomor dialokasikan backend saat pembuatan Draft memakai `TransactionSequences` yang sama dengan Phase 6: `AR-{tahun}-{6digit}` dan `AP-{tahun}-{6digit}` (contoh `AR-2026-000001`). Alokasi berjalan di dalam transaksi database, sehingga aman konkurensi; bentrok nomor dipetakan ke HTTP 409.
- **Draft tidak memengaruhi laporan/rekonsiliasi** karena seluruh query menyaring Draft (dan Reversed). Draft memegang `OutstandingAmount = OriginalAmount`.
- Jatuh tempo default = `TransactionDate + PaymentTermsDays`; `DueDate` eksplisit tidak boleh sebelum tanggal transaksi.
- **Posting** memvalidasi pihak aktif, akun AR/AP yang dapat dipakai, akun lawan yang aktif/non-header, periode fiskal Open, dan tanggal di dalam periode. Jurnal pengakuan:
  - AR: **Debit akun piutang / Credit akun lawan**.
  - AP: **Debit akun lawan / Credit akun utang**.
- Posting bersifat atomik: jurnal + perubahan status + audit berada dalam satu transaksi database. Klaim `Draft → Open` memakai `UpdatedAt` sebagai penjaga optimis, sehingga double-post tidak pernah membuat jurnal kedua.
- **Reversal** hanya untuk baris berstatus `Open` dan tanpa alokasi aktif. Reversal memposting jurnal pengimbang (sisi ditukar), mengubah status menjadi `Reversed`, dan mengosongkan outstanding. Baris `PartiallyPaid`/`Paid` harus dilepas seluruh alokasinya terlebih dahulu (kembali `Open`) sebelum dapat direversal. Jurnal original tetap utuh dan pasangan original + reversal net nol di seluruh laporan.

## Alokasi pembayaran

Alokasi menghubungkan **pembayaran kas/bank yang sudah Posted** dengan satu subjek AR/AP:

- `paymentKind` = `Cash`/`Bank`, tepat satu `receivableId` **atau** `payableId`, dan pihak yang konsisten (`customerId` untuk AR, `supplierId` untuk AP).
- Pembayaran wajib `Posted`; arah harus sesuai: **penerimaan** kas/bank menutup piutang, **pengeluaran** menutup utang.
- `CounterpartAccountId` pembayaran harus **sama persis** dengan akun piutang/utang subjek — mencegah alokasi pembayaran yang jurnalnya memakai akun kontrol berbeda.
- Nominal wajib > 0, maksimal dua desimal, **tidak melebihi nominal pembayaran yang masih tersedia**, dan **tidak melebihi sisa outstanding** subjek.
- Satu pasangan (pembayaran, subjek) hanya boleh memiliki satu baris alokasi (unique index); duplikat ditolak 409.
- Outstanding dan status diperbarui atomik di bawah **advisory lock** dengan urutan tetap pembayaran → subjek, sehingga permintaan paralel tidak dapat melebihi nominal pembayaran atau outstanding (diuji dengan enam permintaan paralel).
- **Tidak ada jurnal baru.** Jumlah `JournalEntries` tidak berubah; hanya `PaymentAllocated` yang dicatat ke audit.
- **Melepas alokasi** memulihkan outstanding (dibatasi `OriginalAmount`), mengembalikan status (`Open`/`PartiallyPaid`), menghapus baris alokasi, dan mencatat `PaymentUnallocated` — semuanya atomik.
- Alokasi ke subjek `Draft`, `Paid`, atau `Reversed` ditolak. Subjek yang masih `PartiallyPaid` boleh menerima alokasi berikutnya dari pembayaran berbeda.

## Aging AR/AP

Laporan aging adalah **snapshot outstanding berjalan per tanggal laporan**, bukan rekonstruksi historis as-of:

- `reportDate` eksplisit dari pengguna; bila kosong dipakai tanggal hari ini dan **selalu diekspresikan kembali** pada respons.
- Hanya transaksi `Open`/`PartiallyPaid` dengan `OutstandingAmount > 0` yang masuk.
- Kategori: **Belum Jatuh Tempo**, **1–30**, **31–60**, **61–90**, **> 90 hari**. Jatuh tempo tepat pada `reportDate` masih dianggap belum jatuh tempo.
- `total` dihitung atas **seluruh hasil filter**, bukan hanya halaman; pagination dilakukan per pihak (`CustomerId`/`SupplierId`), bukan per transaksi.
- `OverdueTotal` = total − Belum Jatuh Tempo. `ItemCount` menghitung transaksi berjalan yang masuk.
- Filter pihak (`customerId`/`supplierId`) mempersempit baris sekaligus total.

## Rekonsiliasi subledger ↔ GL

Rekonsiliasi adalah **snapshot keadaan saat ini** (tanpa parameter tanggal):

- Himpunan akun kontrol = akun AR/AP yang direferensikan transaksi **∪** akun yang dipetakan pada pelanggan/pemasok — sehingga akun tanpa aktivitas tetap muncul dengan baris nol.
- Sisi subledger = Σ `OutstandingAmount` transaksi non-Draft/non-Reversed per akun.
- Sisi GL = saldo jurnal non-Draft pada akun tersebut dengan konvensi normal balance Phase 4 (Aset debit-normal, Liabilitas credit-normal).
- `difference = subledgerOutstanding − glBalance` ditampilkan **apa adanya**; tidak ada penyesuaian, write-off, atau jurnal otomatis. Selisih wajar muncul bila ada pembayaran Posted yang belum dialokasikan atau jurnal manual pada akun kontrol.
- Setiap pembacaan laporan menulis audit `ARReconciliationReviewed` / `APReconciliationReviewed` beserta total subledger, GL, dan selisih.

## Otorisasi

| Aksi | Kebijakan |
|---|---|
| Semua baca (`GET`), termasuk aging & rekonsiliasi | `Authenticated` — Administrator, Accountant, Viewer (read-only) |
| Mutasi pelanggan/pemasok | `Administrator` + CSRF (Accountant/Viewer → 403) |
| Mutasi piutang/utang dan alokasi pembayaran | `AccountingWriter` (Administrator/Accountant) + CSRF (Viewer → 403) |
| Tanpa sesi | 401 |

Frontend tidak merender kontrol tulis untuk peran yang tidak berwenang; otorisasi backend tetap yang menentukan. Viewer dapat membaca seluruh halaman dan laporan tanpa tombol mutasi.

## Audit

Whitelist `AuditWriter` bertambah **tepat 16 aksi** Phase 7, ditulis dalam `SaveChanges` yang sama dengan data yang dideskripsikan:

`CustomerCreated`, `CustomerUpdated`, `CustomerDeactivated`, `SupplierCreated`, `SupplierUpdated`, `SupplierDeactivated`, `ReceivableCreated`, `ReceivablePosted`, `ReceivableReversed`, `PayableCreated`, `PayablePosted`, `PayableReversed`, `PaymentAllocated`, `PaymentUnallocated`, `ARReconciliationReviewed`, `APReconciliationReviewed`.

## Endpoint

29 rute dalam enam grup (tabel lengkap ada di `docs/API.md` §Phase 7):

- `/api/v1/customers` — 5 rute (list, detail, create, update, status).
- `/api/v1/suppliers` — 5 rute.
- `/api/v1/receivables` — 6 rute (list, detail, riwayat pembayaran, create, post, reverse).
- `/api/v1/payables` — 6 rute.
- `/api/v1/payment-allocations` — 3 rute (list, create, delete/lepas).
- `/api/v1/reports/{ar|ap}-aging` dan `/api/v1/reports/{ar|ap}-reconciliation` — 4 rute baca.

## Frontend

- Rute: `/customers`, `/suppliers`, `/receivables`, `/payables`, `/reports/ar-aging`, `/reports/ap-aging`, `/reports/ar-reconciliation`, `/reports/ap-reconciliation` — `page.tsx` tipis yang membungkus panel di `apps/web/src/components/ar-ap/`.
- Navigasi utama memuat **Pelanggan**, **Pemasok**, **Piutang**, dan **Utang**; strip tab `ArApNav` menghubungkan daftar transaksi dengan aging dan rekonsiliasi.
- Panel transaksi menampilkan status, sisa outstanding, jatuh tempo/overdue, link jurnal, serta aksi create/post/reverse dan alokasi/lepas alokasi sesuai peran.
- Laporan aging menampilkan lima kategori + total dan filter tanggal/pihak; laporan rekonsiliasi menampilkan subledger, saldo GL, dan selisih per akun beserta total.
- IDR diformat `id-ID`; tabel memiliki state loading/empty/error dan header aksesibel; seluruh fetch menjaga respons terbaru lewat penjaga urutan.

## Keterbatasan yang disengaja

- **Tanpa faktur/penjualan/pesanan/pembelian/persediaan** — AR/AP dibuat manual.
- **Tanpa otomasi pajak, aset tetap, tutup buku, dan multi-perusahaan/multi-mata uang.**
- **Tanpa auto-write-off / auto-adjustment** — selisih rekonsiliasi hanya ditampilkan.
- **Aging bukan rekonstruksi historis** — angka adalah outstanding saat ini yang diklasifikasikan menurut tanggal laporan.
- **Tanpa reversal parsial** — reversal membatalkan pengakuan utuh dan hanya setelah seluruh alokasi dilepas.
- **Pembayaran yang dialokasikan tidak dapat direversal** sebelum alokasinya dilepas (dijaga di endpoint kas, bank, dan subjek AR/AP).

## Verifikasi

- **Build backend**: `dotnet build Finora.sln` — 0 warning, 0 error.
- **Test backend**: **127 unit + 192 integrasi lulus** (319 total, 0 gagal/0 lompat) terhadap database uji terisolasi `finora_phase1_test`. Phase 7 menyumbang **63 kasus `ArApRulesTests`** dan **64 tes integrasi** (`Phase7CustomerSupplierTests` 13, `Phase7ReceivableTests` 10, `Phase7PayableTests` 10, `Phase7ReportsTests` 8, `Phase7AllocationTests` 18, `Phase7AccountingIntegrationTests` 5); 128 integrasi Phase 0–6 tetap hijau.
- **Frontend**: `npm run lint` 0 masalah, `npx tsc --noEmit` 0 error, `npm run build` sukses dengan **30 rute** termasuk delapan rute Phase 7.
- **`finora_dev`**: migrasi `20261203031711_AddAccountsReceivablePayable` sudah diterapkan lewat jalur startup (7 baris history); lima tabel Phase 7 hadir dan kosong (0 baris); data Phase 1 tetap utuh (3 role, 0 user, 0 audit); tidak ada reset/drop/perubahan destruktif.

Rincian pengujian ada di `docs/TESTING.md`; status fase ada di `docs/ROADMAP.md`.
