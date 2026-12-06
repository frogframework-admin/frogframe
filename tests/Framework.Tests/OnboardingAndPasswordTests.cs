using System.Security.Claims;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Metadata;
using Framework.Persistence;
using Framework.Security;
using Framework.Web.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Employee onboarding: optional user creation with employee_number as username, default password,
/// sync from Employee -> UserAccount, forced password change middleware, and automatic draft SalaryAssignment.
/// </summary>
sealed partial class Tests
{
    [Test]
    public async Task Onboarding_employee_create_user_sync_and_draft_salary_assignment()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Security:DefaultUserPassword"] = "Qwerty@123456",
            })
            .Build();

        await using var sp = BuildEssRequestProvider(services =>
        {
            services.AddSingleton<IConfiguration>(config);
        });
        var (docs, store, _) = await MatrixSetupAsync(sp);
        var users = sp.GetRequiredService<UserManager<UserAccount>>();
        var sys = UserContext.System("acme");

        // Additional unit, job profile, grade, payroll settings, and salary components.
        await docs.InsertAsync(sys, "OrganizationUnit", new Dictionary<string, object?> { ["org_unit_code"] = "IT", ["org_unit_name"] = "IT", ["company"] = "ACME", ["unit_type"] = "Department", ["staffing_model"] = "Job" });
        await docs.InsertAsync(sys, "OrganizationUnit", new Dictionary<string, object?> { ["org_unit_code"] = "FIN", ["org_unit_name"] = "Finance", ["company"] = "ACME", ["unit_type"] = "Department", ["staffing_model"] = "Job" });
        await docs.InsertAsync(sys, "JobProfile", new Dictionary<string, object?> { ["job_code"] = "DEV", ["job_title"] = "Developer", ["is_active"] = true });
        await docs.InsertAsync(sys, "Grade", new Dictionary<string, object?>
        {
            ["grade_code"] = "G3", ["grade_name"] = "Grade 3", ["grade_level"] = 3L, ["is_active"] = true,
            ["pay_ranges"] = new List<Dictionary<string, object?>>
            {
                new() { ["company"] = "ACME", ["currency"] = "IDR", ["min_salary"] = 6_000_000m, ["mid_salary"] = 7_500_000m, ["max_salary"] = 9_000_000m, ["valid_from"] = "2026-01-01" },
            },
        });

        await docs.InsertAsync(sys, "SalaryComponent", new Dictionary<string, object?>
        {
            ["component_name"] = "Gaji Pokok", ["component_type"] = "Earning", ["calculation_type"] = "Fixed",
            ["is_active"] = true, ["is_regular"] = true, ["include_in_new_employee"] = true, ["default_amount"] = 0m,
        });
        await docs.InsertAsync(sys, "SalaryComponent", new Dictionary<string, object?>
        {
            ["component_name"] = "Tunjangan Transport", ["component_type"] = "Earning", ["calculation_type"] = "Fixed",
            ["is_active"] = true, ["is_regular"] = true, ["include_in_new_employee"] = true, ["default_amount"] = 500_000m,
        });
        await docs.InsertAsync(sys, "SalaryComponent", new Dictionary<string, object?>
        {
            ["component_name"] = "Potongan Koperasi", ["component_type"] = "Deduction", ["calculation_type"] = "Fixed",
            ["is_active"] = true, ["include_in_new_employee"] = true, ["default_amount"] = 100_000m,
        });
        await docs.InsertAsync(sys, "SalaryComponent", new Dictionary<string, object?>
        {
            ["component_name"] = "Bonus Formula", ["component_type"] = "Earning", ["calculation_type"] = "Formula",
            ["abbreviation"] = "BON", ["formula"] = "1000", ["is_active"] = true,
        });
        await docs.SetSingleAsync(sys, "PayrollSettings", new Dictionary<string, object?> { ["base_salary_component"] = "Gaji Pokok" });

        // Create employee with create_user_account = true.
        var emp = await docs.InsertAsync(sys, "Employee", new Dictionary<string, object?>
        {
            ["employee_number"] = "EMP-2026-01",
            ["full_name"] = "Budi Santoso",
            ["gender"] = "Male",
            ["date_of_birth"] = "1995-05-10",
            ["company"] = "ACME",
            ["organization_unit"] = "IT",
            ["job_profile"] = "DEV",
            ["grade"] = "G3",
            ["hire_date"] = "2026-05-01",
            ["work_email"] = "budi@acme.co.id",
            ["create_user_account"] = true,
        });
        await DrainErpOutboxAsync(sp);

        // 1. Verify UserAccount was created with NIK (employee_number) lowercase username, Employee role, default password, MustChangePassword = true.
        var account = await users.FindByNameAsync("emp-2026-01");
        Assert.True(account is not null, "user account created from employee_number");
        Assert.Equal("Budi Santoso", account!.FullName, "full name copied");
        Assert.Equal("budi@acme.co.id", account.Email, "email copied");
        Assert.Equal("IT", account.Department, "department copied from organization_unit");
        Assert.Equal("EMP-2026-01", account.EmployeeId, "linked employee id");
        Assert.True(account.Roles.Contains("Employee"), "default Employee role");
        Assert.True(account.MustChangePassword, "must change default password on first login");
        Assert.True(await users.CheckPasswordAsync(account, "Qwerty@123456"), "default password from config works");

        var refreshedEmp = await docs.GetAsync(sys, "Employee", emp.Name);
        Assert.Equal(account.Id, refreshedEmp.Data.Str("user_id"), "Employee.user_id updated");

        // 2. Verify updating Employee syncs FullName, Email, Department to UserAccount.
        await docs.UpdateAsync(sys, "Employee", emp.Name, refreshedEmp.Version, new Dictionary<string, object?>
        {
            ["full_name"] = "Budi S.",
            ["work_email"] = "budi.s@acme.co.id",
            ["organization_unit"] = "FIN",
        });
        await DrainErpOutboxAsync(sp);

        var synced = await users.FindByIdAsync(account.Id);
        Assert.Equal("Budi S.", synced!.FullName, "full name synced from employee");
        Assert.Equal("budi.s@acme.co.id", synced.Email, "email synced from employee");
        Assert.Equal("FIN", synced.Department, "department synced from employee");

        // 3. Verify Draft SalaryAssignment was created with Fixed components only and is ignored by Payroll until submitted.
        var m = new Masters(store, "acme");
        var sas = await m.QueryAsync("SalaryAssignment", [new FilterClause("employee", "=", emp.Name)], default, take: 10);
        Assert.Equal(1, sas.Count, "one draft salary assignment created");
        var draftSa = sas[0];
        Assert.Equal(DocStatus.Draft, draftSa.DocStatus, "created as Draft for HR-Comben review");
        Assert.Equal(6_000_000m, draftSa.Data.Rows("earnings").First(r => r.Str("salary_component") == "Gaji Pokok").Dec("amount"), "base salary from grade min");
        Assert.Equal(500_000m, draftSa.Data.Rows("earnings").First(r => r.Str("salary_component") == "Tunjangan Transport").Dec("amount"), "fixed allowance default");
        Assert.Equal(100_000m, draftSa.Data.Rows("deductions").First(r => r.Str("salary_component") == "Potongan Koperasi").Dec("amount"), "fixed deduction default");
        Assert.True(!draftSa.Data.Rows("earnings").Any(r => r.Str("salary_component") == "Bonus Formula"), "formula components excluded");

        Assert.True(await Payroll.AssignmentAsync(m, emp.Name, new DateOnly(2026, 5, 31), default) is null, "draft salary assignment not used by payroll");
        await docs.RunActionAsync(sys, "SalaryAssignment", draftSa.Name, DocActions.Submit, draftSa.Version, null);
        Assert.True(await Payroll.AssignmentAsync(m, emp.Name, new DateOnly(2026, 5, 31), default) is not null, "submitted salary assignment is used by payroll");
    }

    [Test]
    public async Task PasswordChange_middleware_redirects_until_changed()
    {
        var nextCalled = false;
        var middleware = new PasswordChangeRequirementMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        static DefaultHttpContext MakeCtx(string path, bool mustChange)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Path = path;
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, "emp-1"),
                new(FrogFrameClaims.Tenant, "acme"),
            };
            if (mustChange) claims.Add(new Claim(FrogFrameClaims.MustChangePasswordClaim, "1"));
            ctx.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
            return ctx;
        }

        // Browser path blocked -> redirects to /account/password?required=1
        var c1 = MakeCtx("/app/Employee", mustChange: true);
        await middleware.InvokeAsync(c1);
        Assert.True(!nextCalled, "app route blocked");
        Assert.Equal("/account/password?required=1", c1.Response.Headers.Location.ToString(), "redirects to change password");

        // API path blocked -> 403
        var c2 = MakeCtx("/api/docs/Employee", mustChange: true);
        await middleware.InvokeAsync(c2);
        Assert.Equal(403, c2.Response.StatusCode, "api returns 403");

        // /account/password allowed
        nextCalled = false;
        var c3 = MakeCtx("/account/password", mustChange: true);
        await middleware.InvokeAsync(c3);
        Assert.True(nextCalled, "change password page allowed");

        // After password changed (no claim) -> app route allowed
        nextCalled = false;
        var c4 = MakeCtx("/app/Employee", mustChange: false);
        await middleware.InvokeAsync(c4);
        Assert.True(nextCalled, "normal route allowed after change");
    }
}
