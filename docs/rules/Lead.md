<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Lead (Lead)

Aturan yang dijalankan kode saat dokumen Lead (Lead) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **LeadHook**: Lead: duplicate warning on creation; conversion results (customer, contact, opportunity) are populated from documents referencing this lead.
- **LeadConvertAction**: "Convert to customer" action: creates Customer (+ lead), Contact (linked to Customer), optional Opportunity, then sets Lead → Converted. Runs as the user clicking the button (Sales permissions &amp; scope apply). The framework has no multi-document transaction from a form action, so if a step fails midway, compensation deletes the already-created documents (in reverse order, as the system user). If deletion itself fails, the message lists the remaining documents.

## Validasi (dokumen ditolak): Saat tombol aksi diklik

- `name`: "Set the default company (General Settings) and sales stages" — terjadi bila `company is null || stage is null` (LeadConvertAction, CrmHooks.cs:127)

## Tombol aksi gagal: Saat tombol aksi diklik

- "Set 'Customer group for converted leads' in CRM Settings" — terjadi bila `group is null` (LeadConvertAction, CrmHooks.cs:98)
- "Conversion failed: {ex.Message}.{tail}" (LeadConvertAction, CrmHooks.cs:146)

## Peringatan (dokumen tetap tersimpan): Saat dokumen baru disimpan

- "Possible duplicate: {docType} {dup.Name} has the same {field} ({value})" — terjadi bila `!(mode == "No") && (await m.QueryAsync(docType, [new FilterClause(field, "=", value)], ct, take: 1)).FirstOrDefault() is { } dup` (LeadHook, CrmHooks.cs:59)

## Tombol aksi: Convert to customer

Tombol **Convert to customer** di form Lead hanya tampil bila `doc.Data.Str("status") is not (Crm.Converted or "Unqualified") && (user.HasRole(ErpRoles.CrmLeadManagement) || user.HasRole(ErpRoles.CrmSales) || user.HasRole(ErpRoles.Manager))` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). "Convert to customer" action: creates Customer (+ lead), Contact (linked to Customer), optional Opportunity, then sets Lead → Converted. Runs as the user clicking the button (Sales permissions &amp; scope apply). The framework has no multi-document transaction from a form action, so if a step fails midway, compensation deletes the already-created documents (in reverse order, as the system user). If deletion itself fails, the message lists the remaining documents.

## Aturan bersama yang juga berlaku

- Masters: lihat `_shared-Masters.md`
- Uoms: lihat `_shared-Uoms.md`
