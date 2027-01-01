# Cetakan PDF ringkas

Dokumen transaksi dicetak dengan tata letak sederhana: kop surat, penerima di kanan, judul dan nomor, satu baris data penting, barang, total. **Yang tercetak hanya yang disebut di format cetaknya**, sehingga akun, harga pokok, dan status internal tidak ikut ke pelanggan atau pemasok.

Format yang Anda buat sendiri di Print Designer tetap dipakai dan tidak berubah. Untuk memakai yang ringkas, jadikan format itu bukan default atau hapus.

## Yang berubah

- Kode, nama, dan deskripsi barang digabung di satu kolom **Description**.
- Kolom yang kosong di semua baris (diskon, batch, nomor seri) dan total bernilai nol tidak dicetak.
- Jadwal pembayaran dicetak hanya jika lebih dari satu termin.
- Mata uang mengikuti dokumen: USD dicetak `USD 1.750`, bukan `Rp1.750`. Terbilang hanya untuk IDR.
- Dicetak dalam bahasa Indonesia, atau English per pelanggan/pemasok: [Bahasa cetak dan mata uang](print-language-and-currency.md). Label di tabel bawah adalah nama aslinya.
- Permintaan penawaran tidak mencetak daftar pemasok lain yang diundang.
- Dokumen lain yang belum punya format: kolom yang disembunyikan di form juga tidak dicetak.

## Daftar cek

| Cek | DocType | Judul | Data di bawah judul | Kolom tabel | Total | Tanda tangan |
|---|---|---|---|---|---|---|
| [ ] | `BlanketOrder` | Blanket Order | Valid from, Valid to, Payment terms | Description, Quantity, UOM, Agreed rate | — | — |
| [ ] | `DeliveryNote` | Delivery Note | Delivery date, Sales order, Driver, Vehicle number | Description, Quantity, UOM, Batch / lot, Serial numbers | — | Delivered by, Received by |
| [ ] | `ExpenseClaim` | Expense Claim | Employee name, Application date, Purpose, Project | Date, Expense type, Remarks, Amount | Total claimed, Deducted from advance, Payable to employee | — |
| [ ] | `GoodsReceipt` | Goods Receipt | Receipt date, Purchase order, Supplier delivery note / BAST no., Warehouse | Description, Ordered, Received now, Rejected, UOM, Batch / lot, Expires on | — | Delivered by, Received by |
| [ ] | `JournalEntry` | Journal Entry | Posting date, Voucher type, Reference no., Description | Account, Party, Line description, Debit, Credit | Total debit, Total credit | — |
| [ ] | `PaymentEntry` | Payment | Posting date, Type, Mode of payment, Company bank account, Reference/cheque/transfer no. | Document, Due date, Allocated; Type, Remarks, Amount | Paid/received amount | — |
| [ ] | `PickList` | Pick List | Pick date, Sales order, Warehouse, Picker | Description, Storage location, Quantity, UOM, Batch / lot, Picked | — | — |
| [ ] | `PurchaseDebitNote` | Debit Note | Posting date, Original invoice, Reason | Description, Quantity, UOM, Rate, Discount (%), Amount | Total before tax, PPN, Total + VAT, Tax withheld, Payable to supplier | — |
| [ ] | `PurchaseInvoice` | Purchase Invoice | Posting date, Due date, Supplier invoice no., Supplier invoice date, Purchase order | Description, Quantity, UOM, Rate, Discount (%), Amount; Due date, Remarks, Amount | Total before tax, PPN, Total + VAT, Tax withheld, Payable to supplier | — |
| [ ] | `PurchaseOrder` | Purchase Order | Order date, Delivery date, Payment terms | Description, Quantity, UOM, Rate, Discount (%), Amount | Total before tax, PPN, Total + VAT | — |
| [ ] | `PurchaseRequest` | Purchase Request | Requested by, Unit, Required by, Purpose | Description, Required by, Quantity, UOM, Estimated rate, Estimated amount | Estimated total | — |
| [ ] | `PurchaseReturn` | Purchase Return | Return date, Goods receipt, Reason | Description, Quantity, UOM, Batch / lot, Serial numbers | — | Delivered by, Received by |
| [ ] | `Quotation` | Quotation | Date, Valid until, Payment terms | Description, Quantity, UOM, Rate, Discount (%), Amount | Total before tax, PPN, Total + VAT | — |
| [ ] | `RequestForQuotation` | Request for Quotation | RFQ date, Response deadline | Description, Required by, Quantity, UOM | — | — |
| [ ] | `SalesCreditNote` | Credit Note | Posting date, Original invoice, Reason | Description, Quantity, UOM, Rate, Discount (%), Amount | Total before tax, PPN, Total + VAT | — |
| [ ] | `SalesInvoice` | Invoice | Posting date, Due date, Customer PO no., Sales order | Description, Quantity, UOM, Rate, Discount (%), Amount; Due date, Remarks, Amount | Total before tax, PPN, Total + VAT | — |
| [ ] | `SalesOrder` | Sales Order | Order date, Delivery date, Customer PO no., Payment terms | Description, Quantity, UOM, Rate, Discount (%), Amount | Total before tax, PPN, Total + VAT | — |
| [ ] | `SalesReturn` | Sales Return | Return date, Delivery note, Reason | Description, Quantity, UOM, Condition, Batch / lot, Serial numbers | — | Returned by, Received by |
| [ ] | `StockEntry` | Stock Entry | Posting date, Purpose, From warehouse, To warehouse | Description, Quantity, UOM, Batch / lot, Serial numbers | — | Issued by, Received by |
| [ ] | `SupplierQuotation` | Supplier Quotation | Quotation date, Valid until, Payment terms | Description, Quantity, UOM, Quoted rate, Discount (%), Amount, Lead time (days) | Total | — |

## Mengatur sendiri

Di metadata DocType, bagian `printFormat`:

```json
{
  "title": "Delivery Note",
  "compact": true,
  "party": [
    {
      "field": "customer",
      "addressLink": "primary_address",
      "addressLines": [
        "address_line1",
        "address_line2",
        "city province postal_code",
        "country"
      ],
      "fields": [
        "phone",
        "tax_id"
      ]
    }
  ],
  "infoFields": [
    "posting_date",
    "sales_order",
    "driver_name",
    "vehicle_no"
  ],
  "tableColumns": {
    "items": [
      "qty",
      "uom",
      "batch_no",
      "serial_nos"
    ]
  },
  "lineText": {
    "items": {
      "code": "item",
      "title": "item_name",
      "label": "Description"
    }
  },
  "sections": [
    {
      "title": "Notes",
      "fields": [
        "remarks"
      ]
    }
  ],
  "signLines": [
    "Delivered by",
    "Received by"
  ],
  "footerNote": "Goods received in good condition."
}
```

| Properti | Guna |
|---|---|
| `compact` | Memakai tata letak ringkas. Tabel hanya dicetak jika ada di `tableColumns` |
| `party` | Penerima. Entri pertama yang terisi dipakai, misalnya pelanggan, lalu lead |
| `infoFields` | Data di bawah judul; yang kosong dilewati |
| `lineText` | Kode, nama, dan deskripsi baris dalam satu kolom |
| `onlyWhenSeveralRows` | Tabel yang dicetak hanya jika barisnya lebih dari satu |
| `signLines` | Tempat tanda tangan basah |

Di Print Designer pilihan ini bernama **Compact layout**.
