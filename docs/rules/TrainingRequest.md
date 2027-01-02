<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Training Request (TrainingRequest)

Aturan yang dijalankan kode saat dokumen Training Request (TrainingRequest) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ErpWorkflowApprovalNotifier**: Unified Inbox workflow notifications for all ERP workflow DocTypes outside the 7 self-service/shift-swap requests already handled by EssApprovalNotifier and ShiftSwapRequestHook and outside the help tickets (TicketNotifier). Resolves the next decision-makers directly from the compiled workflow transitions and notifies the requester/owner on final outcome.
- **TrainingRequestHook**: Training Request: populates approver from direct manager, checks budget, and enrolls into Training Event when Approved.

## Validasi (dokumen ditolak): Saat aksi workflow (approve/reject/...)

- `estimated_cost`: "Annual training budget for {unit} exceeded ({spent + requested} > {budget})" — terjadi bila `!(c.ToState != "Approved") && !(budget <= 0m) && !(string.IsNullOrEmpty(unit)) && spent + requested > budget` (TrainingRequestHook, TalentHooks.cs:513)

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
