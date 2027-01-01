# Form transaksi yang dirapikan

Daftar cek manual. **Tidak ada field yang dihapus atau diganti nama**: hanya letak, visibilitas, dan teks bantuannya yang berubah, sehingga dokumen lama tetap terbaca. Pengecualiannya empat aturan wajib isi di bagian "Aturan wajib isi".

Kalau sebuah DocType pernah diubah lewat editor di layar admin, letak hasil ubahan Anda tetap dipakai dan bisa berbeda dari daftar ini.

## Yang berubah di semua form

- **Total** menjadi blok ringkas di kanan bawah. Kode PPN dipilih di situ.
- **Company** terisi sendiri dan tidak tampil jika pengguna hanya bisa memilih satu perusahaan.
- **Exchange rate** dan total dalam mata uang fungsional hanya tampil jika mata uangnya bukan IDR atau kursnya bukan 1. Jika mata uang dasar perusahaan bukan IDR, ubah `visibleWhen` field tersebut.
- **Tabel barang** hanya menampilkan kolom utama. Tombol **Columns** menampilkan sisanya, dan pilihan itu diingat di browser. Kolom tersembunyi muncul sendiri jika ada kesalahan di sana, atau jika ada diskon atau centang yang terisi.
- Field yang jarang dipakai pindah ke tab **More info** (Info lain).

## Aturan wajib isi

| DocType | Field | Sekarang |
|---|---|---|
| Sales Invoice, Purchase Invoice | Due date | Boleh kosong: dihitung dari termin, atau sama dengan tanggal faktur |
| Sales Invoice Item | Income account | Boleh kosong: dari barang, grup barang, lalu perusahaan. Tetap ditolak jika semuanya kosong |
| Purchase Invoice Item | Expense account | Sama seperti di atas |

## A. Tata letak form berubah (15 DocType)

### [ ] Delivery Note (`DeliveryNote`)

- **Layar utama:** Company, Customer, Sales order, Delivery date, Warehouse, Scan barcode, Items
- **Total:** Total quantity
- **Tab Shipping:** Shipping address, Driver, Vehicle number, Shipment
- **Tab More info:** Customer name, Pick list, Billing, Remarks

### [ ] Expense Claim (`ExpenseClaim`)

- **Layar utama:** Employee, Purpose, Application date, Project, Expenses
- **Total:** Total claimed, Advance settled, Deducted from advance, Payable to employee
- **Tab More info:** Employee name, Company, Approver, Project approver (Dotted-line), Cost center, Employee payable account, Allocate cost center per item, Payment status

### [ ] Goods Receipt (`GoodsReceipt`)

- **Layar utama:** Purchase order, Supplier, Supplier delivery note / BAST no., Receipt date, Warehouse, Items
- **Tab More info:** Company, Received by, Delivery note / BAST

### [ ] Journal Entry (`JournalEntry`)

- **Layar utama:** Company, Voucher type, Description, Posting date, Reference no., Transaction currency, Exchange rate to functional currency, Journal lines
- **Total:** Total debit, Total credit, Difference, Total debit (functional), Total credit (functional)
- **Tab More info:** Reference date, Supporting document, Auto reverse, Reversal date, Reversal of

### [ ] Payment (`PaymentEntry`)

- **Layar utama:** Company, Type, Party type, Party, Company bank account, Target account, Posting date, Paid/received amount, Currency, Exchange rate, Mode of payment, Reference/cheque/transfer no., Allocations to documents, Deductions (withholding tax, bank charges)
- **Total:** Amount (functional), Total allocated, Total deductions, Unallocated (advance)
- **Tab More info:** Receivable/payable account, Reference/cheque due date, Notes, Payment run, Transfer receipt

### [ ] Purchase Debit Note (`PurchaseDebitNote`)

- **Layar utama:** Company, Supplier, Original invoice, Posting date, Reason, Returned/corrected items
- **Total:** Total before tax, VAT code, PPN, Total + VAT, Tax withheld, Payable to supplier, Total (functional currency), Outstanding amount, Payment status
- **Tab Tax:** VAT rate, Tax base factor, DPP, Tax invoice no., Withholding tax code, Withholding tax rate, Withholding tax base
- **Tab More info:** Supplier name, Due date, Currency, Exchange rate, Supplier return, Payable account, Default cost center, Project, Update stock, Warehouse, Notes

### [ ] Purchase Invoice (`PurchaseInvoice`)

- **Layar utama:** Company, Supplier, Supplier invoice no., Supplier invoice date, Purchase order, Posting date, Payment terms, Due date, Currency, Exchange rate, Item
- **Total:** Total before tax, VAT code, PPN, Total + VAT, Tax withheld, Payable to supplier, Total (functional currency), Outstanding amount, Payment status
- **Tab Tax:** VAT rate, Tax base factor, DPP, Tax invoice no., Withholding tax code, Withholding tax rate, Withholding tax base
- **Tab Terms:** Payment schedule
- **Tab More info:** Supplier name, Hold payments, Payable account, Default cost center, Project, Update stock, Warehouse, Notes, Supplier invoice (scan)

### [ ] Purchase Order (`PurchaseOrder`)

- **Layar utama:** Company, Supplier, Purchase request, Order date, Delivery date, Payment terms, Currency, Exchange rate, Items
- **Total:** Total before tax, VAT code, PPN, Total + VAT, Total in company currency
- **Tab Tax:** VAT rate, Tax base factor, DPP
- **Tab Terms:** Terms
- **Tab More info:** Supplier name, Supplier quotation, Blanket order, Price list, Received (before tax), Billed (before tax), Receipt, Billing

### [ ] Purchase Request (`PurchaseRequest`)

- **Layar utama:** Company, Requested by, Purpose, Required by, Suggested supplier, Items
- **Total:** Estimated total
- **Tab More info:** Requester name, Unit, Cost center, Project, Approver, Project approver (Dotted-line), Replenishment plan, Order status

### [ ] Quotation (`Quotation`)

- **Layar utama:** Company, Customer, Lead, Addressed to, Date, Valid until, Payment terms, Currency, Item
- **Total:** Total before tax, VAT code, PPN, Total + VAT
- **Tab Tax:** VAT rate, Tax base factor, DPP
- **Tab Terms:** Terms & conditions
- **Tab More info:** Customer name, Opportunity, Price list, Owner (sales), Team/unit

### [ ] Sales Credit Note (`SalesCreditNote`)

- **Layar utama:** Company, Customer, Original invoice, Posting date, Reason, Returned/corrected items
- **Total:** Total before tax, VAT code, PPN, Total + VAT, Total (functional currency), Outstanding amount, Payment status
- **Tab Tax:** VAT rate, Tax base factor, DPP, Tax invoice no.
- **Tab More info:** Customer name, Due date, Currency, Exchange rate, Customer return, Receivable account, Default cost center, Project, Update stock, Warehouse, Notes

### [ ] Sales Invoice (`SalesInvoice`)

- **Layar utama:** Company, Customer, Customer PO no., Posting date, Payment terms, Due date, Currency, Exchange rate, Item
- **Total:** Total before tax, VAT code, PPN, Total + VAT, Total (functional currency), Outstanding amount, Payment status
- **Tab Tax:** VAT rate, Tax base factor, DPP, Tax invoice no.
- **Tab Terms:** Payment schedule
- **Tab More info:** Quotation, Sales order, Delivery note, Customer name, Sales rep, Price list, Receivable account, Default cost center, Project, Update stock, Warehouse, Notes, Attachment

### [ ] Sales Order (`SalesOrder`)

- **Layar utama:** Company, Customer, Customer PO no., Order date, Delivery date, Payment terms, Currency, Item
- **Total:** Total before tax, VAT code, PPN, Total + VAT
- **Tab Tax:** VAT rate, Tax base factor, DPP
- **Tab Terms:** Terms & conditions
- **Tab More info:** Customer name, Quotation, Price list, Owner (sales), Team/unit, Billed (before tax), Billing status, Delivery

### [ ] Stock Entry (`StockEntry`)

- **Layar utama:** Company, Purpose, Dispatch being received, Posting date, From warehouse, To warehouse, Scan barcode, Items
- **Total:** Total value
- **Tab More info:** Offset account, Cost center, Remarks

### [ ] Supplier Quotation (`SupplierQuotation`)

- **Layar utama:** Company, Supplier, Request for quotation, Quotation date, Valid until, Payment terms, Currency, Items
- **Total:** Total
- **Tab Terms:** Terms
- **Tab More info:** Supplier name, Purchase request

## B. Kolom tabel berubah (14 tabel)

| Cek | Tabel | Kolom yang tampil | Lewat tombol Columns |
|---|---|---|---|
| [ ] | Delivery Note Item (`DeliveryNoteItem`) | Item, Item name, Quantity, UOM, Batch / lot, Serial numbers | Order line, Conversion factor, Quantity (stock UOM), Storage location, Warehouse, Valuation rate, Stock value, Cost center |
| [ ] | Goods Receipt Item (`GoodsReceiptItem`) | Item / service, Ordered, Not yet received, Received now, UOM, Batch / lot, Expires on, Rejected | PO line, Item, Stock item, Valuation rate, Stock value, Conversion factor, Quantity (stock UOM), Manufactured on, Serial numbers, Storage location, Remarks |
| [ ] | Journal Entry Line (`JournalEntryLine`) | Account, Debit, Credit, Party type, Party, Cost center, Line description | Account name, Debit (functional currency), Credit (functional currency), Project, Location |
| [ ] | Pick List Item (`PickListItem`) | Item, Item name, Quantity, UOM, Storage location, Batch / lot, Picked | Order line, Conversion factor, Quantity (stock UOM), Serial numbers |
| [ ] | Production Entry Item (`ProductionEntryItem`) | Type, Item, Item name, Quantity, UOM, Warehouse, Batch / lot | Conversion factor, Quantity (stock UOM), Manufactured on, Expires on, Serial numbers, Storage location, By-product value, Valuation rate, Stock value |
| [ ] | Purchase Invoice Item (`PurchaseInvoiceItem`) | Item, Item name, Quantity, UOM, Rate, Subject to VAT, Expense/asset account, Amount | Description, Conversion factor, Quantity (stock UOM), Batch / lot, Manufactured on, Expires on, Serial numbers, Storage location, Discount (%), Line tax base, Subject to withholding tax, Line withholding tax base, Cost center, Project, Asset category (if capitalized), Valuation rate, Stock value |
| [ ] | Purchase Order Item (`PurchaseOrderItem`) | Item, Item / service, Quantity, UOM, Rate, Subject to VAT, Amount | Specification, Conversion factor, Quantity (stock UOM), Discount (%), Line tax base, Cost center |
| [ ] | Purchase Request Item (`PurchaseRequestItem`) | Item, Item / service, Quantity, UOM, Estimated rate, Estimated amount | Specification, Conversion factor, Quantity (stock UOM), Required by |
| [ ] | Supplier Return Item (`PurchaseReturnItem`) | Item, Item name, Quantity, UOM, Batch / lot, Serial numbers | Receipt line, Conversion factor, Quantity (stock UOM), Storage location, Valuation rate, Stock value, Receipt value |
| [ ] | Quotation Item (`QuotationItem`) | Item, Item name, Quantity, UOM, Rate, Subject to VAT, Amount | Description, Conversion factor, Quantity (stock UOM), Discount (%), Line tax base |
| [ ] | Sales Invoice Item (`SalesInvoiceItem`) | Item, Item name, Quantity, UOM, Rate, Subject to VAT, Amount | Description, Conversion factor, Quantity (stock UOM), Batch / lot, Serial numbers, Storage location, Discount (%), Line tax base, Income account, Cost center, Project, Valuation rate, Stock value |
| [ ] | Customer Return Item (`SalesReturnItem`) | Item, Item name, Quantity, UOM, Condition, Batch / lot, Serial numbers | Delivery line, Conversion factor, Quantity (stock UOM), Storage location, Valuation rate, Stock value |
| [ ] | Stock Entry Detail (`StockEntryDetail`) | Item, Item name, Quantity, UOM, Batch / lot, Rate (receipts) | Conversion factor, Quantity (stock UOM), Manufactured on, Expires on, Serial numbers, Storage location, To storage location, From warehouse, To warehouse, Valuation rate, Value, Expense / offset account, Cost center |
| [ ] | Supplier Quotation Item (`SupplierQuotationItem`) | Item, Item / service, Quantity, UOM, Quoted rate, Amount, Lead time (days) | Specification, Conversion factor, Quantity (stock UOM), Discount (%) |

## C. Hanya Company yang disembunyikan jika cuma satu (3 DocType)

Pick List (`PickList`), Supplier Return (`PurchaseReturn`), Customer Return (`SalesReturn`)

## D. Hanya teks bantuan yang diperjelas (54 DocType)

Istilah programmer seperti "set by hook" dan "OnLoad" diganti, dan karakter rusak ("â‰¥") diperbaiki.

| DocType | Field |
|---|---|
| `Appraisal` | Competencies, Competency score (1â€“5), Rating |
| `Asset` | Status, Depreciation schedule |
| `AssetDisposal` | Book value at disposal |
| `Attendance` | Attendance code, Shift, Working hours, Late (minutes), Early out (minutes), Leave application |
| `BankReconciliation` | Book balance, Vouchers in period, Difference |
| `BillOfMaterials` | Item name |
| `BlanketOrderItem` | Item name |
| `BomItem` | Item name |
| `BomScrap` | Item name |
| `Budget` | Control against |
| `CommissionStatement` | Posting date, Invoices and credit notes |
| `DeferredRecognitionRunItem` | Type, Description |
| `DemandForecastItem` | Item name |
| `DepreciationRun` | Assets depreciated |
| `DepreciationRunItem` | Asset name |
| `DevelopmentPlan` | Overall progress (%) |
| `Employee` | Job profile, Reports to, Leave approver, Expense approver |
| `EmployeeAdvance` | Advance account, Paid out, Status |
| `EmploymentContract` | Status |
| `ExpenseClaimType` | Limit per item |
| `JobApplicant` | Anonymized at |
| `JobOffer` | Position |
| `KeyResult` | Progress (%) |
| `LeaveApplication` | Working days, Balance before |
| `OkrObjective` | Progress (%) |
| `OneOnOne` | Manager |
| `OneOnOneAction` | Assignee |
| `OneOnOneObjective` | Progress at meeting (%) |
| `Opportunity` | Territory, Value, Close date |
| `OvertimeRequest` | Work week (days), Paid hours (Ã— multipliers) |
| `PackingSlipItem` | Item name |
| `PaymentEntryReference` | Due date, Outstanding amount |
| `PaymentReconciliation` | Receivable/payable account |
| `PaymentReconciliationAllocation` | Advance balance, Invoice outstanding |
| `PaymentRunItem` | Due date, Outstanding, Beneficiary bank |
| `PayrollRun` | Payslips |
| `Payslip` | Company, Working days in period, Payable days, DTP eligible |
| `PayslipDetail` | Taxable |
| `PeriodClosingVoucher` | Net profit (loss) |
| `Position` | Grade, Status |
| `ReplenishmentPlanItem` | Item name |
| `SalaryComponent` | Formula |
| `SalaryRateTable` | Rows |
| `ShipmentDelivery` | Customer |
| `StockReconciliationItem` | Item name, System quantity |
| `StockReservationItem` | Item name |
| `SuccessionCandidate` | Latest rating, 9-Box |
| `TalentReview` | 9-Box position |
| `TaxInvoice` | Original tax invoice (return) |
| `TrainingAttendee` | Name |
| `TrainingEvent` | Attended |
| `TrainingRequest` | Manager approver |
| `WorkOrder` | Item name |
| `WorkOrderItem` | Item name |

## Mengatur sendiri

| Properti field | Guna |
|---|---|
| `"summary": "row"` / `"total"` | Field masuk blok total; berlaku jika semua field di section memilikinya |
| `"hideWhenSingleChoice": true` | Link terisi dan tersembunyi jika hanya ada satu pilihan |
| `"visible": false` di tabel anak | Kolom tersembunyi sampai dipilih lewat tombol Columns |

Ketiganya juga ada di editor DocType, bagian *Display & permissions*.
