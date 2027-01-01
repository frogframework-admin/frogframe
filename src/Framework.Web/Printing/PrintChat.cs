using System.Text;
using System.Text.RegularExpressions;
using Framework.Documents;
using Framework.Metadata;
using Framework.Security;

namespace Framework.Web.Printing;

/// <summary>Phone number of the receiver, digits with country code, and where it comes from ("Primary contact › Mobile").</summary>
public sealed record ChatPhone(string Number, string Source);

/// <summary>Message ready to send with the PDF. <see cref="Phones"/> is empty when no usable number is stored.</summary>
public sealed record ChatDraft(string Party, IReadOnlyList<ChatPhone> Phones, string Text, string? Language, bool IsDraftDocument);

public static partial class ChatNumbers
{
    /// <summary>Configuration key: country code for numbers written the local way (0812…). Default 62.</summary>
    public const string CountryCodeKey = "Chat:CountryCode";
    public const string DefaultCountryCode = "62";

    /// <summary>
    /// "0812-3456-7890", "+62 (0)812 3456 7890", "0062812…" and "812…" → "6281234567890". Of several numbers in one field the
    /// first is used. Null when it cannot be a phone number.
    /// </summary>
    public static string? Normalize(string? typed, string countryCode = DefaultCountryCode)
    {
        if (string.IsNullOrWhiteSpace(typed)) return null;
        var first = Separators().Split(typed.Trim())[0];
        var international = first.TrimStart('(', ' ').StartsWith('+');
        var digits = NotDigits().Replace(first, "");
        if (!international && digits.StartsWith("00", StringComparison.Ordinal)) { digits = digits[2..]; international = true; }
        if (!international && digits.StartsWith('0')) digits = countryCode + digits.TrimStart('0');
        else if (!international && !digits.StartsWith(countryCode, StringComparison.Ordinal) && countryCode == DefaultCountryCode && digits.StartsWith('8')) digits = countryCode + digits;
        if (digits.StartsWith(countryCode + "0", StringComparison.Ordinal)) digits = countryCode + digits[countryCode.Length..].TrimStart('0');
        return digits.Length is >= 8 and <= 15 ? digits : null;
    }

    [GeneratedRegex(@"[/,;|\n]|\bext\b|\batau\b|\bor\b", RegexOptions.IgnoreCase)] private static partial Regex Separators();
    [GeneratedRegex("[^0-9]")] private static partial Regex NotDigits();
}

public sealed partial class PrintService
{
    [GeneratedRegex(@"\{([^{}]+)\}")] private static partial Regex Placeholders();

    /// <summary>Message and phone numbers for the button "WhatsApp" of the form; everything is read with the permissions of the user.</summary>
    public async Task<ChatDraft> BuildChatAsync(UserContext user, string docType, string name, string? language, CancellationToken ct = default)
    {
        var doc = await docs.GetAsync(user, docType, name, ct);
        var meta = metadata.Current.Get(docType);
        var pf = meta.Def.PrintFormat;
        if (pf?.ChatMessage is not { Length: > 0 } template) throw new InvalidOperationException($"{docType} has no chat message");
        var lang = await LanguageAsync(user, doc, meta, pf, language, ct);
        var english = lang == Framework.Localization.Languages.English;

        async Task<Document?> ReadAsync(string? type, string? key)
        {
            if (type is null || string.IsNullOrEmpty(key) || !metadata.Current.TryGet(type, out _)) return null;
            try { return await docs.GetAsync(user, type, key, ct); }
            catch (Exception ex) when (ex is DocumentNotFoundException or PermissionDeniedException) { return null; }
        }
        async Task<string> TitleAsync(string? type, string key) =>
            type is not null && metadata.Current.TryGet(type, out var tm) && tm.Def.ListView.TitleField is { } title && !tm.Def.Document.AllowSubmit
            && (await ReadAsync(type, key))?.Data.GetValueOrDefault(title) as string is { Length: > 0 } text ? text : key;

        var partyName = "";
        var phones = new List<ChatPhone>();
        var countryCode = config?[ChatNumbers.CountryCodeKey] is { Length: > 0 } cc ? cc : ChatNumbers.DefaultCountryCode;
        foreach (var p in pf.Party)
        {
            if (!meta.ByName.TryGetValue(p.Field, out var pfield) || !permissions.CanReadField(user, meta, pfield) || doc.Data.GetValueOrDefault(p.Field) is not string { Length: > 0 } key) continue;
            var type = p.DocType ?? pfield.Def.LinkTo ?? (pfield.Def.LinkToField is { } tf ? doc.Data.GetValueOrDefault(tf) as string : null);
            partyName = await TitleAsync(type, key);
            foreach (var path in p.PhoneFields)
            {
                var parts = path.Split('.').ToList();
                var from = doc; var fromMeta = meta;
                if (parts[0] == "document") parts.RemoveAt(0);
                else
                {
                    if (await ReadAsync(type, key) is not { } party) continue;
                    (from, fromMeta) = (party, metadata.Current.Get(party.DocType));
                }
                var source = new List<string>();
                while (parts.Count > 1 && fromMeta.ByName.TryGetValue(parts[0], out var link) && permissions.CanReadField(user, fromMeta, link)
                       && await ReadAsync(link.Def.LinkTo, from.Data.GetValueOrDefault(parts[0]) as string) is { } next)
                {
                    source.Add(link.Label); parts.RemoveAt(0);
                    (from, fromMeta) = (next, metadata.Current.Get(next.DocType));
                }
                if (parts.Count != 1 || !fromMeta.ByName.TryGetValue(parts[0], out var field) || !permissions.CanReadField(user, fromMeta, field)) continue;
                if (ChatNumbers.Normalize(from.Data.GetValueOrDefault(field.Name) as string, countryCode) is { } number && phones.All(x => x.Number != number))
                    phones.Add(new(number, string.Join(" › ", [.. source, field.Label])));
            }
            break;
        }

        async Task<string> ValueAsync(string placeholder)
        {
            if (placeholder == "name") return doc.Name;
            if (placeholder == "title") return Translate(user.TenantId, lang, pf.Title ?? meta.Title);
            if (placeholder == "party") return partyName;
            if (!meta.ByName.TryGetValue(placeholder, out var f) || !permissions.CanReadField(user, meta, f)) return "";
            var v = doc.Data.GetValueOrDefault(placeholder);
            if (Framework.Expressions.Values.IsEmpty(v)) return "";
            if (f.Def.Type == "Link") return await TitleAsync(f.Def.LinkTo, (string)v!);
            return f.Def.Type == "Select" && v is string option ? Translate(user.TenantId, lang, option) : PlainValue(f, v, doc.Data, english, withCurrency: true);
        }

        var text = new StringBuilder();
        foreach (var line in Translate(user.TenantId, lang, template, $"{docType}.chatMessage").Replace("\r", "").Split('\n'))
        {
            var result = line; var empty = false;
            foreach (Match m in Placeholders().Matches(line))
            {
                var value = await ValueAsync(m.Groups[1].Value);
                empty |= value.Length == 0;
                result = result.Replace(m.Value, value);
            }
            if (!empty) text.Append(result).Append('\n');
        }
        return new(partyName, phones, text.ToString().Trim(), lang, meta.Def.Document.AllowSubmit && doc.DocStatus == DocStatus.Draft);
    }
}
