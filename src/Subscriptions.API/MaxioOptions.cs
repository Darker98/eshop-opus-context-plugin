namespace eShop.Subscriptions.API;

/// <summary>
/// Typed configuration for the Maxio Advanced Billing integration. Bound from the
/// <c>Maxio</c> configuration section (user-secrets locally / AppHost parameters at runtime).
/// Only <see cref="ApiKey"/> is sensitive; the handles and ids are sandbox metadata.
/// </summary>
public class MaxioOptions
{
    /// <summary>Maxio Chargify API key (the Basic-auth username; password is the literal "x").</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Maxio site subdomain, e.g. <c>apimatic-hackathon</c>.</summary>
    public string Subdomain { get; set; } = string.Empty;

    /// <summary>Hosting environment for the site: <c>US</c> (default) or <c>EU</c>.</summary>
    public string Environment { get; set; } = "US";

    public string ProductFamilyHandle { get; set; } = string.Empty;
    public long ProductFamilyId { get; set; }

    public string DefaultProductHandle { get; set; } = string.Empty;
    public long DefaultProductId { get; set; }

    public string AlternateProductHandle { get; set; } = string.Empty;
    public long AlternateProductId { get; set; }

    public string MeteredComponentHandle { get; set; } = string.Empty;
    public long MeteredComponentId { get; set; }
}
