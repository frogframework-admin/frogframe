# Panduan Pembukuan & Pola Jurnal ERP (Bookkeeping Playbook)

Panduan ini menjadi acuan praktis bagi pengguna keuangan dan **AI Assistant** untuk menentukan **DocType yang tepat** serta pasangan akun **Debit dan Kredit** di FrogFrame sesuai aturan validasi (*hook*) aplikasi dan standar akuntansi Indonesia (PSAK / Coretax).

> **Prinsip Emas Pembukuan di FrogFrame**
> 1. **Selalu cek Chart of Accounts (`Account`) aktual milik perusahaan** sebelum merekomendasikan kode/nama akun. Gunakan filter `root_type` (`Asset`, `Liability`, `Equity`, `Income`, `Expense`) atau kata kunci agar tidak terpotong batas pencarian.
> 2. **Patuhi aturan *Control Account* (`JournalEntryHook`):** Akun dengan `is_control_account = true` (seperti `1121` Piutang Usaha, `2110` Hutang Usaha, `2130` Hutang Gaji, `2180` Hutang Komisi) **tidak boleh** dijurnal manual lewat `JournalEntry`, kecuali `voucher_type = "Opening Balance"`. Gunakan `PurchaseInvoice`, `SalesInvoice`, dan `PaymentEntry`.
> 3. **Perhatikan `requires_cost_center = true`:** Akun beban operasional (`6xxx`) mewajibkan pengisian `cost_center` saat disimpan/di-submit.
> 4. **Dokumen berstatus `Draft` belum masuk Buku Besar (GL):** Jurnal baru terbentuk setelah dokumen di-**Submit** (`docstatus = 1`).

---

## 1. Alur Rekomendasi Cepat (Pilih DocType yang Tepat)

| Kebutuhan Transaksi | DocType yang Dipakai | Kenapa Bukan `JournalEntry` Manual? |
|---|---|---|
| Tagihan vendor (barang/jasa/cloud/sewa) yang dibayar tempo atau perlu riwayat vendor & pajak | `PurchaseInvoice` → `PaymentEntry` | Akun Hutang Usaha (`2110`) adalah *control account* dan perlu pelacakan AP Aging, PPN Masukan, serta PPh 23. |
| Biaya operasional langsung autodebit bank/kartu kredit atau biaya admin bank (tanpa AP vendor) | `JournalEntry` | Tidak menyentuh akun kontrol Hutang Usaha; langsung Debit Beban / Kredit Bank atau Kas. |
| Biaya dibayar di muka untuk multi-periode (sewa cloud/SaaS tahunan, sewa kantor, asuransi) | `PurchaseInvoice` (atau `JournalEntry`) + `DeferredSchedule` → `DeferredRecognitionRun` | Jadwal amortisasi bulanan tercatat otomatis dan rapi per periode akuntansi. |
| Pembelian barang stok dengan PO & penerimaan gudang | `PurchaseOrder` → `GoodsReceipt` → `PurchaseInvoice` → `PaymentEntry` | Memastikan *3-way matching* dan pencocokan akun perantara GRNI (`2170`). |
| Pembelian aset tetap (laptop, mesin, kendaraan) | `PurchaseInvoice` → `Asset` → `DepreciationRun` | Aset tercatat di daftar aset tetap dan penyusutan bulanan berjalan otomatis. |
| Reimburse atau kasbon perjalanan dinas karyawan | `EmployeeAdvance` / `ExpenseClaim` → `PaymentEntry` | Terhubung ke data karyawan, *approval workflow*, dan pelunasan uang muka otomatis. |
| Penagihan ke pelanggan (barang atau jasa) | `SalesInvoice` → `PaymentEntry` | Akun Piutang Usaha (`1121`) adalah *control account* dan memicu AR Aging serta Faktur Pajak (`TaxInvoice`). |
| Biaya akrual akhir bulan (tagihan belum datang, mis. listrik/cloud bulan berjalan) | `JournalEntry` (`auto_reverse = true`) | Memakai akun `2160` Accruals dan otomatis balik jurnal di awal bulan berikutnya. |

---

## 2. Skenario Transaksi & Jurnal Debit / Kredit

*Catatan: Kode akun di bawah mengacu pada CoA bawaan FrogFrame. Jika perusahaan memiliki akun yang lebih spesifik (misalnya `Beban Cloud / Server` di bawah `6210` atau `6000`), utamakan akun aktual yang ada di master `Account` tenant.*

### A. Sewa Cloud, Server & Langganan SaaS (Contoh: AWS, GCP, VPS, Microsoft 365)

Sebelum mencatat, pastikan 3 hal: **(1) skema pembayaran** (bulanan *pay-as-you-go* vs bayar di muka tahunan/*Reserved Instance*), **(2) cara bayar** (tagihan vendor/invoice vs autodebit bank/kartu kredit), dan **(3) perlakuan PPN PMSE & mata uang (USD/IDR)**.

#### 1) Skema Bulanan (*Pay-as-you-go*) via Tagihan Vendor (`PurchaseInvoice` + `PaymentEntry`)
Direkomendasikan jika ingin jejak transaksi per vendor (AWS), multi-mata uang USD, dan pencatatan PPN Masukan (PMSE).

* **Saat `PurchaseInvoice` di-Submit** *(gunakan `Item` non-stok / expense dengan `update_stock = false`)*:
  * **Debit:** Beban Cloud / Server atau `6210` Beban Listrik, Air & Internet *(wajib isi `cost_center`)*
  * **Debit:** `1151` PPN Masukan *(hanya jika faktur PPN PMSE valid & dikreditkan; jika tidak dikreditkan, gabungkan ke akun Beban)*
  * **Kredit:** `2110` Hutang Usaha IDR *(atau akun Hutang Usaha USD sesuai `credit_to`)*
* **Saat `PaymentEntry` (`payment_type = "Pay"`) di-Submit:**
  * **Debit:** `2110` Hutang Usaha IDR
  * **Kredit:** `1112` Bank BCA Operasional *(atau rekening bank/kartu kredit perusahaan yang dipakai)*
  * *(Jika tagihan dalam USD dan kurs bayar berbeda dengan kurs faktur, selisih kurs otomatis masuk ke `8200` Keuntungan / Kerugian Selisih Kurs).*

#### 2) Skema Bulanan Langsung Autodebit Bank / Kartu Kredit (`JournalEntry`)
Cocok bila tidak perlu mencatat utang vendor terlebih dahulu.

* **Saat `JournalEntry` di-Submit:**
  * **Debit:** Beban Cloud / Server atau `6210` Beban Listrik, Air & Internet *(wajib isi `cost_center`)*
  * **Kredit:** `1112` Bank BCA Operasional *(atau akun Bank / Hutang Kartu Kredit non-kontrol)*

#### 3) Skema Bayar di Muka Tahunan (*Prepaid / Reserved Instance / Savings Plan*)
Biaya 12 bulan tidak dibebankan sekaligus di bulan pertama, melainkan dicatat sebagai aset lancar lalu diamortisasi tiap bulan menggunakan **`DeferredSchedule`**.

* **Tahap 1 — Pengakuan awal (`PurchaseInvoice` atau `JournalEntry`):**
  * **Debit:** `1140` Biaya Dibayar Dimuka (*Prepaid Expense*)
  * **Debit:** `1151` PPN Masukan *(bila ada & dikreditkan)*
  * **Kredit:** `2110` Hutang Usaha IDR *(jika via `PurchaseInvoice`)* atau `1112` Bank Operasional *(jika langsung bayar via `JournalEntry`)*
* **Tahap 2 — Buat `DeferredSchedule`** (`schedule_type = "Deferred Expense"`, `deferred_account = 1140`, `recognition_account = Beban Cloud/6210`, isi `start_date`, `end_date`, dan `cost_center`).
* **Tahap 3 — Amortisasi bulanan via `DeferredRecognitionRun` (otomatis 1/12 per bulan):**
  * **Debit:** Beban Cloud / Server atau `6210` Beban Listrik, Air & Internet
  * **Kredit:** `1140` Biaya Dibayar Dimuka

---

### B. Pembelian Jasa Profesional / Servis (Kena PPN & Potong PPh 23)

Contoh: jasa konsultan IT, jasa audit, perawatan mesin/AC, sewa peralatan. Gunakan **`PurchaseInvoice`** dengan `vat_code` (mis. PPN) dan `wht_code` (mis. PPh 23 2%).

* **Saat `PurchaseInvoice` di-Submit:**
  * **Debit:** Akun Beban Jasa terkait *(mis. `6000` sub-akun Beban Jasa/Konsultan, isi `cost_center`)* — sebesar DPP
  * **Debit:** `1151` PPN Masukan — sebesar nilai PPN *(jika PKP & dikreditkan)*
  * **Kredit:** `2152` Hutang PPh 23 — sebesar potongan PPh 23 (2% dari DPP)
  * **Kredit:** `2110` Hutang Usaha IDR — sebesar nilai bersih yang dibayar ke vendor (`payable_amount = grand_total - wht_amount`)
* **Saat pelunasan (`PaymentEntry`):**
  * **Debit:** `2110` Hutang Usaha IDR
  * **Kredit:** `1112` Bank Operasional
* **Saat setor PPh 23 ke kas negara (`JournalEntry` / `PaymentEntry`) & terbitkan `WithholdingCertificate`:**
  * **Debit:** `2152` Hutang PPh 23
  * **Kredit:** `1112` Bank Operasional

---

### C. Pembelian Barang Dagang (Stok) vs Barang Habis Pakai (ATK)

#### 1) Barang Dagang (Stok) dengan `PurchaseOrder` & `GoodsReceipt`
* **Saat `GoodsReceipt` di-Submit:**
  * **Debit:** `1131` Persediaan Barang Dagang
  * **Kredit:** `2170` Barang Diterima Belum Ditagih (GRNI)
* **Saat `PurchaseInvoice` (mengacu ke PO, `update_stock = false`) di-Submit:**
  * **Debit:** `2170` Barang Diterima Belum Ditagih (GRNI)
  * **Debit:** `1151` PPN Masukan *(jika ada)*
  * **Kredit:** `2110` Hutang Usaha IDR

*(Jika pembelian stok langsung tanpa `GoodsReceipt`, centang `update_stock = true` dan pilih `warehouse` di `PurchaseInvoice`: **Debit** `1131` Persediaan Barang Dagang, **Kredit** `2110` Hutang Usaha IDR).*

#### 2) ATK & Barang Habis Pakai (*Consumables / Expense Item*)
Gunakan `Item` dengan `is_stock_item = false` dan `expense_account` mengarah ke akun beban ATK/operasional.
* **Saat `PurchaseInvoice` di-Submit:**
  * **Debit:** Akun Beban ATK / Operasional *(isi `cost_center`)*
  * **Kredit:** `2110` Hutang Usaha IDR

---

### D. Pembelian Aset Tetap (Laptop, Peralatan, Kendaraan)

Untuk pembelian barang bernilai material dengan masa manfaat lebih dari 1 tahun (bukan untuk dijual kembali):
* **Saat `PurchaseInvoice` di-Submit** *(arahkan akun baris ke akun Aset Tetap / CWIP)*:
  * **Debit:** `1210` Peralatan Kantor & IT *(atau `1220` Kendaraan / `1230` CWIP)*
  * **Debit:** `1151` PPN Masukan *(jika dikreditkan)*
  * **Kredit:** `2110` Hutang Usaha IDR
* **Daftarkan ke DocType `Asset`** (tautkan `purchase_invoice`), lalu jalankan **`DepreciationRun`** setiap akhir bulan:
  * **Debit:** `6300` Beban Penyusutan Aset Tetap *(isi `cost_center`)*
  * **Kredit:** `1211` Akum. Penyusutan Peralatan Kantor *(atau `1221` untuk kendaraan)*

---

### E. Reimburse & Uang Muka Karyawan (`EmployeeAdvance` & `ExpenseClaim`)

* **Pencairan uang muka (`EmployeeAdvance` + `PaymentEntry`):**
  * **Debit:** `1123` Uang Muka Karyawan (*Employee Advance*)
  * **Kredit:** `1112` Bank Operasional / `1111` Kas Kecil
* **Pertanggungjawaban biaya (`ExpenseClaim` di-Submit):**
  * **Debit:** `6400` Beban Perjalanan Dinas & Klaim Karyawan *(atau akun sesuai `ExpenseClaimType`, isi `cost_center`)*
  * **Kredit:** `1123` Uang Muka Karyawan *(sebesar `advance_settled`)*
  * **Kredit:** Akun Hutang Klaim Karyawan *(sebesar selisih `net_payable`, jika klaim > uang muka)*

---

### F. Biaya Akrual Akhir Bulan & Biaya Administrasi Bank (`JournalEntry`)

* **Biaya akrual akhir bulan** *(misalnya pemakaian AWS atau listrik bulan berjalan yang tagihannya baru terbit bulan depan — aktifkan `auto_reverse = true` dan isi `reversal_date` tanggal 1 bulan berikutnya)*:
  * **Debit:** `6210` Beban Listrik, Air & Internet *(atau Beban Cloud, isi `cost_center`)*
  * **Kredit:** `2160` Biaya yang Masih Harus Dibayar (Accruals)
* **Biaya administrasi bank / pendapatan bunga bank (dari mutasi rekening):**
  * Biaya admin bank: **Debit** `8400` Beban Administrasi Bank / **Kredit** `1112` Bank Operasional
  * Bunga bank: **Debit** `1112` Bank Operasional / **Kredit** `8100` Pendapatan Bunga Bank

---

### G. Penjualan Barang & Jasa (`SalesInvoice` & `SalesCreditNote`)

* **Saat `SalesInvoice` di-Submit:**
  * **Debit:** `1121` Piutang Usaha IDR
  * **Kredit:** `4100` Pendapatan Penjualan Produk *(atau `4200` Pendapatan Jasa & Konsultasi)*
  * **Kredit:** `2151` PPN Keluaran *(jika PKP)*
  * *(Jika `update_stock = true` pada produk stok, sistem juga otomatis memposting **Debit** `5100` HPP Barang / **Kredit** `1131` Persediaan Barang Dagang).*
* **Saat pelunasan pelanggan (`PaymentEntry`, `payment_type = "Receive"`):**
  * **Debit:** `1112` Bank Operasional
  * **Debit:** `1150` Pajak Dibayar Dimuka (PPh 23) *(jika pelanggan memotong PPh 23, tambahkan di tabel `deductions`)*
  * **Kredit:** `1121` Piutang Usaha IDR

---

## 3. Panduan Operasional untuk AI Assistant saat Menjawab Pertanyaan Pembukuan

Ketika pengguna menanyakan cara mencatat biaya, pendapatan, atau pasangan Debit/Kredit:
1. **Cari akun nyata di tenant:** Panggil `list_documents` pada DocType `Account` dengan filter `root_type` (mis. `Expense`, `Asset`, `Liability`) atau kata kunci nama akun agar kode akun yang disarankan benar-benar ada di database pengguna.
2. **Jangan sarankan jurnal yang melanggar hook:** Jangan pernah menyarankan `JournalEntry` manual ke akun kontrol (`1121`, `2110`, `2130`, `2180`) selain untuk `Opening Balance`. Arahkan ke `PurchaseInvoice`, `SalesInvoice`, atau `PaymentEntry`.
3. **Ingatkan field wajib:** Sebutkan `cost_center` bila akun beban mewajibkan pusat biaya, serta `exchange_rate` bila transaksi memakai valas (USD/SGD).
4. **Klarifikasi bila ambigu:** Jika pengguna hanya berkata *"catat biaya sewa AWS"* tanpa nominal atau skema, tampilkan saran ringkas untuk skema **bulanan** vs **prepaid tahunan**, lalu tanyakan nominal, tanggal, cara bayar, dan apakah ada PPN.
5. **Tawarkan draf otomatis:** Setelah detail lengkap dan pengguna setuju, gunakan `propose_document_insert` untuk menyiapkan kartu draf (`PurchaseInvoice`, `JournalEntry`, atau `DeferredSchedule`) agar pengguna tinggal meninjau dan menekan tombol **Create**.
