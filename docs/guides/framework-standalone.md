# Running FrogFrame without an application

FrogFrame is a framework; the ERP (`src/Apps.Erp`) is one application built on it. The framework projects build, run
and are tested without the ERP:

| Project | What it is | Depends on |
|---|---|---|
| `Framework.Scripting.Abstractions` | Script facade | – |
| `Framework.Core` | Metadata, documents, workflows, permissions, stores | Scripting.Abstractions |
| `Framework.Scripting` | Server/client scripts (Roslyn) | Core |
| `Framework.Web` | Desk UI, Identity, API, printing, AI | Core, Scripting |
| `Framework.Persistence.PostgreSql` | PostgreSQL stores, migrations, reporting | Core |
| `Framework.AppHost` | Generic web host: services, HTTP pipeline, migration step, startup seeding, Blazor root (`FrogFrameApp`, `FrogFrameRoutes`) | Web, Persistence |
| `Framework.Server` | FrogFrame on its own (runnable) | AppHost |
| `Apps.Erp` | The ERP application | AppHost (and the framework) |

No `Framework.*` project references an `Apps.*` project, uses an application namespace, or names an application
DocType. CI checks this with `python3 tools/check_framework_independence.py`, and runs the framework-only test suite
`tests/Framework.Standalone.Tests` (no application assembly is loaded). `tests/Framework.Tests` is the integration
suite of the framework together with the ERP.

## Run the framework alone

```bash
dotnet run --project src/Framework.Server          # http://localhost:5090, in-memory storage
dotnet run --project src/Framework.Server --Persistence:Provider=PostgreSql \
  --ConnectionStrings:FrogFrame="Host=localhost;Database=frogframe_solo;Username=frogframe;Password=..."
dotnet run --project tests/Framework.Standalone.Tests
```

In Development the demo administrator `admin` (password from `Demo:Password`) is seeded. Without an application the
tenant gets:

- navigation: Home, Inbox, Dashboard, Reports, and the **Administration** module inside a **System** application;
- roles: Administrator, System Manager, User, Manager (new users, API keys and permission rules default to **User**);
- the DocTypes in `src/Framework.Server/Metadata` (a sample `Note`); design more at *Administration › DocType Metadata*.

## Build an application on the framework

An application is a class library or web project that registers its parts through the framework's extension points.
Its host is a few lines:

```csharp
using Framework.AppHost;

var builder = FrogFrameHost.CreateBuilder(args);
builder.AddFrogFrameHost(o =>
{
    o.PageAssemblies.Add(typeof(MyApp).Assembly);   // Razor pages (@page) of the application
    o.Endpoints.Add(app => app.MapMyApi());         // optional extra endpoints
    o.DemoSeeders.Add(MyDemoData.SeedAsync);        // optional demo data per tenant (demo mode only)
});
builder.Services.AddMyApp();                        // hooks, reports, jobs and the registrations below
var app = builder.Build();
return await app.RunFrogFrameAsync(args);           // migration step or web server
```

Metadata is read from `{ContentRoot}/Metadata` (`FrogFrameHostOptions.MetadataPath` to change it).

| Extension point | Registers | ERP example |
|---|---|---|
| `NavigationMenuDefaults.Register(NavigationDefaultsContribution)` | Applications, modules, menu groups and menu items seeded for every tenant (stable, tenant-scoped IDs) | `ErpNavigation.Register()` |
| `NavigationMenuDefaults.UseAdministrationApplication(...)` | Puts the framework's Administration module into one of the application's apps (otherwise a *System* app is seeded) | IT application |
| `RoleDefaults.RegisterAppRoles(...)`, `RoleDefaults.DefaultMemberRole` | Business roles seeded for every tenant (id `role_{tenant}_{name}`); the role every ordinary user holds | `ErpRoles.Register()`: Employee, HR, Finance, ..., granular roles; member role *Employee* |
| `RoleGroups.Register(...)` | Role groups and segregation-of-duty conflicts | `ErpRoles.Groups`, `ErpRoles.Conflicts` |
| `IPersonDirectory` (DI) | The DocType of the people behind user accounts (`UserAccount.EmployeeId`, `user.employee`): approver labels, the user page's person link and sync, the home greeting | `EmployeePersonDirectory` |
| `ILinkSubtitleProvider` (DI) | Second line of Link field options | `EmployeeLinkSubtitles` (position title) |
| `DemoUsers.Register(...)`, `DemoUsers.RegisterRetiredIds(...)` | Demo accounts next to the administrator | `ErpDemoUsers.Register()` |
| `DocTypePresentation.RegisterIcons/RegisterSearchPriorities` | Sidebar/search icons and global search rank of DocTypes | ERP master data and transactions |
| `services.AddDeskSection(...)`, `services.AddDeskPageAccess(...)` | Breadcrumb of a URL section of custom pages and who may see their menu items | `/hr/...` pages |
| `services.AddHomePanel/AddHomeQuickAction`, `AddDeskMenuItem`, `AddFormPanel` | Home page, sidebar and form contributions | `ErpRegistration.AddErpHome()` |
| `services.AddDocHook/AddFormAction/AddReport/AddScheduledJob/AddApiMethod` | Business logic | `ErpRegistration.AddErpHooks()` |
| `IPostgresMigrationSource` (DI) | The application's own SQL migrations | `EmbeddedPostgresMigrationSource` of `Apps.Erp` |

`ErpRegistration.AddErpFoundation()` shows the platform registrations of the ERP in one place; `AddErpHooks()` calls it.

## Upgrading an existing ERP database

Nothing changes for an ERP deployment: the ERP registers the same navigation, roles and demo accounts, with the same
IDs, that the framework used to seed itself, and its Administration module stays in the IT application. A database
created by `Framework.Server` alone has only the framework rows; starting the ERP against it later adds the ERP rows.

Application hosts that used their own copy of `Program.cs`, `App.razor` and `Routes.razor` can keep them, or replace
them with `FrogFrameHost` as above.
