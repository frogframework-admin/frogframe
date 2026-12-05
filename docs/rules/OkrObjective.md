<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Goal (OKR) (OkrObjective)

Aturan yang dijalankan kode saat dokumen Goal (OKR) (OkrObjective) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **OkrObjectiveHook**: Goal (OKR): period format, company-level goals by HR-Talent only, optional alignment to a parent goal in the same period without loops, key result checks, computed progress, weights that add up to 100 before the goal is Active, and a lock once the goal is Achieved, Missed or Cancelled (only HR-Talent may change it afterwards). reports_to comes from the employee record.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `status`: "Closed goals are locked; only HR-Talent can change them" — terjadi bila `prevStatus is "Achieved" or "Missed" or "Cancelled" && !isHr` (OkrObjectiveHook, GoalHooks.cs:69)
- `period`: "Use the form 2026-Q1, 2026-H1 or 2026-FY" — terjadi bila `!(prevStatus is "Achieved" or "Missed" or "Cancelled" && !isHr) && !PeriodRx.IsMatch(period)` (OkrObjectiveHook, GoalHooks.cs:73)
- `level`: "Only HR-Talent can create or set company-level goals" — terjadi bila `!(prevStatus is "Achieved" or "Missed" or "Cancelled" && !isHr) && !(!PeriodRx.IsMatch(period)) && d.Str("level") == "Company" && !isHr && prev?.Str("level") != "Company"` (OkrObjectiveHook, GoalHooks.cs:76)
- `parent_objective`: "Parent goal not found" — terjadi bila `d.Str("parent_objective") is { } parentName` (OkrObjectiveHook, GoalHooks.cs:81)
- `parent_objective`: "The parent goal must be in the same period" — terjadi bila `parent.Data.Str("period") != period` (OkrObjectiveHook, GoalHooks.cs:83)
- `parent_objective`: "This alignment would create a loop" — terjadi bila `!(parent.Data.Str("period") != period) && !seen.Add(p.Name) || seen.Count > 50` (OkrObjectiveHook, GoalHooks.cs:88)
- `key_results`: "Add at least one key result" — terjadi bila `!(prevStatus is "Achieved" or "Missed" or "Cancelled" && !isHr) && !(!PeriodRx.IsMatch(period)) && !(d.Str("level") == "Company" && !isHr && prev?.Str("level") != "Company") && !(parent.Data.Str("period") != period) && !(!seen.Add(p.Name) || seen.Count > 50) && krs.Count == 0` (OkrObjectiveHook, GoalHooks.cs:93)
- `key_results`: "{label}: measure must be Increase, Decrease or Milestone" — terjadi bila `!GoalMath.Directions.Contains(direction)` (OkrObjectiveHook, GoalHooks.cs:101)
- `key_results`: "{label}: the key result text is required" — terjadi bila `kr.Str("description") is null` (OkrObjectiveHook, GoalHooks.cs:103)
- `key_results`: "{label}: weight must be above 0" — terjadi bila `kr.Dec("weight") <= 0m` (OkrObjectiveHook, GoalHooks.cs:105)
- `key_results`: "Key result weights must add up to 100 before the goal is {status} (now {total})" — terjadi bila `!(prevStatus is "Achieved" or "Missed" or "Cancelled" && !isHr) && !(!PeriodRx.IsMatch(period)) && !(d.Str("level") == "Company" && !isHr && prev?.Str("level") != "Company") && !(parent.Data.Str("period") != period) && !(!seen.Add(p.Name) || seen.Count > 50) && !(krs.Count == 0) && status is "Active" or "Achieved" or "Missed" && Math.Abs(total - 100m) > 0.01m` (OkrObjectiveHook, GoalHooks.cs:113)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
