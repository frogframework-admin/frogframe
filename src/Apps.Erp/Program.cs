using Apps.Erp;
using Apps.Erp.Careers;
using Apps.Erp.Ess;
using Framework.AppHost;
using Framework.Metadata;
using Framework.Tenancy;

// FrogFrame ERP host. The web host itself (services, HTTP pipeline, migrations, seeding, Blazor root) is the framework's
// Framework.AppHost; this file only adds what belongs to the ERP. A framework-only host is src/Framework.Server.
var builder = FrogFrameHost.CreateBuilder(args);

builder.AddFrogFrameHost(o =>
{
    // Metadata: {ContentRoot}/Metadata (ERP DocTypes, workflows, translations).
    o.PageAssemblies.Add(typeof(ErpRegistration).Assembly);
    o.Endpoints.Add(app => app.MapEssApi());     // /api/ess/v1 (ESS mobile app)
    o.Endpoints.Add(app => app.MapCareersApi()); // /api/careers/v1/{tenant} (public careers portal, no sign-in)

    o.StartupTasks.Add(async (app, ct) =>
    {
        var clock = app.Services.GetService<TimeProvider>() ?? TimeProvider.System;
        var year = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), FieldTypeSettings.DefaultTimeZone).DateTime).Year;
        var tenants = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            app.Configuration["Bootstrap:TenantId"] ?? "acme",
        };
        foreach (var tenant in await app.Services.GetRequiredService<ITenantStore>().ListAsync(ct))
            if (tenant.IsActive) tenants.Add(tenant.Id);

        foreach (var tenant in tenants)
            await Apps.Erp.Hooks.IndonesiaHolidaySeeder.EnsureYearAsync(app.Services, tenant, year, app.Logger, ct);
    });

    // Role split (docs/guides/roles.md): active metadata that still names a broad role (group) gives all of its members
    // the group's full rights; typically a DocType or workflow an administrator published before the split.
    o.StartupTasks.Add((app, _) =>
    {
        foreach (var use in ErpRoles.FindGroupUses(app.Services.GetRequiredService<Framework.Metadata.IMetadataProvider>().Current))
            app.Logger.LogWarning("Permissions still name a role group, which gives every member its full rights: {Use}. Change them to granular roles (docs/guides/roles.md).", use);
        return Task.CompletedTask;
    });

    // Demo mode: workforce scheduling / organization sample data and sample business process models per tenant.
    o.DemoSeeders.Add(Apps.Erp.Hooks.WsmDemoSeeder.EnsureSampleDataAsync);
    o.DemoSeeders.Add(Apps.Erp.Hooks.ProcessDemoSeeder.EnsureSampleDataAsync);
    o.DemoSeeders.Add(Apps.Erp.Hooks.FeedbackDemoSeeder.EnsureSampleDataAsync);
});

// Extension points (RFC §2.5): hooks, validators, event handlers, reports, jobs, roles, navigation of the ERP modules
// (Core, Accounting, Finance, HR, Recruitment, Payroll, CRM, Stock, ITSM, Case, reports, daily jobs).
builder.Services.AddErpHooks();
Apps.Erp.Hooks.HolidayDates.AddErpHolidays(builder.Services); // warning for holidays without a date

// ESS mobile: bearer refresh tokens live longer (default 30 days) so employees do not sign in again every day.
builder.Services.Configure<Microsoft.AspNetCore.Authentication.BearerToken.BearerTokenOptions>(Microsoft.AspNetCore.Identity.IdentityConstants.BearerScheme,
    o => o.RefreshTokenExpiration = TimeSpan.FromDays(Math.Clamp(builder.Configuration.GetValue("Ess:RefreshTokenDays", 30), 1, 180)));

var app = builder.Build();
return await app.RunFrogFrameAsync(args);

public partial class Program;
