using Framework.AppHost;
using Framework.Navigation;
using Framework.Security;

// FrogFrame without an application: only the framework's own navigation (Home, Inbox, Dashboard, Reports and the
// Administration module), roles (Administrator, System Manager, User, Manager) and the DocTypes in ./Metadata.
var builder = FrogFrameHost.CreateBuilder(args);
builder.AddFrogFrameHost();

// Example of the application extension points: a "Workspace" module for the sample Note DocType (Metadata/Note.doctype.json).
// A real application registers its navigation, roles, hooks and reports the same way (see Apps.Erp/ErpRegistration.cs).
NavigationMenuDefaults.Register(new NavigationDefaultsContribution
{
    Key = "workspace",
    Modules = (tenantId, now) =>
    [
        new()
        {
            Id = $"mod_{tenantId}_workspace", TenantId = tenantId, ApplicationId = NavigationMenuDefaults.AdministrationApplicationId(tenantId),
            Code = "WORKSPACE", Name = "Workspace", Description = "Notes and documents of the team", Icon = "notebook-pen",
            SortOrder = 10, AllowedRoles = [], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now,
        },
    ],
    Groups = (tenantId, now) =>
    [
        new() { Id = $"grp_{tenantId}_workspace_notes", TenantId = tenantId, ModuleId = $"mod_{tenantId}_workspace", Name = "Notes", Icon = "notebook-pen", SortOrder = 10, IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
    ],
    Items = (tenantId, now) =>
    [
        new() { Id = $"menu_{tenantId}_note", TenantId = tenantId, Title = "Note", Href = "app/Note", Icon = "notebook-pen", GroupId = $"grp_{tenantId}_workspace_notes", GroupName = "Notes", SortOrder = 10, AllowedRoles = [], IsSystem = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
    ],
});

var app = builder.Build();
return await app.RunFrogFrameAsync(args);

public partial class Program;
