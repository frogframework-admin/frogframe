<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Development Plan (DevelopmentPlan)

Aturan yang dijalankan kode saat dokumen Development Plan (DevelopmentPlan) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **DevelopmentPlanHook**: Development Plan (IDP): computes average progress of 70-20-10 goals and validates completeness when Completed.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `status`: "Completed development plans are locked and can only be modified by HR-Talent" — terjadi bila `c.Previous?.Data.Str("status") == "Completed" && !isHrOrAdmin` (DevelopmentPlanHook, TalentHooks.cs:440)
- `status`: "Only the mentor, manager, or HR-Talent can mark a development plan Completed" — terjadi bila `!isApprover` (DevelopmentPlanHook, TalentHooks.cs:452)
- `goals`: "Add at least one development goal before completing" — terjadi bila `!(!isApprover) && goals.Count == 0` (DevelopmentPlanHook, TalentHooks.cs:455)
- `status`: "All development goals must be Completed before marking the plan Completed" — terjadi bila `!(!isApprover) && !(goals.Count == 0) && goals.Any(g => g.Str("status") != "Completed" && g.Dec("progress_percent") < 100m)` (DevelopmentPlanHook, TalentHooks.cs:457)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
