<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Appraisal (Appraisal)

Aturan yang dijalankan kode saat dokumen Appraisal (Appraisal) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ErpWorkflowApprovalNotifier**: Unified Inbox workflow notifications for all ERP workflow DocTypes outside the 7 self-service/shift-swap requests already handled by EssApprovalNotifier and ShiftSwapRequestHook and outside the help tickets (TicketNotifier). Resolves the next decision-makers directly from the compiled workflow transitions and notifies the requester/owner on final outcome.
- **AppraisalHook**: Appraisal: one per (employee, cycle); employees may only edit self-scores, managers only manager-scores (HR may edit both); rating from final score; competency scores average manager-scores and are synced to the Employee profile upon completion.
- **AppraisalCreateJobChangeAction**: Appraisal → Job Change: opens a new Job Change form prefilled with the employee, reason Promotion, today's date and the appraisal result. HR fills the new grade/position or salary and saves; nothing is created until then, because a Job Change needs at least one change (rule has_change).

## Validasi (dokumen ditolak): Pemeriksaan Sig

- `goals`: "Only the reviewer fills the manager scores" — terjadi bila `me == d.Str("employee") && Sig(beforeGoals, "goal", "manager_score") != Sig(afterGoals, "goal", "manager_score")` (AppraisalHook, TalentHooks.cs:151)
- `goals`: "Only the employee fills the self scores" — terjadi bila `!(me == d.Str("employee") && Sig(beforeGoals, "goal", "manager_score") != Sig(afterGoals, "goal", "manager_score")) && me == d.Str("reviewer") && me != d.Str("employee") && Sig(beforeGoals, "goal", "self_score") != Sig(afterGoals, "goal", "self_score")` (AppraisalHook, TalentHooks.cs:153)
- `competencies`: "Only the reviewer fills the manager competency scores" — terjadi bila `!(me == d.Str("employee") && Sig(beforeGoals, "goal", "manager_score") != Sig(afterGoals, "goal", "manager_score")) && !(me == d.Str("reviewer") && me != d.Str("employee") && Sig(beforeGoals, "goal", "self_score") != Sig(afterGoals, "goal", "self_score")) && me == d.Str("employee") && Sig(beforeComp, "competency", "manager_score") != Sig(afterComp, "competency", "manager_score")` (AppraisalHook, TalentHooks.cs:158)
- `competencies`: "Only the employee fills the self competency scores" — terjadi bila `!(me == d.Str("employee") && Sig(beforeGoals, "goal", "manager_score") != Sig(afterGoals, "goal", "manager_score")) && !(me == d.Str("reviewer") && me != d.Str("employee") && Sig(beforeGoals, "goal", "self_score") != Sig(afterGoals, "goal", "self_score")) && !(me == d.Str("employee") && Sig(beforeComp, "competency", "manager_score") != Sig(afterComp, "competency", "manager_score")) && me == d.Str("reviewer") && me != d.Str("employee") && Sig(beforeComp, "competency", "self_score") != Sig(afterComp, "competency", "self_score")` (AppraisalHook, TalentHooks.cs:160)

## Validasi (dokumen ditolak): Saat aksi workflow (approve/reject/...)

- `goals`: "Fill the manager score for every goal before completing" — terjadi bila `!(c.ToState != "Completed") && d.Rows("goals").Any(r => r.Dec("manager_score") <= 0)` (AppraisalHook, TalentHooks.cs:203)
- `competencies`: "Fill the manager score for every competency before completing" — terjadi bila `!(c.ToState != "Completed") && !(d.Rows("goals").Any(r => r.Dec("manager_score") <= 0)) && d.Rows("competencies").Any(r => r.Dec("manager_score") <= 0)` (AppraisalHook, TalentHooks.cs:205)
- `appraisal_cycle`: "The appraisal cycle is {status}; appraisals can be completed only while it is In progress" — terjadi bila `!(c.ToState != "Completed") && !(d.Rows("goals").Any(r => r.Dec("manager_score") <= 0)) && !(d.Rows("competencies").Any(r => r.Dec("manager_score") <= 0)) && status != "In progress"` (AppraisalHook, TalentHooks.cs:208)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `appraisal_cycle`: "{d.Str("employee")} already has appraisal {dup.Name} in this cycle" — terjadi bila `dup is not null` (AppraisalHook, TalentHooks.cs:139)

## Tombol aksi gagal: Saat tombol aksi diklik

- "Employee is required." — terjadi bila `d.Str("employee") is not { Length: > 0 } empId` (AppraisalCreateJobChangeAction, TalentHooks.cs:262)

## Tombol aksi: Propose Job Change

Tombol **Propose Job Change** di form Appraisal hanya tampil bila `doc.WorkflowState == "Completed" && (user.IsAdmin || user.HasRole(ErpRoles.HrTalent) || user.HasRole(ErpRoles.HrEmployeeManagement))` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Appraisal → Job Change: opens a new Job Change form prefilled with the employee, reason Promotion, today's date and the appraisal result. HR fills the new grade/position or salary and saves; nothing is created until then, because a Job Change needs at least one change (rule has_change).

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
