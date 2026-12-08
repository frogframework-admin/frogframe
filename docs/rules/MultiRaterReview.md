<!-- Dihasilkan otomatis oleh tools/generate_ai_rules.py dari kode hook. Jangan diedit manual; jalankan ulang skripnya. -->

# Aturan bisnis 360 Feedback (MultiRaterReview)

Aturan yang dijalankan kode saat dokumen 360 Feedback (MultiRaterReview) disimpan, di-submit, dibatalkan, atau diproses. Gunakan untuk menjelaskan kenapa dokumen ditolak, kenapa muncul peringatan, atau kenapa tombol tidak tampil.

## Ringkasan perilaku

- **MultiRaterReviewHook**: 360 Feedback: status and results are written by the system only; who may change the rater list depends on the status; Self and Manager rows are added automatically; one review per employee and cycle.
- **MultiRaterSubmitNominationsAction**: Employee (or HR) sends the nominated raters to the manager.
- **MultiRaterSendRequestsAction**: Manager (or HR) approves the raters: one Feedback Response per new rater, the raters are notified and the review is In progress. HR can use it again later for raters added afterwards.
- **MultiRaterCloseAction**: HR closes the review: results with the anonymity rule, copied to the appraisal; open responses are removed.
- **MultiRaterCancelAction**: HR cancels a review that is not closed; open requests are withdrawn.

## Validasi (dokumen ditolak): Pemeriksaan Sig

- `reviewers`: "{removed.Str("rater_name") ?? removed.Str("rater")} has already been asked for feedback and cannot be removed" (MultiRaterReviewHook, FeedbackHooks.cs:323)
- `{path}`: "{rater} is listed more than once" — terjadi bila `!seen.Add(rater)` (MultiRaterReviewHook, FeedbackHooks.cs:340)
- `{path}`: "The Self row must be the employee" — terjadi bila `!(rater is null) && rel == MultiRater.Self && rater != employee` (MultiRaterReviewHook, FeedbackHooks.cs:341)
- `{path}`: "The employee can only rate as Self" — terjadi bila `!(rater is null) && rel != MultiRater.Self && rater == employee` (MultiRaterReviewHook, FeedbackHooks.cs:342)
- `{path}`: "Employee {rater} not found" — terjadi bila `emp is null` (MultiRaterReviewHook, FeedbackHooks.cs:346)
- `reviewers`: "At most {max} raters (self and manager included)" — terjadi bila `!(prev.Str(f) == d.Str(f)) && !(!hr && !isManager) && !(f != "due_date" && status != MultiRater.Nominating) && !(rater is null) && max > 0 && rows.Count > max` (MultiRaterReviewHook, FeedbackHooks.cs:350)

## Validasi (dokumen ditolak): Saat simpan/submit (validasi)

- `status`: "This 360 feedback is {status.ToLowerInvariant()} and can no longer be changed" — terjadi bila `prev is not null && !system && status is MultiRater.Closed or MultiRater.Cancelled` (MultiRaterReviewHook, FeedbackHooks.cs:264)
- `{f}`: "Only HR or the manager can change this" — terjadi bila `!(prev.Str(f) == d.Str(f)) && !hr && !isManager` (MultiRaterReviewHook, FeedbackHooks.cs:278)
- `{f}`: "Employee, cycle and template can only be changed while the raters are being nominated" — terjadi bila `!(prev.Str(f) == d.Str(f)) && !(!hr && !isManager) && f != "due_date" && status != MultiRater.Nominating` (MultiRaterReviewHook, FeedbackHooks.cs:280)
- `appraisal_cycle`: "{employee} already has 360 feedback {dup.Name} in this cycle" — terjadi bila `!(prev.Str(f) == d.Str(f)) && !(!hr && !isManager) && !(f != "due_date" && status != MultiRater.Nominating) && dup is not null` (MultiRaterReviewHook, FeedbackHooks.cs:286)
- `template`: "Feedback template {template.Name} is not active" — terjadi bila `!(prev.Str(f) == d.Str(f)) && !(!hr && !isManager) && !(f != "due_date" && status != MultiRater.Nominating) && (prev is null || prev.Str("template") != d.Str("template")) && template.Data.TryGetValue("is_active", out var act) && act is false` (MultiRaterReviewHook, FeedbackHooks.cs:290)

## Tombol aksi gagal: Saat tombol aksi diklik

- "Not available." — terjadi bila `!IsVisible(ctx.User, ctx.Doc)` (MultiRaterSubmitNominationsAction, FeedbackHooks.cs:369)
- "The feedback template no longer exists." — terjadi bila `!(!IsVisible(ctx.User, ctx.Doc)) && template is null` (MultiRaterSubmitNominationsAction, FeedbackHooks.cs:373)
- "Nominate at least {minPeers} peers (now {peers})." — terjadi bila `!(!IsVisible(ctx.User, ctx.Doc)) && !(template is null) && peers < minPeers` (MultiRaterSubmitNominationsAction, FeedbackHooks.cs:377)
- "Nominate at least {minReports} direct reports (now {reports})." — terjadi bila `available >= minReports && reports < minReports` (MultiRaterSubmitNominationsAction, FeedbackHooks.cs:385)
- "Not available." — terjadi bila `!IsVisible(ctx.User, ctx.Doc)` (MultiRaterSendRequestsAction, FeedbackHooks.cs:428)
- "Set a feedback due date that is today or later first." — terjadi bila `!(!IsVisible(ctx.User, ctx.Doc)) && d.Date("due_date") is not { } due || due < today` (MultiRaterSendRequestsAction, FeedbackHooks.cs:432)
- "There are no new raters to send requests to." — terjadi bila `!(!IsVisible(ctx.User, ctx.Doc)) && !(d.Date("due_date") is not { } due || due < today) && created.Count == 0` (MultiRaterSendRequestsAction, FeedbackHooks.cs:448)
- "Not available." — terjadi bila `!IsVisible(ctx.User, ctx.Doc)` (MultiRaterCloseAction, FeedbackHooks.cs:484)
- "Not available." — terjadi bila `!IsVisible(ctx.User, ctx.Doc)` (MultiRaterCancelAction, FeedbackHooks.cs:573)

## Tombol aksi: Send raters for approval

Tombol **Send raters for approval** di form 360 Feedback hanya tampil bila `doc.Data.Str("status") == MultiRater.Nominating && (MultiRater.IsHr(user) || (user.Attr("employee") is { } me && me == doc.Data.Str("employee")))` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Employee (or HR) sends the nominated raters to the manager.

## Tombol aksi: Send feedback requests

Tombol **Send feedback requests** di form 360 Feedback hanya tampil bila `None` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). Manager (or HR) approves the raters: one Feedback Response per new rater, the raters are notified and the review is In progress. HR can use it again later for raters added afterwards.

## Tombol aksi: Close and show results

Tombol **Close and show results** di form 360 Feedback hanya tampil bila `doc.Data.Str("status") == MultiRater.InProgress && MultiRater.IsHr(user)` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). HR closes the review: results with the anonymity rule, copied to the appraisal; open responses are removed.

## Tombol aksi: Cancel 360 feedback

Tombol **Cancel 360 feedback** di form 360 Feedback hanya tampil bila `MultiRater.IsHr(user) && doc.Data.Str("status") is MultiRater.Nominating or MultiRater.AwaitingApproval or MultiRater.InProgress` (WorkflowState = state workflow, DocStatus = Draft/Submitted, HasRole = peran user). HR cancels a review that is not closed; open requests are withdrawn.

## Aturan bersama yang juga berlaku

- Approval: lihat `_shared-Approval.md`
- Masters: lihat `_shared-Masters.md`
