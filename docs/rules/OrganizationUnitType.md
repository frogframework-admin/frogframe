<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Organization Unit Type (OrganizationUnitType)

Aturan yang dijalankan kode saat dokumen Organization Unit Type (OrganizationUnitType) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **OrganizationUnitTypeHook**: Organization unit type: dynamic hierarchy level definition; system-seeded types cannot be deleted.
- **OrganizationUnitTypeSyncPositionsAction**: Form action on an OrganizationUnitType: applies its position template to every active Position-model unit of the type. Adds missing positions (e.g. a new template line), closes vacant auto-created positions above a lowered quantity, and reports filled positions that are above the template. Safe to run again.

## Validasi (dokumen ditolak): Saat hapus

- `name`: "System organization unit types cannot be deleted" — terjadi bila `c.Doc.Data.Bool("is_system")` (OrganizationUnitTypeHook, HrHooks.cs:507)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `parent_type`: "An organization unit type cannot be its own parent type" — terjadi bila `d.Str("parent_type") == name` (OrganizationUnitTypeHook, HrHooks.cs:467)
- `type_code`: "Type code {code} is already used by {dup.Name}" — terjadi bila `existing.FirstOrDefault(x => x.Name != name && x.Name != c.Doc.Name) is { } dup` (OrganizationUnitTypeHook, HrHooks.cs:471)
- `{p}.job_profile`: "Job profile {jp} appears more than once in the position template" — terjadi bila `!(r.Str("job_profile") is not { } jp) && !jobs.Add(jp)` (OrganizationUnitTypeHook, HrHooks.cs:481)
- `{p}.job_profile`: "Job profile {jp} is inactive" — terjadi bila `!(r.Str("job_profile") is not { } jp) && await m.GetAsync("JobProfile", jp, ct) is { } job && job.Data.TryGetValue("is_active", out var active) && active is false` (OrganizationUnitTypeHook, HrHooks.cs:483)
- `{p}.quantity`: "The quantity must be at least 1" — terjadi bila `!(r.Str("job_profile") is not { } jp) && r.Dec("quantity") < 1` (OrganizationUnitTypeHook, HrHooks.cs:484)
- `{p}.quantity`: "The head position line must have quantity 1" — terjadi bila `r.Dec("quantity") > 1` (OrganizationUnitTypeHook, HrHooks.cs:488)
- `position_template`: "Only one line can be the head position" — terjadi bila `!(r.Str("job_profile") is not { } jp) && heads > 1` (OrganizationUnitTypeHook, HrHooks.cs:491)

## Tombol aksi gagal: Saat tombol aksi diklik

- "{units.Count} unit(s) checked: {created} position(s) created, {closed} vacant position(s) closed." (OrganizationUnitTypeSyncPositionsAction, HrHooks.cs:949)

## Peringatan (dokumen tetap tersimpan): Pemeriksaan TplSig

- "Position template updated. Run 'Sync positions to units' to update existing units." — terjadi bila `TplSig(c.Previous.Data.Rows("position_template")) != TplSig(lines)` (OrganizationUnitTypeHook, HrHooks.cs:500)

## Tombol aksi: Sync positions to units

Tombol **Sync positions to units** di form Organization Unit Type hanya tampil bila `doc.Data.Rows("position_template").Count > 0 && (user.HasRole(ErpRoles.HrEmployeeManagement) || user.HasRole(ErpRoles.HrAdmin) || user.IsAdmin)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Form action on an OrganizationUnitType: applies its position template to every active Position-model unit of the type. Adds missing positions (e.g. a new template line), closes vacant auto-created positions above a lowered quantity, and reports filled positions that are above the template. Safe to run again.

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
