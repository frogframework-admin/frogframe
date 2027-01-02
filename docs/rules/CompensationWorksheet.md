<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Compensation Worksheet (CompensationWorksheet)

Aturan yang dijalankan kode saat dokumen Compensation Worksheet (CompensationWorksheet) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **CompensationWorksheetHook**: Compensation Worksheet. - Created only by the cycle (Generate worksheets). Header, employees and every snapshot value (base, range, rating) are kept as generated; the manager changes only merit %, bonus and justification per line, plus their comments. - Editable only while the cycle is Planning, and by the manager only in Draft (Submitted = with HR). - Guidelines and budgets are recomputed on every save from the cycle, so a change to the matrix reaches open worksheets. - Submit: within budget and a justification on every line outside the guideline. Approve over budget: HR comment required.
- **ErpWorkflowApprovalNotifier**: Unified Inbox workflow notifications for all ERP workflow DocTypes outside the 7 self-service/shift-swap requests already handled by EssApprovalNotifier and ShiftSwapRequestHook and outside the help tickets (TicketNotifier). Resolves the next decision-makers directly from the compiled workflow transitions and notifies the requester/owner on final outcome.

## Validasi (dokumen ditolak): Saat aksi workflow (approve/reject/...)

- `compensation_cycle`: "The compensation cycle is {cycle.Data.Str("status")}" — terjadi bila `cycle.Data.Str("status") != Comp.Planning` (CompensationWorksheetHook, CompensationHooks.cs:318)
- `lines`: "Add a justification for proposals outside the guideline: {string.Join(", ", missing)}" — terjadi bila `missing.Count > 0` (CompensationWorksheetHook, CompensationHooks.cs:324)
- `merit_planned`: "Over budget: merit {d.Dec("merit_planned")} of {d.Dec("merit_budget")}, bonus {d.Dec("bonus_planned")} of {d.Dec("bonus_budget")}" — terjadi bila `Comp.OverBudget(d)` (CompensationWorksheetHook, CompensationHooks.cs:326)
- `hr_comments`: "This worksheet is over budget; explain the approval in HR comments" — terjadi bila `c.ToState == Comp.WsApproved && Comp.OverBudget(d) && d.Str("hr_comments") is null` (CompensationWorksheetHook, CompensationHooks.cs:330)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `compensation_cycle`: "Worksheets are created by the Compensation Cycle (Generate worksheets)" — terjadi bila `prev is null && !system` (CompensationWorksheetHook, CompensationHooks.cs:273)
- `compensation_cycle`: "The compensation cycle is {cycle.Data.Str("status")}; worksheets can be changed only while it is Planning" — terjadi bila `!(prev is null && !system) && !system && cycle.Data.Str("status") != Comp.Planning` (CompensationWorksheetHook, CompensationHooks.cs:276)
- `lines`: "This worksheet is with HR. Ask HR to return it if something must change" — terjadi bila `!(prev is null && !system) && !system && !comben && prev?.WorkflowState == Comp.WsSubmitted` (CompensationWorksheetHook, CompensationHooks.cs:278)
- `lines`: "Employees come from the compensation cycle; they cannot be added here" — terjadi bila `incoming.Keys.Any(k => !known.Contains(k)) || d.Rows("lines").Any(l => l.Str("employee") is null)` (CompensationWorksheetHook, CompensationHooks.cs:287)
- `lines`: "Only HR can remove an employee from a worksheet" — terjadi bila `!(incoming.Keys.Any(k => !known.Contains(k)) || d.Rows("lines").Any(l => l.Str("employee") is null)) && !comben && incoming.Count != before.Count` (CompensationWorksheetHook, CompensationHooks.cs:289)
- `lines[{i}].bonus_amount`: "Bonus cannot be negative" — terjadi bila `lines[i].Dec("bonus_amount") < 0m` (CompensationWorksheetHook, CompensationHooks.cs:306)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
- Payroll: lihat `_shared-Payroll.md`
