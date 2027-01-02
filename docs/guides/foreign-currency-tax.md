# Pajak untuk invoice mata uang asing

Faktur pajak dan bukti potong selalu dalam **rupiah**. DPP, PPN, dan dasar PPh dari invoice valuta asing dikalikan **kurs pajak (KMK)**, bukan kurs pembukuan. Dasarnya Pasal 21 PP 44/2022: kurs Menteri Keuangan yang berlaku saat faktur pajak seharusnya dibuat.

## Mengisi kurs

| Kurs | Rate type | Kapan diisi |
|---|---|---|
| Kurs pajak | `Tax Rate (KMK)` | minggu yang ada transaksi valuta asing |
| Kurs pembukuan | `BI Middle Rate` | tanggal yang ada transaksi valuta asing |

Isi di **Currency Exchange Rate**, dari USD ke IDR. Kurs pajak ada di [halaman Kementerian Keuangan](https://fiskal.kemenkeu.go.id/informasi-publik/kurs-pajak).

- **Valid until** (hanya kurs pajak): kosongkan, nanti terisi hari Selasa pertama sejak Rate date, karena kurs berlaku Rabu sampai Selasa. Ubah jika KMK berlaku dua pekan, misalnya saat libur Idulfitri. Kurs yang sudah lewat tidak dipakai.
- **Pengingat:** jika mata uang di invoice 60 hari terakhir belum punya kurs pajak yang berlaku, peran Finance-Treasury, Finance-Admin, dan Finance-Tax mendapat satu notifikasi per minggu. Yang boleh mengisi kurs: Finance-Treasury dan Finance-Admin.
- **Kurs pembukuan yang lama:** dokumen memakai kurs terakhir dan menampilkan peringatan jika umurnya lebih dari 3 hari. Batasnya diatur di Accounting Settings, **Warn when the exchange rate is older than (days)**; 0 = tanpa peringatan.

### Impor file Excel

Tidak perlu mengetik satu per satu. Buka **Currency Exchange Rate > Import**, lalu pilih file Excel apa adanya di kotak **Import downloaded rates**:

| File | Tanggal | Disimpan sebagai |
|---|---|---|
| Kurs Pajak ([Kemenkeu](https://fiskal.kemenkeu.go.id/informasi-publik/kurs-pajak)) | dari "Periode berlaku" di file; mengisi Rate date dan Valid until | `Tax Rate (KMK)` |
| Kurs Transaksi ([Bank Indonesia](https://www.bi.go.id/id/statistik/informasi-kurs/transaksi-bi/default.aspx)) | **wajib diisi**: salin tanggal "Update Terakhir" di atas tabel kurs, karena tidak ada di file | `BI Middle Rate` = (jual + beli) / 2 |

- **Yen:** kedua sumber menulis kurs per 100 yen. FrogFrame menyimpannya per 1 yen. File Kemenkeu tidak menyebut satuan ini, jadi periksa barisnya di layar.
- Hanya mata uang yang aktif di daftar **Currency** yang disimpan; yang lain dilewati.
- Mengimpor file yang sama dua kali tidak membuat data ganda. Kurs yang berbeda di tanggal yang sama diganti, dan nilai lamanya ditampilkan dulu.
- Perubahan lebih dari 10% dari kurs sebelumnya diberi tanda.
- Contoh file ada di `docs/examples/exchange-rates/`.

Pengambilan otomatis tanpa file belum ada. Kementerian Keuangan punya [API kurs](https://fiskal.kemenkeu.go.id/layanan/layanan-api-nilai-kurs) gratis untuk badan hukum; tokennya diajukan lewat email.

## Kurs yang dipakai

| Rate source | Kapan |
|---|---|
| Original tax invoice | nota kredit/debit: sama dengan kurs faktur pajak asalnya |
| Tax Rate (KMK) | kurs KMK pada **Tax rate date** (bawaan: tanggal invoice) |
| Invoice rate | kurs KMK belum ada; hanya sementara, **faktur pajak dan bukti potong tidak bisa di-submit** |
| Manual | Anda mengetik kurs sendiri, misalnya sesuai faktur pajak dari pemasok |

- Jika faktur pajak seharusnya dibuat di tanggal lain (uang muka, barang dikirim lebih dulu), ubah **Tax rate date**.
- Untuk kembali dari kurs manual, pilih Rate source `Tax Rate (KMK)` lalu simpan.
- Untuk memakai kurs invoice dengan sengaja, pilih `Manual`.
- Invoice rupiah tidak berubah.

## Dokumen lama

Draft diperbaiki saat disimpan ulang. Dokumen yang sudah di-submit tidak diubah otomatis. Di laporan VAT Register dan Withholding Tax Register, kolom **Invoice currency** yang kosong berarti dokumen dibuat sebelum perbaikan ini. (Bukti potong dari pelanggan memang selalu kosong: nilainya Anda ketik sendiri dalam rupiah.) Periksa yang berasal dari invoice valuta asing, lalu batalkan dan buat ulang. Jika masa pajaknya sudah dilaporkan, tanyakan dulu ke bagian pajak.

## Buku besar

Jurnal invoice tetap memakai kurs invoice. Saldo akun PPN dan PPh bisa berbeda dari laporan pajak sebesar selisih kedua kurs, dan perlu jurnal penyesuaian.

## Daftar cek

| Cek | Dokumen | Perubahan |
|---|---|---|
| [ ] | `TaxInvoice` | bagian baru **Tax rate**: Invoice currency, Tax rate date, Tax exchange rate, Rate source; DPP dan PPN dalam rupiah |
| [ ] | `WithholdingCertificate` | bagian yang sama; Gross income dalam rupiah untuk potongan dari invoice pembelian |
| [ ] | VAT Register | kolom Invoice currency, Tax exchange rate, Rate source |
| [ ] | Withholding Tax Register | kolom yang sama |
| [ ] | `CurrencyExchangeRate` | field baru **Valid until** |
| [ ] | `AccountingSettings` | field baru **Warn when the exchange rate is older than (days)** |
| [ ] | Invoice, pesanan pembelian, pembayaran, jurnal, penerimaan barang | peringatan jika kurs pembukuan sudah lama |
| [ ] | Notifikasi | pengingat kurs pajak yang belum diisi |
| [ ] | `CurrencyExchangeRate` | impor file Kemenkeu dan BI; field baru **Reference** (nomor KMK, atau kurs jual dan beli BI) |
