using Framework.Addons;
using Framework.Metadata;
using Framework.Scripting;
using Framework.Security;
using Framework.Web.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Framework.Web.Addons;

/// <summary>Checks scripts of a package with the same compiler and sandbox rules as the script editor.</summary>
public sealed class AddonScriptRuntime(ServerScriptExecutionService scripts) : IAddonScriptRuntime
{
    public IReadOnlyList<string> Validate(string code) => ScriptCompiler.Validate(code);
    public void Invalidate(string tenantId, string scriptId) => scripts.Invalidate(tenantId, scriptId);
}

/// <summary>
/// Loads the add-ons before the application serves requests. If that fails the application does not start: without this
/// information DocTypes of an add-on would be open for every tenant.
/// </summary>
public sealed class AddonStartup(AddonDirectory directory, MetadataRegistry registry, ILogger<AddonStartup> log) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) =>
        directory.StartAsync(registry, ex => log.LogError(ex, "Reloading the add-ons after a change on another node failed"), cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public static class AddonServiceCollectionExtensions
{
    public static IServiceCollection AddFrogFrameworkAddons(this IServiceCollection services)
    {
        services.TryAddSingleton<IAddonStore, InMemoryAddonStore>();
        services.TryAddSingleton<AddonDirectory>();
        services.TryAddSingleton<IDocTypeAvailability>(sp => sp.GetRequiredService<AddonDirectory>());
        services.TryAddSingleton<IAddonInstallPolicy>(sp => sp.GetRequiredService<MetadataEditPolicy>());
        services.TryAddSingleton<IAddonScriptRuntime, AddonScriptRuntime>();
        services.TryAddSingleton<AddonService>();
        services.TryAddSingleton<AddonExporter>();
        services.AddHostedService<AddonStartup>();
        return services;
    }
}
