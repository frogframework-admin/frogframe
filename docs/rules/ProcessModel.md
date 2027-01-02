<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Process Model (ProcessModel)

Aturan yang dijalankan kode saat dokumen Process Model (ProcessModel) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ErpWorkflowApprovalNotifier**: Unified Inbox workflow notifications for all ERP workflow DocTypes outside the 7 self-service/shift-swap requests already handled by EssApprovalNotifier and ShiftSwapRequestHook and outside the help tickets (TicketNotifier). Resolves the next decision-makers directly from the compiled workflow transitions and notifies the requester/owner on final outcome.
- **ProcessModelHook**: Process models (BPMN): the diagram JSON must parse; the model summary (lanes, steps, errors, warnings) is computed on every save; while a model is In Review only a process owner may change it; a model with modeling errors cannot go to review or be published; publishing stamps who and when; amending a retired model starts the next revision. The checks include the tenant's modeling conventions and process dictionary (ProcessConventionsService), and the dictionary entries the diagram uses are kept in dictionary_refs for where-used lookups.

## Validasi (dokumen ditolak): Pemeriksaan ParseOrThrow

- `diagram`: "The diagram could not be read: {ex.Message}" (ProcessModelHook, ProcessModelHooks.cs:73)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `diagram`: "This process model is in review. Ask the process owner to return it to you before changing the diagram" — terjadi bila `diagramChanged && prev!.WorkflowState == StateInReview && !IsOwner(c.User)` (ProcessModelHook, ProcessModelHooks.cs:32)
