<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Stock Entry (StockEntry)

Aturan yang dijalankan kode saat dokumen Stock Entry (StockEntry) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **StockEntryHook**: Stock Entry: receipt, issue, transfer. Submit: valuation + inventory journal.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `{p}.s_warehouse`: "Set the source warehouse" — terjadi bila `purpose != "Material Receipt" && s is null` (StockEntryHook, StockHooks.cs:429)
- `{p}.t_warehouse`: "Set the target warehouse" — terjadi bila `purpose != "Material Issue" && t is null` (StockEntryHook, StockHooks.cs:430)
- `{p}.t_warehouse`: "Source and target warehouses must differ" — terjadi bila `purpose == "Material Transfer" && s == t && (r.Str("to_location") is null || r.Str("to_location") == r.Str("location"))` (StockEntryHook, StockHooks.cs:432)
- `{p}.t_warehouse`: "Source and target warehouses must differ" — terjadi bila `purpose is "Transit Dispatch" or "Transit Receipt" && s == t` (StockEntryHook, StockHooks.cs:433)
- `{p}.basic_rate`: "Enter the cost per unit for a receipt" — terjadi bila `purpose == "Material Receipt" && r.Dec("basic_rate") <= 0` (StockEntryHook, StockHooks.cs:435)

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- BudgetControl: lihat `_shared-BudgetControl.md`
- EssAdvanceService: lihat `_shared-EssAdvanceService.md`
- EssAttendanceService: lihat `_shared-EssAttendanceService.md`
- EssClaimService: lihat `_shared-EssClaimService.md`
- EssEndpoints: lihat `_shared-EssEndpoints.md`
- EssFeedbackService: lihat `_shared-EssFeedbackService.md`
- EssGoalService: lihat `_shared-EssGoalService.md`
- EssMobileEndpoints: lihat `_shared-EssMobileEndpoints.md`
- EssRequestService: lihat `_shared-EssRequestService.md`
- FaceTemplates: lihat `_shared-FaceTemplates.md`
- Fulfilment: lihat `_shared-Fulfilment.md`
- HrApply: lihat `_shared-HrApply.md`
- LeaveMath: lihat `_shared-LeaveMath.md`
- Masters: lihat `_shared-Masters.md`
- Overtime: lihat `_shared-Overtime.md`
- PaymentRunExecutor: lihat `_shared-PaymentRunExecutor.md`
- Payroll: lihat `_shared-Payroll.md`
- Periods: lihat `_shared-Periods.md`
- Posting: lihat `_shared-Posting.md`
- Procure: lihat `_shared-Procure.md`
- Replenishment: lihat `_shared-Replenishment.md`
- Scm: lihat `_shared-Scm.md`
- Stock: lihat `_shared-Stock.md`
- StockPlan: lihat `_shared-StockPlan.md`
- TransitTransfers: lihat `_shared-TransitTransfers.md`
- Uoms: lihat `_shared-Uoms.md`
