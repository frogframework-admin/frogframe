using Apps.Erp.Hooks;
using Apps.Erp.Reports;
using Framework.Documents;
using Framework.Files;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Apps.Erp.Ess;

/// <param name="TrainingProgram">A program from the list; or leave it out and give <paramref name="Title"/>.</param>
public sealed record EssTrainingRequest(string? TrainingProgram, string? Title, string? TrainingType, string? PreferredDate, decimal? EstimatedCost, string? Justification);

public sealed record EssSelfScore(int Index, int? SelfScore);
public sealed record EssSelfReview(List<EssSelfScore>? Goals, List<EssSelfScore>? Competencies, string? SelfComments);

/// <summary>
/// Records of the signed-in employee in the ESS app: yearly tax, own HR documents, training, joining and leaving checklists and the
/// self review of an appraisal. Reads only rows of the employee; changes go through DocumentService as the employee.
/// Documentation: docs/guides/ess-mobile-api.md sections 26–30.
/// </summary>
public sealed class EssRecordService(DocumentService docs, IDocumentStore store, IFileStore files, TimeProvider clock)
{
    // ------------------------------------------------------------------ yearly tax

    /// <summary>The years with submitted payslips or a certificate, newest first.</summary>
    public async Task<object> TaxYearsAsync(UserContext user, string employee, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var slips = await SlipsAsync(m, employee, null, ct);
        var certificates = await m.QueryAsync("TaxCertificate", [new("employee", "=", employee)], ct, "tax_year", "desc", 100);
        var years = slips.Select(s => int.Parse(s.Data.Str("period")![..4])).Concat(certificates.Select(c => (int)c.Data.Dec("tax_year"))).Distinct().OrderDescending();
        return new
        {
            items = years.Select(y => new
            {
                year = y, isFinal = slips.Any(s => s.Data.Str("period")!.StartsWith($"{y:0000}-", StringComparison.Ordinal) && s.Data.Bool("is_last_period")),
                hasPayslips = slips.Any(s => s.Data.Str("period")!.StartsWith($"{y:0000}-", StringComparison.Ordinal)),
                certificates = certificates.Where(c => (int)c.Data.Dec("tax_year") == y).Select(CertificateDto),
            }),
        };
    }

    public async Task<object> TaxYearAsync(UserContext user, string employee, int year, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var slips = await SlipsAsync(m, employee, year, ct);
        if (slips.Count == 0) throw new DocumentNotFoundException("Payslip", year.ToString("0000"));
        var comps = (await m.QueryAsync("SalaryComponent", [], ct, take: 2000)).ToDictionary(x => x.Name, StringComparer.Ordinal);
        var y = AnnualTax.Of(slips, comps, (await m.SingleAsync("PayrollSettings", ct)).Str("tax_allowance_component"));
        var certificates = await m.QueryAsync("TaxCertificate", [new("employee", "=", employee), new("tax_year", "=", (decimal)year)], ct, take: 20);
        return new
        {
            year, isFinal = y.IsFinal, isOfficial = false, firstPeriod = y.FirstPeriod, lastPeriod = y.LastPeriod, ptkpStatus = y.PtkpStatus,
            salary = y.Salary, taxAllowance = y.TaxAllowance, otherAllowances = y.Allowances, employerInsurance = y.Premiums, bonus = y.Bonus, gross = y.Gross,
            positionCost = y.Final?.PositionCost, pensionContributions = y.Final?.Pension, netIncome = y.Final?.Net, ptkp = y.Final?.Ptkp,
            taxableIncome = y.Final?.TaxableIncome, taxDue = y.Final?.TaxDue, taxWithheld = y.Withheld, borneByGovernment = y.BorneByGovernment,
            certificates = certificates.Select(CertificateDto),
        };
    }

    private static async Task<List<Document>> SlipsAsync(Masters m, string employee, int? year, CancellationToken ct)
    {
        List<FilterClause> filters = [new("employee", "=", employee), new(StandardFields.DocStatus, "=", (decimal)DocStatus.Submitted)];
        if (year is { } y) { filters.Add(new("period", ">=", $"{y:0000}-01")); filters.Add(new("period", "<=", $"{y:0000}-12")); }
        return (await m.QueryAsync("Payslip", filters, ct, "period", "asc", 1000)).Where(p => p.Data.Str("period") is { Length: >= 7 }).ToList();
    }

    private static object CertificateDto(Document c) => new
    {
        name = c.Name, form = c.Data.Str("certificate_type"), number = c.Data.Str("certificate_no"), issuedDate = c.Data.Str("issued_date"), fileUrl = Url(c.Data.Str("document")),
    };

    // ------------------------------------------------------------------ own documents

    /// <summary>Contracts, decisions about the job, warnings and training certificates of the employee, newest first.</summary>
    public async Task<IReadOnlyList<object>> DocumentsAsync(UserContext user, string employee, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        IReadOnlyList<FilterClause> mine = [new("employee", "=", employee), new(StandardFields.DocStatus, "=", (decimal)DocStatus.Submitted)];
        var contracts = await m.QueryAsync("EmploymentContract", mine, ct, take: 200);
        var changes = await m.QueryAsync("JobChange", mine, ct, take: 200);
        var warnings = await m.QueryAsync("DisciplinaryAction", mine, ct, take: 200);
        var list = new List<(string? Date, object Dto)>();
        foreach (var x in contracts)
            list.Add((x.Data.Str("start_date"), Dto("contract", x, x.Data.Str("contract_type"), x.Data.Str("contract_no"), x.Data.Str("start_date"), x.Data.Str("end_date"), x.Data.Str("status"), "document")));
        foreach (var x in changes)
            list.Add((x.Data.Str("effective_date"), Dto("job_change", x, x.Data.Str("change_reason"), x.Data.Str("decree_no"), x.Data.Str("effective_date"), null, x.WorkflowState, "attachment")));
        foreach (var x in warnings)
            list.Add((x.Data.Str("issued_date"), Dto("warning", x, x.Data.Str("warning_level"), x.Name, x.Data.Str("issued_date"), x.Data.Str("valid_until"), x.Data.Str("warning_status"), "attachment")));
        return list.OrderByDescending(x => x.Date, StringComparer.Ordinal).Select(x => x.Dto).ToList();

        static object Dto(string kind, Document x, string? title, string? number, string? date, string? until, string? status, string file) =>
            new { kind, name = x.Name, title, number, date, validUntil = until, status, fileUrl = Url(x.Data.Str(file)) };
    }

    // ------------------------------------------------------------------ training

    public async Task<IReadOnlyList<object>> ProgramsAsync(UserContext user, CancellationToken ct) =>
        (await new Masters(store, user.TenantId).QueryAsync("TrainingProgram", [], ct, "program_name", "asc", 500))
            .Where(p => !p.Data.ContainsKey("is_active") || p.Data.Bool("is_active"))
            .Select(p => (object)new
            {
                trainingProgram = p.Name, name = p.Data.Str("program_name"), trainingType = p.Data.Str("training_type"), provider = p.Data.Str("provider"),
                durationHours = p.Data.Dec("duration_hours"), estimatedCost = p.Data.Dec("estimated_cost"), syllabusHtml = p.Data.Str("syllabus"),
            }).ToList();

    /// <summary>Coming events of the company, and the employee's own past ones. Only the own row of an event is returned, never who else is in it.</summary>
    public async Task<object> EventsAsync(UserContext user, string employee, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var company = await m.StrAsync("Employee", employee, "company", ct);
        var now = clock.GetUtcNow();
        var events = (await m.QueryAsync("TrainingEvent", [new(StandardFields.DocStatus, "!=", (decimal)DocStatus.Cancelled)], ct, "start_at", "desc", 2000))
            .Select(e => (Event: e, Start: DatetimeFieldType.ToZone(e.Data.GetValueOrDefault("start_at")), End: DatetimeFieldType.ToZone(e.Data.GetValueOrDefault("end_at")),
                Mine: e.Data.Rows("attendees").FirstOrDefault(r => r.Str("employee") == employee))).ToList();
        object Dto((Document Event, DateTimeOffset? Start, DateTimeOffset? End, Dictionary<string, object?>? Mine) x) => new
        {
            name = x.Event.Name, title = x.Event.Data.Str("event_name"), trainingProgram = x.Event.Data.Str("training_program"), trainingType = x.Event.Data.Str("training_type"),
            trainer = x.Event.Data.Str("trainer"), startAt = x.Start, endAt = x.End, location = x.Event.Data.Str("location"),
            myStatus = x.Mine is null ? null : x.Mine.Str("attendance") ?? "Invited",
            myScore = x.Mine is not null && x.Mine.Dec("score") > 0 ? x.Mine.Dec("score") : (decimal?)null,
            certificateUrl = x.Mine?.Str("certificate") is null ? null : $"{EssEndpoints.Prefix}/training/events/{Uri.EscapeDataString(x.Event.Name)}/certificate",
        };
        return new
        {
            upcoming = events.Where(x => (x.End ?? x.Start) >= now && (x.Mine is not null || x.Event.Data.Str("company") is null || x.Event.Data.Str("company") == company)).OrderBy(x => x.Start).Select(Dto),
            history = events.Where(x => x.Mine is not null && (x.End ?? x.Start) < now).Select(Dto),
        };
    }

    /// <summary>The employee's own certificate of an event. Served here because the participant list itself is not readable.</summary>
    public async Task<(string FileName, string ContentType, byte[] Content)> CertificateAsync(UserContext user, string employee, string name, CancellationToken ct)
    {
        var e = await store.GetAsync(user.TenantId, "TrainingEvent", name, ct);
        var id = e?.Data.Rows("attendees").FirstOrDefault(r => r.Str("employee") == employee)?.Str("certificate");
        if (id is null || await files.GetAsync(user.TenantId, id, ct) is not { } f) throw new DocumentNotFoundException("TrainingEvent", name);
        return (f.Record.FileName ?? $"{name}.pdf", f.Record.ContentType, f.Content);
    }

    public async Task<Document> RequestTrainingAsync(UserContext user, string employee, EssTrainingRequest req, CancellationToken ct)
    {
        var errors = new List<FieldError>();
        if (string.IsNullOrWhiteSpace(req.TrainingProgram) && string.IsNullOrWhiteSpace(req.Title)) errors.Add(new("title", "Choose a program or say which training"));
        if (string.IsNullOrWhiteSpace(req.Justification)) errors.Add(new("justification", "Say why you need it"));
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        var payload = new Dictionary<string, object?> { ["employee"] = employee, ["justification"] = req.Justification!.Trim() };
        void Put(string field, object? value) { if (value is not null and not "") payload[field] = value; }
        Put("training_program", req.TrainingProgram?.Trim()); Put("training_title", req.Title?.Trim()); Put("training_type", req.TrainingType?.Trim());
        Put("preferred_date", req.PreferredDate?.Trim()); Put("estimated_cost", req.EstimatedCost);
        var doc = await docs.InsertAsync(user, "TrainingRequest", payload, "Created via ESS Mobile", ct);
        return await docs.RunActionAsync(user, "TrainingRequest", doc.Name, "Submit for approval", doc.Version, null, ct);
    }

    public static object TrainingRequestDto(Document d) => new
    {
        name = d.Name, trainingProgram = d.Data.Str("training_program"), title = d.Data.Str("training_title"), trainingType = d.Data.Str("training_type"),
        preferredDate = d.Data.Str("preferred_date"), estimatedCost = d.Data.Dec("estimated_cost"), justification = d.Data.Str("justification"),
        approver = d.Data.Str("approver"), state = d.WorkflowState ?? "Draft", created = d.Created,
    };

    // ------------------------------------------------------------------ joining and leaving

    /// <summary>The employee's onboarding and offboarding checklists. HR and the departments tick the tasks; the employee follows them.</summary>
    public async Task<IReadOnlyList<object>> ChecklistsAsync(UserContext user, string employee, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var result = new List<object>();
        foreach (var (docType, kind, day) in new[] { ("OnboardingList", "onboarding", "start_date"), ("OffboardingList", "offboarding", "last_working_date") })
            foreach (var x in await m.QueryAsync(docType, [new("employee", "=", employee)], ct, StandardFields.Created, "desc", 20))
            {
                if (x.Data.Str("status") == "Cancelled") continue;
                var tasks = x.Data.Rows("checklist");
                var mentor = await m.GetAsync("Employee", x.Data.Str("mentor"), ct);
                result.Add(new
                {
                    kind, name = x.Name, status = x.Data.Str("status"), date = x.Data.Str(day), targetDate = x.Data.Str("target_completion_date"),
                    done = tasks.Count(t => t.Bool("is_done")), total = tasks.Count,
                    mentor = mentor is null ? null : new { employee = mentor.Name, fullName = mentor.Data.Str("full_name"), workEmail = mentor.Data.Str("work_email"), mobile = mentor.Data.Str("mobile"), photoUrl = EssEndpoints.PhotoUrl(mentor.Data.Str("photo")) },
                    tasks = tasks.Select(t => new { task = t.Str("task"), responsible = t.Str("responsible"), dueDate = t.Str("due_date"), isDone = t.Bool("is_done") }),
                });
            }
        return result;
    }

    // ------------------------------------------------------------------ appraisal: self review

    public async Task<IReadOnlyList<object>> AppraisalsAsync(UserContext user, string employee, CancellationToken ct)
    {
        var m = new Masters(store, user.TenantId);
        var result = new List<object>();
        foreach (var a in await m.QueryAsync("Appraisal", [new("employee", "=", employee), new(StandardFields.DocStatus, "!=", (decimal)DocStatus.Cancelled)], ct, StandardFields.Created, "desc", 50))
            result.Add(await AppraisalSummaryAsync(m, a, ct));
        return result;
    }

    public async Task<object> AppraisalAsync(UserContext user, string employee, string name, CancellationToken ct)
    {
        var doc = await OwnAppraisalAsync(user, employee, name, ct);
        var done = IsDone(doc);
        object Row(Dictionary<string, object?> r, int i, string title) => new
        {
            index = i, title = r.Str(title), target = r.Str("target"), weight = r.ContainsKey("weight") ? r.Dec("weight") : (decimal?)null,
            requiredLevel = r.ContainsKey("required_level") ? r.Dec("required_level") : (decimal?)null, selfScore = Score(r, "self_score"),
            managerScore = done ? Score(r, "manager_score") : null, comments = done ? r.Str("comments") : null,
        };
        return new
        {
            appraisal = await AppraisalSummaryAsync(new Masters(store, user.TenantId), doc, ct),
            goals = doc.Data.Rows("goals").Select((r, i) => Row(r, i, "goal")),
            competencies = doc.Data.Rows("competencies").Select((r, i) => Row(r, i, "competency_name")),
            selfComments = doc.Data.Str("self_comments"),
            reviewerComments = done ? doc.Data.Str("reviewer_comments") : null, developmentPlan = done ? doc.Data.Str("development_plan") : null,
        };
    }

    /// <summary>Saves the self scores (1–5) and comments; what is not sent stays. Only while the review is with the employee.</summary>
    public async Task SaveSelfReviewAsync(UserContext user, string employee, string name, EssSelfReview body, CancellationToken ct)
    {
        var doc = await OwnAppraisalAsync(user, employee, name, ct);
        if (doc.WorkflowState is not (null or "Draft")) throw new ValidationFailedException([new FieldError("name", "The self review was already sent")]);
        var patch = new Dictionary<string, object?>();
        var errors = new List<FieldError>();
        void Scores(string table, string path, List<EssSelfScore>? scores)
        {
            if (scores is null) return;
            var rows = doc.Data.Rows(table).Select(r => new Dictionary<string, object?>(r)).ToList();
            foreach (var s in scores)
            {
                if (s.Index < 0 || s.Index >= rows.Count) errors.Add(new($"{path}[{s.Index}]", "There is no such row"));
                else if (s.SelfScore is < 1 or > 5) errors.Add(new($"{path}[{s.Index}]", "Give a score from 1 to 5"));
                else rows[s.Index]["self_score"] = s.SelfScore is { } v ? (long)v : null;
            }
            patch[table] = rows;
        }
        Scores("goals", "goals", body.Goals);
        Scores("competencies", "competencies", body.Competencies);
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        if (body.SelfComments is not null) patch["self_comments"] = body.SelfComments.Trim();
        if (patch.Count > 0) await docs.UpdateAsync(user, "Appraisal", name, doc.Version, patch, ct);
    }

    public async Task SubmitSelfReviewAsync(UserContext user, string employee, string name, CancellationToken ct)
    {
        var doc = await OwnAppraisalAsync(user, employee, name, ct);
        var open = doc.Data.Rows("goals").Count(r => r.Dec("self_score") <= 0) + doc.Data.Rows("competencies").Count(r => r.Dec("self_score") <= 0);
        if (open > 0) throw new ValidationFailedException([new FieldError("goals", $"{open} score(s) are still empty")]);
        await docs.RunActionAsync(user, "Appraisal", name, "Submit self review", doc.Version, null, ct);
    }

    private async Task<Document> OwnAppraisalAsync(UserContext user, string employee, string name, CancellationToken ct)
    {
        var doc = await docs.GetAsync(user, "Appraisal", name, ct);
        return doc.Data.Str("employee") == employee && doc.DocStatus != DocStatus.Cancelled ? doc : throw new DocumentNotFoundException("Appraisal", name);
    }

    private static bool IsDone(Document a) => a.WorkflowState == "Completed";

    private static async Task<object> AppraisalSummaryAsync(Masters m, Document a, CancellationToken ct)
    {
        var cycle = await m.GetAsync("AppraisalCycle", a.Data.Str("appraisal_cycle"), ct);
        var done = IsDone(a);
        return new
        {
            name = a.Name, cycle = cycle?.Data.Str("cycle_name") ?? a.Data.Str("appraisal_cycle"), startDate = cycle?.Data.Str("start_date"), endDate = cycle?.Data.Str("end_date"),
            reviewer = a.Data.Str("reviewer"), reviewerName = await m.StrAsync("Employee", a.Data.Str("reviewer"), "full_name", ct), state = a.WorkflowState ?? "Draft",
            canEdit = a.WorkflowState is null or "Draft",
            // The outcome counts once the supervisor completed the review, not while it is being written.
            finalScore = done ? a.Data.Dec("final_score") : (decimal?)null, competencyScore = done ? Score(a.Data, "competency_score") : null, rating = done ? a.Data.Str("rating") : null,
        };
    }

    private static decimal? Score(IDictionary<string, object?> r, string field) => r.Dec(field) is > 0 and var v ? v : null;

    private static string? Url(string? fileId) => fileId is null ? null : $"/files/{Uri.EscapeDataString(fileId)}";
}

public static class EssRecordEndpoints
{
    public static IEndpointRouteBuilder MapEssRecordApi(this IEndpointRouteBuilder g)
    {
        static EssRecordService Svc(IServiceProvider sp) => sp.GetRequiredService<EssRecordService>();

        g.MapGet("/tax", (Func<HttpContext, Task<IResult>>)(http => EssEndpoints.Ess(http, async (user, emp, sp, ct) => Results.Ok(await Svc(sp).TaxYearsAsync(user, emp, ct)))));
        g.MapGet("/tax/{year:int}", (HttpContext http, int year) => EssEndpoints.Ess(http, async (user, emp, sp, ct) => Results.Ok(await Svc(sp).TaxYearAsync(user, emp, year, ct))));
        g.MapGet("/my-documents", (Func<HttpContext, Task<IResult>>)(http => EssEndpoints.Ess(http, async (user, emp, sp, ct) => Results.Ok(new { items = await Svc(sp).DocumentsAsync(user, emp, ct) }))));
        g.MapGet("/checklists", (Func<HttpContext, Task<IResult>>)(http => EssEndpoints.Ess(http, async (user, emp, sp, ct) => Results.Ok(new { items = await Svc(sp).ChecklistsAsync(user, emp, ct) }))));

        g.MapGet("/training/programs", (Func<HttpContext, Task<IResult>>)(http => EssEndpoints.Ess(http, async (user, emp, sp, ct) => Results.Ok(new { items = await Svc(sp).ProgramsAsync(user, ct) }))));
        g.MapGet("/training/events", (Func<HttpContext, Task<IResult>>)(http => EssEndpoints.Ess(http, async (user, emp, sp, ct) => Results.Ok(await Svc(sp).EventsAsync(user, emp, ct)))));
        g.MapGet("/training/events/{name}/certificate", (HttpContext http, string name) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            var f = await Svc(sp).CertificateAsync(user, emp, name, ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(f.Content, f.ContentType, f.FileName);
        }));
        g.MapGet("/training/requests", (Func<HttpContext, Task<IResult>>)(http => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(new { items = (await sp.GetRequiredService<EssRequestService>().MineAsync(user, "TrainingRequest", "employee", emp, 100, ct)).Select(EssRecordService.TrainingRequestDto) }))));
        g.MapPost("/training/requests", (HttpContext http, EssTrainingRequest body) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Json(EssRecordService.TrainingRequestDto(await Svc(sp).RequestTrainingAsync(user, emp, body, ct)), statusCode: StatusCodes.Status201Created)));
        g.MapPost("/training/requests/{name}/withdraw", (HttpContext http, string name) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
            Results.Ok(EssRecordService.TrainingRequestDto(await sp.GetRequiredService<EssRequestService>().WithdrawAsync(user, "TrainingRequest", "employee", emp, name, ct)))));

        g.MapGet("/appraisals", (Func<HttpContext, Task<IResult>>)(http => EssEndpoints.Ess(http, async (user, emp, sp, ct) => Results.Ok(new { items = await Svc(sp).AppraisalsAsync(user, emp, ct) }))));
        g.MapGet("/appraisals/{name}", (HttpContext http, string name) => EssEndpoints.Ess(http, async (user, emp, sp, ct) => Results.Ok(await Svc(sp).AppraisalAsync(user, emp, name, ct))));
        g.MapPut("/appraisals/{name}/self-review", (HttpContext http, string name, EssSelfReview body) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            await Svc(sp).SaveSelfReviewAsync(user, emp, name, body, ct);
            return Results.Ok(await Svc(sp).AppraisalAsync(user, emp, name, ct));
        }));
        g.MapPost("/appraisals/{name}/submit", (HttpContext http, string name) => EssEndpoints.Ess(http, async (user, emp, sp, ct) =>
        {
            await Svc(sp).SubmitSelfReviewAsync(user, emp, name, ct);
            return Results.Ok(await Svc(sp).AppraisalAsync(user, emp, name, ct));
        }));
        return g;
    }
}
