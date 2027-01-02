<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Job Requisition (JobRequisition)

Aturan yang dijalankan kode saat dokumen Job Requisition (JobRequisition) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ErpWorkflowApprovalNotifier**: Unified Inbox workflow notifications for all ERP workflow DocTypes outside the 7 self-service/shift-swap requests already handled by EssApprovalNotifier and ShiftSwapRequestHook and outside the help tickets (TicketNotifier). Resolves the next decision-makers directly from the compiled workflow transitions and notifies the requester/owner on final outcome.
- **JobRequisitionHook**: Requisition: data jabatan dari posisi (harus Vacant saat draft); status, jumlah pelamar & yang diterima dihitung saat dibuka.

## Validasi (dokumen ditolak): Saat aksi workflow (approve/reject/...)

- `position`: "Position {pos.Name} is {posStatus}" — terjadi bila `posStatus is "Closed" or "Frozen"` (JobRequisitionHook, RecruitmentHooks.cs:107)
- `position`: "Head position {pos.Name} is {posStatus}, not Vacant" — terjadi bila `pos.Data.Bool("is_manager_position") && posStatus != "Vacant"` (JobRequisitionHook, RecruitmentHooks.cs:109)
- `openings`: "Requested openings ({requested}) exceed available Vacant positions in {unitId} ({Math.Max(0, vacantCount - openReqs)} remaining)" — terjadi bila `openReqs + requested > vacantCount` (JobRequisitionHook, RecruitmentHooks.cs:129)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `position`: "Position {pos.Name} is {posStatus}" — terjadi bila `posStatus is "Closed" or "Frozen"` (JobRequisitionHook, RecruitmentHooks.cs:29)
- `position`: "Head position {pos.Name} is {posStatus}, not Vacant" — terjadi bila `c.Doc.DocStatus == DocStatus.Draft && pos.Data.Bool("is_manager_position") && posStatus != "Vacant"` (JobRequisitionHook, RecruitmentHooks.cs:31)
- `{changed}`: "The requisition is {c.Previous.WorkflowState}; it cannot be changed until it is approved or rejected" — terjadi bila `changed is not null` (JobRequisitionHook, RecruitmentHooks.cs:57)

## Peringatan (dokumen tetap tersimpan): Saat simpan/submit (validasi)

- "The salary range exceeds the maximum of grade {grade.Name} ({max})" — terjadi bila `max > 0 && d.Dec("salary_max") > max` (JobRequisitionHook, RecruitmentHooks.cs:47)

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
