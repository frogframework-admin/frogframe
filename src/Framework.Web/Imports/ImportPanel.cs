using Microsoft.Extensions.DependencyInjection;

namespace Framework.Web.Imports;

/// <summary>
/// Component shown on the import page of one DocType, above the generic import: for files with a layout of their own.
/// Register with <see cref="ImportPanelServiceCollectionExtensions.AddImportPanel{TComponent}"/>. No parameters; shown only to users who may import.
/// </summary>
public sealed record ImportPanel(string DocType, Type Component);

public static class ImportPanelServiceCollectionExtensions
{
    public static IServiceCollection AddImportPanel<TComponent>(this IServiceCollection services, string docType)
        where TComponent : Microsoft.AspNetCore.Components.IComponent
    {
        services.AddSingleton(new ImportPanel(docType, typeof(TComponent)));
        return services;
    }
}
