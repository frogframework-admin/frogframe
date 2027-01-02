<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Production Entry (ProductionEntry)

Aturan yang dijalankan kode saat dokumen Production Entry (ProductionEntry) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ProductionEntryHook**: Production entry. Issue materials: materials → work in progress. Finish goods: materials are consumed and finished goods enter stock at material + operation cost − by-products (Dr finished goods / Cr materials or work in progress / Cr production cost absorbed).

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `work_order`: "{wo.Name} is not submitted or has been cancelled" — terjadi bila `wo.DocStatus != DocStatus.Submitted` (ProductionEntryHook, ManufacturingHooks.cs:169)
- `entry_type`: "{wo.Name} has no work in progress warehouse: finish goods directly, the materials are consumed then" — terjadi bila `type != "Finish goods" && wip is null` (ProductionEntryHook, ManufacturingHooks.cs:172)
- `items[{i}].qty`: "Quantity must be greater than 0" — terjadi bila `r.Dec("qty") <= 0` (ProductionEntryHook, ManufacturingHooks.cs:190)
- `items[{i}].line_type`: "Only materials can be issued or returned" — terjadi bila `type != "Finish goods" && r.Str("line_type") != "Material"` (ProductionEntryHook, ManufacturingHooks.cs:191)
- `items`: "Add a line for the finished goods" — terjadi bila `finished <= 0` (ProductionEntryHook, ManufacturingHooks.cs:200)
- `qty`: "{wo.Name}: only {Math.Max(0, ordered - p.Finished)} left to make" — terjadi bila `p.Finished + finished > ordered * (1 + (await Scm.SettingsAsync(m, ct)).Dec("over_production_percent") / 100m)` (ProductionEntryHook, ManufacturingHooks.cs:202)
- `items`: "{g.Key}: only {Math.Max(0, inWip)} of {wo.Name} in work in progress" — terjadi bila `type == "Return materials" && g.Sum(r => Stock.Qty(r)) > inWip` (ProductionEntryHook, ManufacturingHooks.cs:207)

## Validasi (dokumen ditolak): Setelah simpan/submit (posting, efek ke dokumen lain)

- `items`: "By-products are worth more than the materials and operations" — terjadi bila `!(r.Str("line_type") != "By-product") && total < 0` (ProductionEntryHook, ManufacturingHooks.cs:284)
- `name`: "Set 'Production cost absorbed' in Supply Chain Settings" — terjadi bila `!(r.Str("line_type") != "By-product") && operations != 0` (ProductionEntryHook, ManufacturingHooks.cs:296)

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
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
- QualityGate: lihat `_shared-QualityGate.md`
- Replenishment: lihat `_shared-Replenishment.md`
- Scm: lihat `_shared-Scm.md`
- Stock: lihat `_shared-Stock.md`
- StockPlan: lihat `_shared-StockPlan.md`
- Uoms: lihat `_shared-Uoms.md`
