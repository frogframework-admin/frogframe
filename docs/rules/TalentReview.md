<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Talent Review (TalentReview)

Aturan yang dijalankan kode saat dokumen Talent Review (TalentReview) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **TalentReviewHook**: Talent Review: one per (employee, cycle); computes 9-Box Grid position from Performance vs Potential.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `appraisal_cycle`: "{empId} already has talent review {dup.Name} in this cycle" — terjadi bila `dup is not null` (TalentReviewHook, TalentHooks.cs:304)
- `appraisal`: "Appraisal {appraisalId} belongs to a different employee" — terjadi bila `apr.Data.Str("employee") != empId` (TalentReviewHook, TalentHooks.cs:313)
- `appraisal`: "Appraisal {appraisalId} must be Completed before linking to a Talent Review" — terjadi bila `apr.WorkflowState != "Completed" && apr.DocStatus != DocStatus.Submitted` (TalentReviewHook, TalentHooks.cs:315)
- `appraisal`: "Appraisal {appraisalId} belongs to a different appraisal cycle" — terjadi bila `apr.Data.Str("appraisal_cycle") != d.Str("appraisal_cycle")` (TalentReviewHook, TalentHooks.cs:317)
- `calibration_session`: "Calibration session {cal.Name} is cancelled" — terjadi bila `cal.DocStatus == DocStatus.Cancelled` (TalentReviewHook, TalentHooks.cs:338)
- `calibration_session`: "Calibration session {cal.Name} is finalized; reviews cannot be added to it" — terjadi bila `cal.DocStatus == DocStatus.Submitted` (TalentReviewHook, TalentHooks.cs:340)
- `calibration_session`: "Calibration session {cal.Name} is for another appraisal cycle" — terjadi bila `cal.Data.Str("appraisal_cycle") != d.Str("appraisal_cycle")` (TalentReviewHook, TalentHooks.cs:342)
- `calibration_session`: "{empId} is not in unit {calUnit} of calibration session {cal.Name}" — terjadi bila `cal.Data.Str("organization_unit") is { } calUnit && !(await Announcements.UnitChainAsync(m, await m.StrAsync("Employee", empId, "organization_unit", ct), ct)).Contains(calUnit)` (TalentReviewHook, TalentHooks.cs:345)
- `calibration_session`: "Calibration session {cal.Name} is finalized; 9-box levels are locked" — terjadi bila `cal.DocStatus == DocStatus.Submitted && (c.Previous!.Data.Str("performance_level") != d.Str("performance_level") || c.Previous.Data.Str("potential_level") != d.Str("potential_level") || NineBoxInputsChanged(c.Previous.Data, d))` (TalentReviewHook, TalentHooks.cs:351)
- `calibration_session`: "Calibration session {oldCal} is finalized; the review cannot be removed from it" — terjadi bila `c.Previous?.Data.Str("calibration_session") is { } oldCal && (await m.GetAsync("CalibrationSession", oldCal, ct))?.DocStatus == DocStatus.Submitted` (TalentReviewHook, TalentHooks.cs:355)

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
