using Framework.Documents;
using Framework.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;

namespace Framework.Web.Identity;

/// <summary>
/// Changing one's own password: the same rules for the browser page (/account/password) and the API
/// (POST /api/auth/change-password). Clears the "must change password" flag and, through the security stamp, ends the
/// other sessions. A wrong current password counts towards the account lockout, so a stolen session cannot guess it.
/// </summary>
public static class PasswordChange
{
    /// <summary>Changes the password. Returns the problems found; an empty list means it was changed.</summary>
    public static async Task<IReadOnlyList<FieldError>> ChangeAsync(UserManager<UserAccount> users, IConfiguration config, UserAccount user, string? current, string? next)
    {
        if (string.IsNullOrEmpty(current)) return [new FieldError("currentPassword", "Enter your current password.")];
        if (string.IsNullOrEmpty(next)) return [new FieldError("newPassword", "Enter a new password.")];
        if (next == current) return [new FieldError("newPassword", "New password must be different from your current password.")];
        if (config["Security:DefaultUserPassword"] is { Length: > 0 } defaultPassword && next == defaultPassword)
            return [new FieldError("newPassword", "New password cannot be the default password.")];
        if (await users.IsLockedOutAsync(user)) return [new FieldError("currentPassword", "Too many failed attempts. Try again later.")];

        var result = await users.ChangePasswordAsync(user, current, next);
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code == "PasswordMismatch"))
            {
                await users.AccessFailedAsync(user);
                return [new FieldError("currentPassword", "Current password is incorrect.")];
            }
            return result.Errors.Select(e => new FieldError("newPassword", Describe(e))).ToList();
        }
        await users.ResetAccessFailedCountAsync(user);
        if (user.MustChangePassword)
        {
            user.MustChangePassword = false;
            await users.UpdateAsync(user);
        }
        return [];
    }

    private static string Describe(IdentityError e) => e.Code switch
    {
        "PasswordTooShort" => "Password is too short (minimum 10 characters).",
        "PasswordRequiresDigit" => "Password must contain a number.",
        "PasswordRequiresLower" => "Password must contain a lowercase letter.",
        "PasswordRequiresUpper" => "Password must contain an uppercase letter.",
        _ => e.Description,
    };
}
