using System.IO.Compression;
using System.Text;

namespace Framework.Web.BrowserExtension;

/// <summary>
/// The Chrome/Edge extension that attaches the PDF in WhatsApp Web (docs/guides/whatsapp.md). It is packed for the address of
/// this server, so that no other website can talk to it.
/// </summary>
public static class ExtensionPackage
{
    /// <summary>Version in manifest.json; the form offers a new download when the installed one is older.</summary>
    public const string Version = "1.0.0";
    public const string FileName = "frogframe-whatsapp.zip";
    private const string Prefix = "FrogFrame.WhatsAppExtension.";
    private static readonly string[] Files = ["manifest.json", "background.js", "frogframe.js", "whatsapp.js", "BACA-DULU.txt"];

    /// <param name="origin">Scheme, host and port of FrogFrame as the browser sees it: "https://erp.example.com".</param>
    public static byte[] Build(string origin)
    {
        origin = NormalizeOrigin(origin);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var name in Files)
            {
                using var source = typeof(ExtensionPackage).Assembly.GetManifestResourceStream(Prefix + name) ?? throw new InvalidOperationException($"Resource {name} is missing");
                using var reader = new StreamReader(source, Encoding.UTF8);
                var text = reader.ReadToEnd().Replace("__ORIGIN__", origin).Replace("__VERSION__", Version);
                using var entry = zip.CreateEntry("frogframe-whatsapp/" + name).Open();
                entry.Write(new UTF8Encoding(false).GetBytes(text));
            }
        return buffer.ToArray();
    }

    private static string NormalizeOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https")
            || uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
            || uri.UserInfo.Length != 0
            || uri.AbsolutePath != "/"
            || uri.Query.Length != 0
            || uri.Fragment.Length != 0)
            throw new ArgumentException("A plain HTTP or HTTPS origin is required.", nameof(origin));

        return uri.GetLeftPart(UriPartial.Authority);
    }
}
