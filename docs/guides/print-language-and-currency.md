# Bahasa cetak dan mata uang

## Bahasa cetak

Dokumen ringkas ([daftarnya](compact-print.md)) dicetak dalam bahasa Indonesia. Urutan pilihannya:

1. pilihan **Bahasa Indonesia / English** di halaman cetak (`?lang=en`, juga di `/api/print/{doctype}/{name}/pdf?lang=en`);
2. **Print language** di pelanggan atau pemasok (tab Commercial);
3. `Print:Language` di `appsettings.json` (`id` atau `en`; bawaan `id`).

Lampiran PDF pada email mengikuti nomor 2 dan 3.

- Yang diterjemahkan: judul, label, pilihan, tanda tangan, catatan kaki, dan nomor halaman. Teks yang Anda ketik (nama barang, catatan, ketentuan) dicetak apa adanya.
- Versi English memakai format angka dan tanggal English, dan tidak mencetak terbilang.
- Tata letak lama yang tidak ringkas tetap memakai teks aslinya, kecuali diminta dengan `?lang=`.
- Format HTML buatan sendiri tidak diterjemahkan dan tetap mencetak `Rp`.

### Mengganti kata

Kata khusus cetakan ada di `src/Apps.Erp/Metadata/print.id.translations.json`, dengan awalan `print:` supaya form tidak ikut berubah. Per tenant bisa diganti di halaman terjemahan dengan kunci yang sama. Yang paling khusus dipakai dulu:

| Kunci | Berlaku untuk |
|---|---|
| `print:SalesInvoice.posting_date` | satu field di satu DocType |
| `print:Posting date` | semua cetakan |
| `Posting date` | cetakan dan layar |

## Mata uang di layar

Nilai di dokumen USD sekarang tampil `USD 1.750`, bukan `Rp1.750`, di form, tabel barang, daftar, kanban, pencarian, beranda, kotak masuk, dan ESS. Yang tetap rupiah: nilai pembukuan (`base_...`), harga pokok, dan nilai stok.

Di tempat yang tidak mengetahui mata uang dokumennya (pembuat laporan, chip filter), angka tampil tanpa simbol. Laporan bawaan tidak berubah.

DocType buatan sendiri: isi **Currency code from field** pada field Currency (`currencyField` di metadata) dengan `currency`, atau `parent.currency` di tabel anak. Kosong = rupiah.

Isian nilai uang kini memakai koma desimal. Sebelumnya `12.5` yang diedit bisa terbaca `125`. Aturannya: `1.234.567` dan `12.500` = ribuan; `12,5` dan `12.50` = desimal.

## Daftar cek

### Bahasa cetak

| Cek | DocType | Perubahan |
|---|---|---|
| [ ] | `Customer` | field baru **Print language** |
| [ ] | `Vendor` | field baru **Print language** |
| [ ] | `BlanketOrder` | bahasa mengikuti pelanggan/pemasok |
| [ ] | `DeliveryNote` | bahasa mengikuti pelanggan/pemasok |
| [ ] | `GoodsReceipt` | bahasa mengikuti pelanggan/pemasok |
| [ ] | `PaymentEntry` | bahasa mengikuti pelanggan/pemasok |
| [ ] | `PurchaseDebitNote` | bahasa mengikuti pelanggan/pemasok |
| [ ] | `PurchaseInvoice` | bahasa mengikuti pelanggan/pemasok |
| [ ] | `PurchaseOrder` | bahasa mengikuti pelanggan/pemasok |
| [ ] | `PurchaseReturn` | bahasa mengikuti pelanggan/pemasok |
| [ ] | `Quotation` | bahasa mengikuti pelanggan/pemasok |
| [ ] | `SalesCreditNote` | bahasa mengikuti pelanggan/pemasok |
| [ ] | `SalesInvoice` | bahasa mengikuti pelanggan/pemasok |
| [ ] | `SalesOrder` | bahasa mengikuti pelanggan/pemasok |
| [ ] | `SalesReturn` | bahasa mengikuti pelanggan/pemasok |
| [ ] | `SupplierQuotation` | bahasa mengikuti pelanggan/pemasok |

`ExpenseClaim`, `JournalEntry`, `PickList`, `PurchaseRequest`, `RequestForQuotation`, dan `StockEntry` memakai bahasa bawaan, karena tidak punya satu penerima.

### Mata uang

| Cek | DocType | Field yang mengikuti mata uang dokumen |
|---|---|---|
| [ ] | `BlanketOrderItem` | `rate` |
| [ ] | `GradePayRange` | `min_salary`, `mid_salary`, `max_salary` |
| [ ] | `ITContract` | `contract_value` |
| [ ] | `ITSoftwareLicense` | `cost` |
| [ ] | `InvoicePaymentSchedule` | `payment_amount` |
| [ ] | `ItemPrice` | `rate` |
| [ ] | `JournalEntry` | `total_debit`, `total_credit`, `difference` |
| [ ] | `JournalEntryLine` | `debit`, `credit` |
| [ ] | `Opportunity` | `amount`, `lines_total`, `weighted_amount` |
| [ ] | `OpportunityLine` | `rate`, `amount` |
| [ ] | `PaymentEntry` | `paid_amount`, `total_allocated`, `total_deductions`, `unallocated_amount` |
| [ ] | `PaymentEntryDeduction` | `amount` |
| [ ] | `PaymentEntryReference` | `outstanding_amount`, `allocated_amount` |
| [ ] | `PurchaseDebitNote` | `total`, `vat_amount`, `grand_total`, `wht_amount`, `payable_amount`, `outstanding_amount`, `tax_base`, `wht_base` |
| [ ] | `PurchaseInvoice` | `total`, `vat_amount`, `grand_total`, `wht_amount`, `payable_amount`, `outstanding_amount`, `tax_base`, `wht_base` |
| [ ] | `PurchaseInvoiceItem` | `rate`, `amount`, `taxable_amount`, `wht_base` |
| [ ] | `PurchaseOrder` | `total`, `vat_amount`, `grand_total`, `tax_base`, `received_amount`, `billed_amount` |
| [ ] | `PurchaseOrderItem` | `rate`, `amount`, `taxable_amount` |
| [ ] | `Quotation` | `total`, `vat_amount`, `grand_total`, `tax_base` |
| [ ] | `QuotationItem` | `rate`, `amount`, `taxable_amount` |
| [ ] | `SalesCreditNote` | `total`, `vat_amount`, `grand_total`, `outstanding_amount`, `tax_base` |
| [ ] | `SalesInvoice` | `total`, `vat_amount`, `grand_total`, `outstanding_amount`, `tax_base` |
| [ ] | `SalesInvoiceItem` | `rate`, `amount`, `taxable_amount` |
| [ ] | `SalesOrder` | `total`, `vat_amount`, `grand_total`, `tax_base`, `billed_amount` |
| [ ] | `SupplierQuotation` | `total` |
| [ ] | `SupplierQuotationItem` | `rate`, `amount` |
