<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Replenishment Plan (ReplenishmentPlan)

Aturan yang dijalankan kode saat dokumen Replenishment Plan (ReplenishmentPlan) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `name`: "Documents were already created from this plan; make a new plan" — terjadi bila `c.Previous is not null && (await Replenishment.CreatedAsync(m, c.Doc.Name, ct)).Count > 0` (ReplenishmentPlanHook, PlanningHooks.cs:199)

## Tombol aksi gagal: Saat tombol aksi diklik

- "Documents were already created from this plan" — terjadi bila `(await Replenishment.CreatedAsync(m, ctx.Doc.Name, ct)).Count > 0` (ReplenishmentCreateAction, PlanningHooks.cs:242)
- "No line is selected" (ReplenishmentCreateAction, PlanningHooks.cs:246)
- "Could not create all documents: {ex.Message}" (ReplenishmentCreateAction, PlanningHooks.cs:250)

## Peringatan (dokumen tetap tersimpan): Saat simpan/submit (validasi)

- "Nothing to replenish: every item covers its demand and minimum" — terjadi bila `d.Rows("items").Count == 0` (ReplenishmentPlanHook, PlanningHooks.cs:204)

## Tombol aksi: Calculate again

Tombol **Calculate again** di form Replenishment Plan hanya tampil bila `doc.Version > 0 && doc.Data.Str("status") != "Documents created"` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user).

## Tombol aksi: Create documents

Tombol **Create documents** di form Replenishment Plan hanya tampil bila `doc.Version > 0 && doc.Data.Str("status") != "Documents created" && doc.Data.Rows("items").Count > 0` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user).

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
