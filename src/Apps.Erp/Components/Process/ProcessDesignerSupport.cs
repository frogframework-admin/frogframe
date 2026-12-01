using System.Text;
using Apps.Erp.Hooks;
using Framework.Documents;
using Framework.Metadata;
using Framework.Reports;
using Framework.Security;
using Framework.Web;
using Microsoft.JSInterop;

namespace Apps.Erp.Components.Process;

/// <summary>Who may change a process model's diagram, and where the designer lives.</summary>
public static class ProcessDesignerRules
{
    public const string DocType = "ProcessModel";

    public static string DesignerUrl(string name) => $"/process-models/{Uri.EscapeDataString(name)}/designer";

    /// <summary>
    /// The diagram can be changed while the model is a Draft (anyone with write access), or In Review by a process
    /// owner. Published and retired models are locked.
    /// </summary>
    public static bool CanEdit(UserContext user, Document doc, IPermissionService perms, CompiledDocType meta)
    {
        if (doc.DocStatus != DocStatus.Draft || !perms.Can(user, meta, DocActions.Write)) return false;
        return doc.WorkflowState switch
        {
            null or ProcessModelHook.StateDraft => true,
            ProcessModelHook.StateInReview => ProcessModelHook.IsOwner(user),
            _ => false,
        };
    }

    /// <summary>Export file name: "P2P-01_Procure-to-pay_rev2.bpmn" (or .svg, .png).</summary>
    public static string FileName(Document doc, string extension)
    {
        var title = doc.Data.GetValueOrDefault("process_name") as string ?? "";
        var safe = new string(title.Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        while (safe.Contains("--", StringComparison.Ordinal)) safe = safe.Replace("--", "-", StringComparison.Ordinal);
        var rev = doc.Data.GetValueOrDefault("revision") is { } r ? Convert.ToInt64(r, System.Globalization.CultureInfo.InvariantCulture) : 1;
        return $"{ProcessGraph.XmlId(doc.Name).TrimStart('_')}{(safe.Length > 0 ? "_" + safe : "")}_rev{rev}.{extension}";
    }
}

/// <summary>Process model downloads: BPMN 2.0 XML and SVG through the one-time report download link, PNG drawn in the browser.</summary>
public sealed class ProcessModelExport(ReportDownloads downloads, IJSRuntime js, ProcessConventionsService conventions)
{
    public async Task DownloadAsync(UserContext user, Document doc, ProcessDef model)
    {
        var name = doc.Data.GetValueOrDefault("process_name") as string ?? doc.Name;
        var dictionary = (await conventions.LoadAsync(user.TenantId)).Dictionary;
        var xml = ProcessGraph.ToBpmnXml(model, doc.Name, name, dictionary);
        await SendAsync(user, Encoding.UTF8.GetBytes(xml), ProcessDesignerRules.FileName(doc, "bpmn"), "application/xml", model.Nodes.Count);
    }

    public Task DownloadSvgAsync(UserContext user, Document doc, ProcessDef model) =>
        SendAsync(user, Encoding.UTF8.GetBytes(Svg(doc, model)), ProcessDesignerRules.FileName(doc, "svg"), "image/svg+xml", model.Nodes.Count);

    public async Task DownloadPngAsync(Document doc, ProcessDef model) =>
        await js.InvokeVoidAsync("frogframe.downloadSvgAsPng", Svg(doc, model), ProcessDesignerRules.FileName(doc, "png"), 2);

    /// <summary>The picture with a title band: name, then code · revision · state.</summary>
    public static string Svg(Document doc, ProcessDef model)
    {
        var name = doc.Data.GetValueOrDefault("process_name") as string ?? doc.Name;
        var rev = doc.Data.GetValueOrDefault("revision") is { } r ? Convert.ToInt64(r, System.Globalization.CultureInfo.InvariantCulture) : 1;
        return ProcessGraph.ToSvg(model, name, $"{doc.Name} · revision {rev} · {doc.WorkflowState ?? "Draft"}");
    }

    private async Task SendAsync(UserContext user, byte[] content, string fileName, string contentType, int rows)
    {
        var output = new ReportOutput(content, fileName, contentType, rows);
        var token = downloads.Put(user.TenantId, user.Id, output);
        await js.InvokeVoidAsync("frogframe.downloadUrl", $"/report-downloads/{token}", output.FileName);
    }
}
