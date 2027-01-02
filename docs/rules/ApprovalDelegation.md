<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Approval Delegation (ApprovalDelegation)

Aturan yang dijalankan kode saat dokumen Approval Delegation (ApprovalDelegation) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **ApprovalDelegationHook**: Approval delegation: a supervisor appoints a substitute for a period. The substitute must be an active employee with a login, periods of one supervisor do not overlap, and two people cannot stand in for each other at the same time. Saving moves the waiting requests (DelegationChanged); new ones follow DelegateOfAsync.

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `status`: "{c.Doc.Name} is closed. Make a new delegation." — terjadi bila `prev.Str("status") != "Active"` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:29)
- `delegator`: "The supervisor cannot be changed. End this delegation and make a new one." — terjadi bila `prev.Str("delegator") != d.Str("delegator")` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:30)
- `delegate`: "The substitute cannot be changed. End this delegation and make a new one." — terjadi bila `prev.Str("delegate") != d.Str("delegate")` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:31)
- `status`: "A new delegation is active" — terjadi bila `status != "Active"` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:33)
- `from_date`: "The first day is required" — terjadi bila `d.Date("from_date") tidak ditemukan/kosong` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:35)
- `to_date`: "The last day is required" — terjadi bila `d.Date("to_date") tidak ditemukan/kosong` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:36)
- `from_date`: "The first day cannot be in the past" — terjadi bila `prev?.Date("from_date") != from && from < today` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:46)
- `to_date`: "The last day must be on or after the first day" — terjadi bila `to < from` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:47)
- `to_date`: "The last day cannot be in the past" — terjadi bila `prev?.Date("to_date") != to && to < today` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:48)
- `to_date`: "A delegation lasts at most {MaxDays} days. For longer, HR makes an Acting assignment." — terjadi bila `to.DayNumber - from.DayNumber >= MaxDays` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:49)
- `delegate`: "Choose someone else as the substitute" — terjadi bila `substitute.Name == delegator.Name` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:53)
- `delegate`: "{substitute.Data.Str("full_name") ?? substitute.Name} has left the company" — terjadi bila `substitute.Data.Str("status") == Hr.Left` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:54)
- `delegate`: "{substitute.Data.Str("full_name") ?? substitute.Name} has no login, so they cannot approve" — terjadi bila `users is not null && !(await users.ListAsync(c.Doc.TenantId, ct)).Any(u => u.Attr("employee") == substitute.Name)` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:56)
- `from_date`: "Overlaps with {other.Name} ({other.Data.Str("from_date")} to {other.Data.Str("to_date")})" — terjadi bila `(await m.QueryAsync("ApprovalDelegation", [new("delegator", "=", delegator.Name), new("status", "=", "Active")], ct, take: 200)).FirstOrDefault(Meets) is { } other` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:61)
- `delegate`: "{substitute.Data.Str("full_name") ?? substitute.Name} delegated to you in this period ({mutual.Name})" — terjadi bila `(await m.QueryAsync("ApprovalDelegation", [new("delegator", "=", substitute.Name), new("delegate", "=", delegator.Name), new("status", "=", "Active")], ct, take: 200)).FirstOrDefault(Meets) is { } mutual` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:63)

## Peringatan (dokumen tetap tersimpan): Saat simpan/submit (validasi)

- "{substitute.Data.Str("full_name") ?? substitute.Name} is on leave from {away.Data.Str("from_date")} to {away.Data.Str("to_date")}. On those days requests stay with you." — terjadi bila `away is not null` (ApprovalDelegationHook, ApprovalDelegationHooks.cs:69)

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
