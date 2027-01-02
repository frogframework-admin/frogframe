<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Serial Number (SerialNumber)

Aturan yang dijalankan kode saat dokumen Serial Number (SerialNumber) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **SerialNumberHook**: Serial number: unique per item; place, status and last customer are computed when opened.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `item`: "{item.Name} is not tracked by serial number (tick 'Track serial numbers' on the item)" — terjadi bila `!(await m.GetAsync("Item", d.Str("item"), ct) is not { } item || d.Str("serial_no") is not { } sn) && !item.Data.Bool("has_serial_no")` (SerialNumberHook, ScmStockSupport.cs:148)
- `serial_no`: "Serial number {sn} of {item.Name} already exists" — terjadi bila `!(await m.GetAsync("Item", d.Str("item"), ct) is not { } item || d.Str("serial_no") is not { } sn) && (await m.QueryAsync("SerialNumber", [new FilterClause("item", "=", item.Name), new FilterClause("serial_no", "=", sn)], ct, take: 2)).Any(x => x.Name != c.Doc.Name)` (SerialNumberHook, ScmStockSupport.cs:150)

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
- Procure: lihat `_shared-Procure.md`
- Replenishment: lihat `_shared-Replenishment.md`
- Scm: lihat `_shared-Scm.md`
- Stock: lihat `_shared-Stock.md`
- Uoms: lihat `_shared-Uoms.md`
