<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Compensation Cycle (CompensationCycle)

Aturan yang dijalankan kode saat dokumen Compensation Cycle (CompensationCycle) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **CompensationCycleHook**: Compensation Cycle: guideline checks, status and progress are system fields (changed by the cycle actions), and the cycle is locked once Applied or Cancelled. Progress totals are recomputed from the worksheets on every save.
- **CompensationGenerateAction**: Creates one worksheet per manager (direct reports = reports_to) for active employees of the cycle's company who were hired on or before the eligibility date and have a base salary. Run again to add employees who became eligible: they are added to the manager's worksheet while it is in Draft. The cycle then moves to Planning.
- **CompensationApplyAction**: Applies an approved cycle: for every line with an increase, a new Salary Assignment from the effective date that copies the assignment in force and replaces the base component amount. Lines already applied are skipped, so the action can be run again after fixing a problem. The cycle becomes Applied when every line went through. Bonuses are not posted to payroll; they are listed in the Compensation Awards report.
- **CompensationCancelAction**: Cancels a cycle that has not been applied. Worksheets stay for reference and can no longer be changed.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `status`: "The cycle is {prev.Str("status")} and can no longer be changed" — terjadi bila `prev?.Str("status") is Comp.Applied or Comp.Cancelled && !system` (CompensationCycleHook, CompensationHooks.cs:211)
- `merit_rules`: "Add at least one merit guideline row" — terjadi bila `merit.Count == 0` (CompensationCycleHook, CompensationHooks.cs:218)
- `merit_rules[{i}].rating`: "{r.Str("rating")} / {r.Str("compa_band")} appears more than once" — terjadi bila `!seen.Add($"{r.Str("rating")}|{r.Str("compa_band")}")` (CompensationCycleHook, CompensationHooks.cs:225)
- `merit_rules[{i}].target_percent`: "Use min ≤ target ≤ max" — terjadi bila `r.Dec("min_percent") > r.Dec("target_percent") || r.Dec("target_percent") > r.Dec("max_percent")` (CompensationCycleHook, CompensationHooks.cs:227)
- `bonus_rules`: "Each rating may appear once in the bonus guideline" — terjadi bila `bonus.Select(r => r.Str("rating")).Distinct().Count() != bonus.Count` (CompensationCycleHook, CompensationHooks.cs:230)
- `bonus_rules`: "Bonus target cannot be above the maximum" — terjadi bila `bonus.Any(r => r.Dec("target_percent") > r.Dec("max_percent"))` (CompensationCycleHook, CompensationHooks.cs:231)
- `unit_budgets`: "Each unit may appear once" — terjadi bila `units.Select(r => r.Str("organization_unit")).Distinct().Count() != units.Count` (CompensationCycleHook, CompensationHooks.cs:233)
- `eligibility_hire_date`: "The eligibility date must be on or before the effective date" — terjadi bila `d.Date("eligibility_hire_date") is { } hire && d.Date("effective_date") is { } eff && hire > eff` (CompensationCycleHook, CompensationHooks.cs:235)

## Tombol aksi gagal: Saat tombol aksi diklik

- "Not available." — terjadi bila `!IsVisible(ctx.User, ctx.Doc)` (CompensationGenerateAction, CompensationHooks.cs:350)
- "Set the effective date first." — terjadi bila `!(!IsVisible(ctx.User, ctx.Doc)) && cycle.Date("effective_date") is not { } eff` (CompensationGenerateAction, CompensationHooks.cs:355)
- "Set 'Base salary component' in Payroll Settings first." — terjadi bila `!(!IsVisible(ctx.User, ctx.Doc)) && !(cycle.Date("effective_date") is not { } eff) && baseComponent is null` (CompensationGenerateAction, CompensationHooks.cs:357)
- "Not available." — terjadi bila `!IsVisible(ctx.User, ctx.Doc)` (CompensationApplyAction, CompensationHooks.cs:435)
- "Set the effective date first." — terjadi bila `!(!IsVisible(ctx.User, ctx.Doc)) && eff is null` (CompensationApplyAction, CompensationHooks.cs:441)
- "Set 'Base salary component' in Payroll Settings first." — terjadi bila `!(!IsVisible(ctx.User, ctx.Doc)) && !(eff is null) && baseComponent is null` (CompensationApplyAction, CompensationHooks.cs:443)
- "There are no worksheets. Generate them first." — terjadi bila `!(!IsVisible(ctx.User, ctx.Doc)) && !(eff is null) && !(baseComponent is null) && sheets.Count == 0` (CompensationApplyAction, CompensationHooks.cs:446)
- "{open.Count} worksheets are not approved yet: {string.Join(", ", open.Take(10).Select(s => s.Data.Str("manager_name") ?? s.Name))}." — terjadi bila `!(!IsVisible(ctx.User, ctx.Doc)) && !(eff is null) && !(baseComponent is null) && !(sheets.Count == 0) && open.Count > 0` (CompensationApplyAction, CompensationHooks.cs:449)
- "{created} salary assignments created; {problems.Count} need attention: {string.Join("; ", problems.Take(10))}. Fix them and run again." — terjadi bila `!(!IsVisible(ctx.User, ctx.Doc)) && !(eff is null) && !(baseComponent is null) && !(sheets.Count == 0) && !(line.Dec("merit_amount") <= 0m || line.Str("salary_assignment") is not null) && !(index >= rows.Count || rows[index].Str("employee") != emp)` (CompensationApplyAction, CompensationHooks.cs:509)
- "Not available." — terjadi bila `!IsVisible(ctx.User, ctx.Doc)` (CompensationCancelAction, CompensationHooks.cs:525)

## Tombol aksi: Generate worksheets

Tombol **Generate worksheets** di form Compensation Cycle hanya tampil bila `Comp.IsComben(user) && doc.Data.Str("status") is Comp.Draft or Comp.Planning` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Creates one worksheet per manager (direct reports = reports_to) for active employees of the cycle's company who were hired on or before the eligibility date and have a base salary. Run again to add employees who became eligible: they are added to the manager's worksheet while it is in Draft. The cycle then moves to Planning.

## Tombol aksi: Apply salary changes

Tombol **Apply salary changes** di form Compensation Cycle hanya tampil bila `Comp.IsComben(user) && doc.Data.Str("status") == Comp.Planning` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Applies an approved cycle: for every line with an increase, a new Salary Assignment from the effective date that copies the assignment in force and replaces the base component amount. Lines already applied are skipped, so the action can be run again after fixing a problem. The cycle becomes Applied when every line went through. Bonuses are not posted to payroll; they are listed in the Compensation Awards report.

## Tombol aksi: Cancel cycle

Tombol **Cancel cycle** di form Compensation Cycle hanya tampil bila `Comp.IsComben(user) && doc.Data.Str("status") is Comp.Draft or Comp.Planning` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Cancels a cycle that has not been applied. Worksheets stay for reference and can no longer be changed.

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
- Payroll: lihat `_shared-Payroll.md`
