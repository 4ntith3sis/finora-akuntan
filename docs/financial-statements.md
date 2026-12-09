# Financial Statements — Posisi Keuangan, Laba Rugi & CALK (Phase 5)

Phase 5 menyediakan tiga laporan keuangan wajib yang seluruh angkanya **dihitung ulang saat permintaan datang** dari jurnal terposting Phase 3 — tanpa angka tersimpan, tanpa cache, dan tanpa penyimbangan otomatis:

| Laporan | Sifat | Definisi |
|---|---|---|
| A. Laporan Posisi Keuangan | titik-waktu | `Aset = Liabilitas + Ekuitas`; laba periode berjalan berada **di dalam** bagian Ekuitas |
| B. Laporan Laba Rugi | rentang periode | `Laba/Rugi = Pendapatan − Beban`; nilai negatif berarti **rugi** dan tidak pernah diambil nilai absolutnya |
| C. Catatan atas Laporan Keuangan (CALK) | dokumen | informasi perusahaan + dasar penyusunan + rincian saldo akun (telusur) + catatan naratif yang dikelola pengguna |
| D. Laporan Arus Kas | **di luar ruang lingkup** | lihat bagian khusus di bawah — sengaja tidak dirender |

## Sumber kebenaran dan filter inklusi

Sumber kebenaran seluruh laporan adalah Phase 3: `JournalEntries` + `JournalLines` dengan filter inklusi **`Status <> 0`** — Draft dikecualikan; original Posted **dan** Reversed beserta jurnal reversal-nya ikut terhitung (pasangan reversal neto nol, tanpa logika khusus). Filter ini identik dengan Phase 4, sehingga Laporan Posisi Keuangan, Laba Rugi, CALK, Buku Besar, dan Neraca Saldo selalu konsisten — keduanya membaca agregat SQL yang sama (`SUM` sisi debit/kredit per akun, `JournalDate` dalam rentang), bukan memuat seluruh baris jurnal ke memori.

Sign mengikuti konvensi saldo normal akun (`Accounts.NormalBalance`): positif berarti sisi normal, negatif berarti saldo abnormal (mis. Piutang dengan saldo kredit) dan **tetap ditampilkan apa adanya** — tidak pernah dibalik atau disembunyikan. `FinancialNotes` (satu-satunya tabel baru Phase 5) hanya menyimpan teks naratif; tidak ada kolom di mana pun yang menyimpan angka laporan.

## Laporan Posisi Keuangan (point-in-time)

`GET /api/v1/financial-statements/financial-position` menghasilkan tiga bagian berurutan: **ASET**, **LIABILITAS**, **EKUITAS**. Setiap bagian menyusun seluruh akun non-header bertipenya, dikelompokkan di bawah **header interim terdekat** (akun yang parent-nya bukan akar, mis. `ASET LANCAR`, `ASET TIDAK LANCAR`, `LIABILITAS JANGKA PENDEK`); anak langsung akar (mis. Modal Pemilik, Pendapatan Usaha pada struktur template) tampil tanpa subjudul (kelompok `Title = null`). Urutan mengikuti `DisplayOrder`, lalu `AccountCode`. **Semua** akun non-header ikut tercantum, termasuk yang bersaldo nol (`Rp0,00`), agar struktur COA terlihat utuh.

Pada bagian EKUITAS disisipkan satu baris turunan tanpa `AccountId` (tanpa drill-down): **`Laba/Rugi Periode Berjalan`** = saldo laba ditambah laba periode berjalan pada tanggal laporan — inilah cara laporan memenuhi §6.3 (profit berada di dalam persamaan, bukan baris terpisah di bawahnya).

Ringkasan respons memuat `totalAsset`, `totalLiability`, `totalEquity`, `currentPeriodProfit`, `difference`, dan `isBalanced`. Persamaan diperiksa apa adanya: `difference = totalAsset − (totalLiability + totalEquity)`; `isBalanced` hanya `true` bila `difference == 0`. Selisih **ditampilkan** dengan banner peringatan (`TIDAK SEIMBANG — selisih Rp…`, `role="alert"`) — laporan tidak pernah menambah jurnal penyesuaian, membalik angka, atau menyembunyikan selisih (§6.4).

## Laporan Laba Rugi (periode)

`GET /api/v1/financial-statements/income-statement` menghasilkan dua bagian: **PENDAPATAN** dan **BEBAN** (seluruh baris langsung tanpa kelompok interim, karena akar `4` dan `5` tidak punya anak interim pada template). `totalRevenue` = Σ saldo normal Pendapatan, `totalExpense` = Σ saldo normal Beban, `profit = totalRevenue − totalExpense`, dan `isProfit` menandai tampilan.

Aturan tanda (diuji di unit test): `profit > 0` → `Laba periode berjalan Rp…` (banner emerald, tanpa alert); `profit < 0` → **`Rugi periode berjalan Rp…`** dengan `role="alert"`, nilai negatif ditampilkan berdengan tanda minus (`-Rp…`) — **tidak pernah** diambil nilai absolutnya; `profit == 0` → banner netral. Ringkasan melabeli baris `Laba Periode Berjalan` atau `Rugi Periode Berjalan` mengikuti `isProfit`. Laporan ini **period-based**: baris hanya memuat mutasi (debit/kredit) dalam rentang, bukan saldo kumulatif.

## Catatan atas Laporan Keuangan (CALK)

`GET /api/v1/financial-statements/notes` mengembalikan satu dokumen lengkap:

- **`company`** — profil perusahaan tunggal (nama, negara, mata uang, jenis usaha) dari tabel `Companies`; bila profil belum ada, `null` dan UI menampilkan ajakan mengisinya.
- **`basis`** — fakta sistem penyusunan (bukan asumsi kebijakan akuntansi): `Metode = "Double-entry"`, `Dasar = "Akrual"`, `MataUang` dari mata uang perusahaan, `SumberData` merujuk data berstatus **Posted**.
- **`accountDetails`** — rincian saldo per akun: seluruh akun **non-header dengan saldo tidak nol** pada tanggal laporan, membawa `accountId` (telusur ke Buku Besar), kode, nama, tipe, saldo normal, dan `amount` bertanda. Akun bersaldo nol dikecualikan; saldo abnormal tetap tampil (mis. `−3.765,44`). Setiap angka dapat ditelusuri hingga baris jurnalnya.
- **`notes`** — naratif yang dikelola pengguna (tabel `FinancialNotes`): `title` (1–200), `content` (1–4000), audit `createdAt/updatedAt` + pelaku. **Tidak pernah** menyimpan angka laporan; seluruh angka CALK diturunkan dari `accountDetails`.
- **`label` / `reportDate` / periode** — dasar waktu dokumen (`Semua tanggal` bila tanpa filter).

## Laporan Arus Kas — di luar ruang lingkup (sengaja)

Laporan Arus Kas **tidak dibuat** pada fase ini, dan keputusannya dokumentatif, bukan lupa:

1. Pada Phase 5, Finora belum memiliki modul kas/bank (Phase 6 belum ada) — tidak ada buku kas, mutasi bank, atau rekonsiliasi yang menjadi bahan klasifikasi.
2. Mengklasifikasi arus menjadi operasi/investasi/pendanaan tanpa data kas akan memaksa **asumsi** (mis. semua pendapatan = arus operasi), yang bertentangan dengan prinsip "tanpa asumsi, tanpa angka buatan".
3. Karena itu halaman laporan **tidak menampilkan tab Arus Kas**; bagian bawah halaman menjelaskan secara eksplisit bahwa Laporan Arus Kas tidak tersedia dan alasannya. Setelah Phase 6 (modul kas/bank) berdiri, laporan ini dapat ditambahkan dengan klasifikasi yang berbasis data.

## Filter tanggal dan periode fiskal

Aturan satu arah di ketiga dokumen: **tanggal eksplisit menang**, periode fiskal hanya mengisi sisi yang kosong.

| Laporan | Filter | Pengisian oleh `fiscalPeriodId` |
|---|---|---|
| Posisi Keuangan | `asOfDate`, `fiscalPeriodId` | `asOfDate` diisi **akhir periode** (saldo kumulatif "hingga akhir periode") |
| Laba Rugi | `startDate`, `endDate`, `fiscalPeriodId` | sisi kosong diisi rentang penuh periode tersebut |
| CALK (`/notes`) | `reportDate`, `fiscalPeriodId` | `reportDate` diisi akhir periode |

`startDate > endDate` → **400**; `fiscalPeriodId` tidak dikenal → **400** (tidak ada fallback diam-diam). Label rentang memakai helper yang sama dengan Phase 4 (`Semua tanggal`, `Hingga 2026-11-30`, `2026-11-01 s/d 2026-11-30`), ditambah nama periode bila difilter. Respons membawa `asOfDate`/`startDate`/`endDate` + `fiscalPeriodId`/`fiscalPeriodName` sehingga UI selalu menampilkan tepat apa yang dihitung.

## Konvensi angka

- Seluruh perhitungan memakai `decimal` (IEEE float dilarang), selaras dengan kolom `NUMERIC(20,2)` Phase 1–3 — **maksimal 2 desimal**, tanpa pembulatan tambahan. Angka presisi diuji (mis. `1.234,56` utuh hingga ke CSV).
- Format tampilan memakai `Intl.NumberFormat("id-ID", { style: "currency", currency: "IDR" })` → `Rp1.000.000,00`; CSV memakai angka invariant tanpa pemisah ribuan (`12501234.56`).
- **Tidak ada angka tersimpan**: tidak ada tabel cache laporan, tidak ada kolom saldo berjalan. Perubahan jurnal langsung terbaca pada permintaan berikutnya.
- **Tidak ada penyimbangan otomatis** (§6.4): selisih ditampilkan dengan peringatan; laporan tidak pernah menulis/mengubah/menyeimbangkan data. Kasus terkorupsi teruji: `difference == 500`, `isBalanced == false`, jumlah jurnal tetap.
- **Tidak ada pembulatan pemulihan**: kelompok dan bagian dihitung dari Σ barisnya, lalu `StatementGroupDto` (record immutable) **dibangun ulang** dengan total terhitung setelah seluruh baris masuk — total kelompok selalu terderivasi, bukan asumsi awal (bug `total = 0` pernah ditemukan saat implementasi dan diperbaiki dengan pola rebuild ini).

## Endpoint dan bentuk respons

Route group `/api/v1/financial-statements` (9 rute, DTO-only di `StatementContracts.cs`):

| Method | Path | Akses | Fungsi |
|---|---|---|---|
| GET | `/financial-position` | Authenticated | Laporan Posisi Keuangan |
| GET | `/financial-position/export` | Authenticated | CSV Posisi Keuangan (filter sama) |
| GET | `/income-statement` | Authenticated | Laporan Laba Rugi |
| GET | `/income-statement/export` | Authenticated | CSV Laba Rugi (filter sama) |
| GET | `/notes` | Authenticated | Dokumen CALK (company + basis + rincian + catatan) |
| GET | `/notes/{id}` | Authenticated | Satu catatan naratif |
| POST | `/notes` | AccountingWriter + CSRF | Buat catatan |
| PUT | `/notes/{id}` | AccountingWriter + CSRF | Ubah catatan |
| DELETE | `/notes/{id}` | AccountingWriter + CSRF | Hapus catatan |

Bentuk inti respons:

```
FinancialPositionResponse { asOfDate, fiscalPeriodId, fiscalPeriodName, label,
  sections: [ { title, groups: [ { title, lines: [ { accountId, accountCode, accountName, amount } ], total } ], total } ],
  totalAsset, totalLiability, totalEquity, currentPeriodProfit, difference, isBalanced }

IncomeStatementResponse { startDate, endDate, fiscalPeriodId, fiscalPeriodName, label,
  sections: [ … ] (PENDAPATAN / BEBAN), totalRevenue, totalExpense, profit, isProfit }

NotesResponse { company, reportDate, fiscalPeriodId, fiscalPeriodName, label,
  basis: { metode, dasar, mataUang, sumberData },
  accountDetails: [ { accountId, accountCode, accountName, accountType, normalBalance, amount } ],
  notes: [ { id, title, content, createdAt, updatedAt, createdBy, updatedBy } ] }
```

`accountId = null` pada baris berarti baris turunan (Laba/Rugi Periode Berjalan) tanpa drill-down.

## Ekspor CSV

Kedua ekspor memakai helper `ReportCsv` Phase 4 (RFC 4180 escaping, desimal invariant, **UTF-8 BOM**, header `Content-Disposition` diekspos lewat CORS sehingga browser membaca nama otoritatif):

- **Posisi Keuangan** — kolom `Bagian, Kelompok, Kode Akun, Nama Akun, Nilai`; satu baris per baris laporan; baris total `TOTAL ASET` / `TOTAL LIABILITAS` / `TOTAL EKUITAS`; baris footer `Tanggal laporan: …`, `Periode: …`, judul laporan; selisih `… — Seimbang` atau `… — TIDAK SEIMBANG`. Nama berkas `financial-position_{yyyy-MM-dd|akhir}.csv`.
- **Laporan Laba Rugi** — kolom sama; total `TOTAL PENDAPATAN` / `TOTAL BEBAN`; footer `Periode: …` + status `Laba`/`Rugi`. Nama berkas `income-statement_{awal|akhir}_{awal|akhir}.csv` (sisi bertanggal menggantikan `awal`/`akhir`).

Ekspor memakai **filter identik** dengan tampilan (tanggal, periode, `asOfDate`), sehingga CSV = layar.

## Otorisasi

- Seluruh GET laporan (termasuk ekspor CSV) memakai policy **`Authenticated`** — Administrator, Accountant, dan Viewer semuanya boleh membaca; anonim menerima **401**, dan halaman web dialihkan ke `/login`. Tidak ada verb tulis pada rute laporan.
- Mutasi catatan CALK memakai **`AccountingWriter`** (Administrator/Accountant) + **`CsrfEndpointFilter`** + audit log (`FinancialNoteCreated/Updated/Deleted` ditambahkan ke whitelist `AuditWriter`) — data dan audit ter-commit atomik. Viewer menerima **403**. Validasi judul/konten mengembalikan **400**; catatan hilang **404**.
- UI menyembunyikan kontrol tulis untuk Viewer (kebijakan UX saja; otoritas tetap di backend), dan menampilkan petunjuk "Hanya Administrator dan Accountant yang dapat mengubah catatan."

## Contoh perhitungan (langkah demi langkah)

### Contoh 1 — Posisi Keuangan tanpa filter (data uji integrasi)

Σ saldo seluruh akun non-header (semua jurnal Posted/Reversed, Draft dikecualikan): Aset `12.501.234,56` = Liabilitas `1.500.000,00` + Ekuitas `11.001.234,56` (modal `0` + saldo laba `0` + **Laba/Rugi Periode Berjalan `1.001.234,56`**), `difference = 0` → `isBalanced = true`. Kelompok `ASET LANCAR = 12.501.234,56`, `LIABILITAS JANGKA PENDEK = 1.500.000,00`. Piutang tampil `−3.765,44` (abnormal, tidak disembunyikan).

### Contoh 2 — Titik waktu `asOfDate=2026-01-18`

Saldo kumulatif hingga 18 Januari: Aset `15.001.234,56`, Ekuitas `15.001.234,56`, laba berjalan `5.001.234,56`. Dengan `fiscalPeriodId` Januari (tanpa tanggal eksplisit), `asOf` terisi `2026-01-31` → Aset `13.001.234,56`. Tanggal eksplisit + periode bersama-sama → tanggal menang.

### Contoh 3 — Laba Rugi seluruh masa & periode rugi

Tanpa filter: `totalRevenue 5.001.234,56 − totalExpense 4.000.000,00 = profit 1.001.234,56` (`isProfit = true`). Pada `2026-01-20` (hanya beban `2.000.000,00`, tanpa pendapatan): `profit = −2.000.000,00` — nilai negatif dipertahankan (`isProfit = false`), banner `Rugi periode berjalan …` dengan `role="alert"`.

### Contoh 4 — Presisi 2 desimal

Jurnal `1.234,56` → `totalRevenue = 1.234,56`, `profit = 1.234,56`, tampil `Rp1.234,56`, di CSV `1234.56` — nol pembulatan di mana pun.

### Contoh 5 — Data tidak seimbang (§6.4, tanpa auto-balance)

Disisipkan jurnal Posted dengan total entri `1.000/1.000` (lolos `CK_JournalEntries_PostedBalanced`) tetapi barisnya debit `1.500` vs kredit `1.000` → `difference = 500`, `isBalanced = false`, banner `TIDAK SEIMBANG — selisih Rp500,00` dengan `role="alert"`, jumlah jurnal **tetap** (tidak ada jurnal penyeimbang otomatis).

### Contoh 6 — Uji ujung-ke-ujung (template COA 28 akun)

Kas `1.000.000,00` = Liabilitas `0` + Ekuitas `1.000.000,00` (laba `1.000.000,00`); Laba Rugi `1.500.000,00 − 500.000,00 = 1.000.000,00`; kelompok `ASET LANCAR Rp1.000.000,00` dan `ASET TIDAK LANCAR Rp0,00`. Jurnal reversal neto nol; jurnal Draft tidak terhitung.

## Frontend

Rute `/reports/financial-statements` (`financial-statements.tsx`, tipe di `statement-types.ts` yang disinkronkan dengan `StatementContracts.cs`):

- Tiga tab (`role="tab"`, `aria-selected`) dengan **deep link `?tab=position|income|calk`**; tab Arus Kas tidak ada — footer halaman menjelaskan alasan absennya.
- Filter per tab (tanggal/periode), **guard urutan respons** (`requestIdRef`) agar fetch basi tidak menimpa hasil lebih baru, validasi rentang (amber `Tanggal mulai tidak boleh lebih besar dari tanggal akhir.` tanpa duplikat error merah), serta label rentang/periode yang selalu ikut berubah.
- Tabel bagian-kelompok-baris yang dapat diakses (`scope` pada header, header kolom eksplisit), banner status (`Seimbang` / `TIDAK SEIMBANG` `role="alert"` / `Laba`/`Rugi periode berjalan`), format IDR, dan **drill-down ke Buku Besar** yang membawa `accountId` plus `endDate`/`fiscalPeriodId` laporan asal.
- Tab CALK: kartu profil + dasar, tabel rincian bertelusur, dan CRUD catatan (`Catatan baru`/`Ubah`/`Hapus` dengan `window.confirm`) yang hanya muncul untuk penulis; status memuat/kosong/galat ditampilkan untuk ketiga tab.
- Kontrol ekspor CSV dibungkus `print:hidden`; halaman ramah cetak (tabel blok, tanpa elemen interaktif yang perlu disembunyikan manual).

## Pengujian

- **Unit** (`StatementRulesTests`, 35 total unit): persamaan termasuk selisih eksak, tata letak bagian/kelompok + total terderivasi, aturan tanda laba (negatif ≠ absolut), laba di dalam ekuitas.
- **Integrasi** (`Phase5FinancialStatementsTests`, 22 baru; 105 total): ketiga laporan + filter (asOf/periode/rentang, tanggal eksplisit menang), konsistensi dengan Neraca Saldo/Buku Besar atas jurnal identik, ekspor CSV (BOM, header, total, nama berkas), CALK (perusahaan/dasar/rincian tanpa saldo nol + saldo abnormal), CRUD catatan (400/401/403/404, audit, CSRF), matriks otorisasi tiga peran + anonim, jaminan read-only, dan kasus §6.4 (`difference == 500`, jumlah jurnal tetap).
- **Frontend**: `npm run lint` (0 masalah), `npx tsc --noEmit` (0), `npm run build` (18 halaman).
- **E2E** headless Chrome: **82/82 check** — lihat `docs/TESTING.md` bagian Phase 5 untuk cakupan penuh.

## Di luar ruang lingkup

- **Laporan Arus Kas** (menunggu Phase 6 — modul kas/bank), klasifikasi arus berbasis asumsi apa pun.
- Penyimpanan angka laporan, cache laporan, atau kalkulator khusus di sisi klien (backend selalu sumber hitungan).
- Penyimbangan/penyesuaian otomatis, jurnal penutup, dan aksi periode-akhir (Phase 10).
- Modul transaksi lain: kas/bank (6), piutang/utang (7), penjualan/pembelian (8), aset tetap (9).
