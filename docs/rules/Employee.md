<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Employee (Employee)

Aturan yang dijalankan kode saat dokumen Employee (Employee) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **EmployeeHook**: Employee. Position model: unit, job profile, grade, location, and cost center are derived from the position; one active holder per position. Supervisor is derived from position/unit hierarchy; default leave &amp; expense approvers = supervisor.
- **EssCacheInvalidationHook**: Invalidates cached ESS profile, site, and policy data immediately when HR updates master documents.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `status`: "The Left status is applied through Employee Separation" — terjadi bila `sep is null && !c.User.IsAdmin` (EmployeeHook, HrHooks.cs:616)
- `position`: "Position {pos.Name} is {pos.Data.Str("status")}" — terjadi bila `pos.Data.Str("status") is "Closed" or "Frozen"` (EmployeeHook, HrHooks.cs:627)
- `position`: "Head position {pos.Name} is already filled by {holder.Name}" — terjadi bila `pos.Data.Bool("is_manager_position") && await Hr.HolderAsync(m, pos.Name, me, ct) is { } holder && holder.Data.Str("position") == pos.Name` (EmployeeHook, HrHooks.cs:629)
- `probation_end_date`: "The probation end date is before the date of joining" — terjadi bila `d.Date("probation_end_date") is { } pe && d.Date("hire_date") is { } hd && pe < hd` (EmployeeHook, HrHooks.cs:658)
- `reports_to`: "An employee cannot report to themselves" — terjadi bila `d.Str("reports_to") == me` (EmployeeHook, HrHooks.cs:659)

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
- LeaveMath: lihat `_shared-LeaveMath.md`
- Masters: lihat `_shared-Masters.md`
- Overtime: lihat `_shared-Overtime.md`
