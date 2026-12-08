using Framework.Security;

namespace Framework.Documents;

/// <summary>A person record linked to user accounts, as shown in approval panels and the user page.</summary>
/// <param name="Id">Document name of the person record (the value of <c>user.employee</c> in expressions).</param>
/// <param name="DisplayName">Name to show, for example the full name.</param>
/// <param name="Detail">Optional second line, for example the position or organization unit.</param>
public sealed record PersonInfo(string Id, string DisplayName, string? Detail = null);

/// <summary>Values the user page fills in (and locks) when an account is linked to a person.</summary>
public sealed record PersonAccountDefaults(string FullName, string? UserName = null, string? Email = null, string? Department = null);

/// <summary>
/// Optional application service that knows the DocType of the people behind user accounts.
/// <see cref="UserAccount.EmployeeId"/> (the <c>employee</c> attribute of <see cref="UserContext"/>, <c>user.employee</c>
/// in expressions) holds a document name of <see cref="DocType"/>. The framework works without it: approvers named by
/// a person field are then shown by their id, and the user page has no person link.
/// The ERP registers one for its Employee DocType.
/// </summary>
public interface IPersonDirectory
{
    /// <summary>DocType of the person records, for example "Employee".</summary>
    string DocType { get; }

    /// <summary>Field of <see cref="DocType"/> that holds the linked user account id, kept in sync by the user page; null when there is none.</summary>
    string? UserIdField { get; }

    /// <summary>Looks up a person without permission checks (system use: approval panels, greetings). Null when not found.</summary>
    Task<PersonInfo?> FindAsync(string tenantId, string personId, CancellationToken ct = default);

    /// <summary>Account values taken from the person when an administrator links an account to it. Null when not found.</summary>
    Task<PersonAccountDefaults?> AccountDefaultsAsync(string tenantId, string personId, CancellationToken ct = default);
}

/// <summary>
/// Adds a second line to the options of a Link field search (<see cref="DocumentService.SearchLinkAsync"/>), for example
/// the position title under an employee's name. Register any number of them in DI; the first one that applies wins.
/// </summary>
public interface ILinkSubtitleProvider
{
    /// <summary>True when this provider adds subtitles for options of <paramref name="docType"/>.</summary>
    bool AppliesTo(string docType);

    /// <summary>Subtitles keyed by document name. <paramref name="items"/> are the rows returned by the search.</summary>
    Task<IReadOnlyDictionary<string, string?>> GetSubtitlesAsync(
        string tenantId, IReadOnlyList<Dictionary<string, object?>> items, CancellationToken ct = default);
}
