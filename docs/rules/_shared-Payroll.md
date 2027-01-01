<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bersama Payroll

Dipakai oleh: AdditionalSalary, Batch, BillOfMaterials, BlanketOrder, CommissionStatement, CompensationCycle, CompensationWorksheet, DeliveryNote, DemandForecast, GoodsReceipt, JobOffer, LandedCostVoucher, PackingSlip, PaymentEntry, PayrollRun, Payslip, PickList, ProductionEntry, PurchaseDebitNote, PurchaseInvoice, PurchaseOrder, PurchaseOrderClosure, PurchaseRequest, PurchaseReturn, QualityInspection, ReplenishmentPlan, SalaryAssignment, SalaryComponent, SalaryRateTable, SalesCreditNote, SalesInvoice, SalesOrder, SalesReturn, SerialNumber, StockClosing, StockEntry, StockReconciliation, StockReservation, SupplierScorecard, SupplyChainSettings, TDoc, WorkOrder.

## Validasi (dokumen ditolak)

- `name`: "Open Payroll Settings and save it once to load the PTKP, TER, and Article 17 tables" — terjadi bila `s.Rows("ter_rates").Count == 0 || s.Rows("ptkp_rates").Count == 0 || s.Rows("tax_brackets").Count == 0` (Payroll, PayrollHooks.cs:346)
