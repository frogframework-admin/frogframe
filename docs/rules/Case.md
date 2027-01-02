<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis Case (Case)

Aturan yang dijalankan kode saat dokumen Case (Case) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **CaseHook**: Case: defaults from the case type, category and settings (priority, team, SLA policy, contact details), checks (requester kind, category of the type, assignee in the team, employees raise cases only for themselves), SLA due dates, whether the resolution needs approval, the timestamps of each step and the escalation counters.
- **TicketNotifier**: Inbox notifications (and so push) of help tickets: HR cases, IT incidents and IT service requests. The people who handle a ticket (assignee, otherwise the team) hear of a new ticket, an answer and a reopened one; the employee hears when it is taken up, when a question waits for them, when there is a reply and when it is resolved. Never the person who acted.

## Validasi (dokumen ditolak): Saat aksi workflow (approve/reject/...)

- `assigned_to`: "Assign the case to a member of the team, or accept it as a team member" — terjadi bila `team is null || !CaseRules.IsTeamMember(team.Data, me)` (CaseHook, CaseHooks.cs:235)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `case_type`: "Case type {type.Name} is not active" — terjadi bila `!type.Data.Bool("is_active") && prev?.Str("case_type") != type.Name` (CaseHook, CaseHooks.cs:114)
- `requester_type`: "Case type {type.Name} is for customer cases" (CaseHook, CaseHooks.cs:122)
- `requester_type`: "Case type {type.Name} is for employee cases" (CaseHook, CaseHooks.cs:124)
- `employee`: "You can only raise a case for yourself" — terjadi bila `!CaseRules.IsStaff(c.User) && !c.User.IsAdmin && d.Str("employee") != c.User.Attr("employee")` (CaseHook, CaseHooks.cs:130)
- `category`: "Category {categoryName} belongs to case type {categoryType}" — terjadi bila `category.Data.Str("case_type") is { } categoryType && categoryType != type.Name` (CaseHook, CaseHooks.cs:161)
- `team`: "Choose the team before assigning the case" — terjadi bila `d.Str("team") is not { } teamName` (CaseHook, CaseHooks.cs:174)
- `assigned_to`: "{assignee} is not an active member of team {teamName}" — terjadi bila `await m.GetAsync("CaseTeam", teamName, ct) is { } team && !CaseRules.IsTeamMember(team.Data, assignee)` (CaseHook, CaseHooks.cs:176)

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
