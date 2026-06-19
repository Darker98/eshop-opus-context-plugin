using System.Security.Claims;

namespace eShop.Subscriptions.API;

/// <summary>
/// Resolves the eShop user identity from the JWT, mirroring Ordering's <c>IdentityService</c>
/// (<c>sub</c> claim). The <c>sub</c> value is the stable reference used against the billing provider.
/// </summary>
public static class ClaimsPrincipalExtensions
{
    public static string GetUserId(this ClaimsPrincipal principal)
        => principal.FindFirstValue("sub") ?? string.Empty;

    public static string GetEmail(this ClaimsPrincipal principal)
        => principal.FindFirstValue("email") ?? principal.FindFirstValue(ClaimTypes.Email) ?? string.Empty;

    public static string GetFirstName(this ClaimsPrincipal principal)
        => principal.FindFirstValue("given_name")
           ?? principal.FindFirstValue("name")
           ?? principal.Identity?.Name
           ?? string.Empty;

    public static string GetLastName(this ClaimsPrincipal principal)
        => principal.FindFirstValue("family_name") ?? string.Empty;

    /// <summary>
    /// Placeholder admin check (plan §9): real role wiring is out of scope. Admin-only behaviour is
    /// granted only to principals carrying an explicit <c>admin</c> role/claim, so non-admins are rejected.
    /// </summary>
    public static bool IsAdmin(this ClaimsPrincipal principal)
        => principal.IsInRole("admin")
           || string.Equals(principal.FindFirstValue("role"), "admin", StringComparison.OrdinalIgnoreCase);
}
