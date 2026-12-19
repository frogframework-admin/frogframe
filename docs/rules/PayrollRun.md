<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Payroll Run (PayrollRun)

Aturan yang dijalankan kode saat dokumen Payroll Run (PayrollRun) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **PayrollRunHook**: Payroll Run: totals from submitted payslips; one active run per (company, period, unit). Submit: all run payslips must be submitted, then one journal: Dr salary expense per component &amp; cost center, Dr employer BPJS expense; Cr salary payable per employee (against = run, paid via Payment Entry), Cr PPh 21 payable (after DTP), Cr BPJS TK &amp; Kesehatan payable, Cr deduction component accounts (party = employee).
- **PayrollRunCreatePayslipsAction**: "Create payslips" action: draft payslip for each active employee of the company (and unit) who has a salary assignment. Idempotent.
- **PayrollRunSubmitPayslipsAction**: "Submit payslips" action: submits all draft payslips of this run before the run is submitted.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `period`: "{dup.Name} already covers this company, period, and unit" — terjadi bila `dup is not null` (PayrollRunHook, PayrollHooks.cs:900)

## Validasi (dokumen ditolak): Setelah simpan/submit (posting, efek ke dokumen lain)

- `name`: "{all.Count(s => s.DocStatus == DocStatus.Draft)} payslips are still draft; submit or delete them first" — terjadi bila `!(c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) && all.Any(s => s.DocStatus == DocStatus.Draft)` (PayrollRunHook, PayrollHooks.cs:920)
- `name`: "There are no submitted payslips in this payroll run" — terjadi bila `!(c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) && all.Count == 0` (PayrollRunHook, PayrollHooks.cs:921)
- `posting_date`: "The posting date is required" — terjadi bila `!(c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) && !(all.Count == 0)` (PayrollRunHook, PayrollHooks.cs:923)
- `name`: "Set '{label}' in Payroll Settings" — terjadi bila `!(c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) && !(all.Count == 0)` (PayrollRunHook, PayrollHooks.cs:926)
- `name`: "Payroll entry is out of balance by {posting.Difference}" — terjadi bila `!(c.Doc.DocStatus != DocStatus.Submitted || c.Previous?.DocStatus != DocStatus.Draft) && !(all.Count == 0) && posting.Difference != 0` (PayrollRunHook, PayrollHooks.cs:953)

## Tombol aksi gagal: Saat tombol aksi diklik

- "Set the period first" — terjadi bila `period is null` (PayrollRunCreatePayslipsAction, PayrollHooks.cs:977)
- "{msg} Failed: {string.Join("; ", failed.Take(10))}" — terjadi bila `!(period is null)` (PayrollRunCreatePayslipsAction, PayrollHooks.cs:1015)
- "{msg} Failed: {string.Join("; ", failed.Take(10))}" (PayrollRunSubmitPayslipsAction, PayrollHooks.cs:1044)

## Tombol aksi: Create payslips

Tombol **Create payslips** di form Payroll Run hanya tampil bila `doc.DocStatus == DocStatus.Draft && user.HasRole(ErpRoles.HrPayroll)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). "Create payslips" action: draft payslip for each active employee of the company (and unit) who has a salary assignment. Idempotent.

## Tombol aksi: Submit payslips

Tombol **Submit payslips** di form Payroll Run hanya tampil bila `doc.DocStatus == DocStatus.Draft && user.HasRole(ErpRoles.HrPayroll)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). "Submit payslips" action: submits all draft payslips of this run before the run is submitted.

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- BudgetControl: lihat `_shared-BudgetControl.md`
- Masters: lihat `_shared-Masters.md`
- Payroll: lihat `_shared-Payroll.md`
- Periods: lihat `_shared-Periods.md`
- Posting: lihat `_shared-Posting.md`
