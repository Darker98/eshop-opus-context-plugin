namespace eShop.Subscriptions.API.Services;

/// <summary>
/// Normalized error raised by <see cref="MaxioBillingService"/> when the billing provider rejects a
/// request or is unreachable. Carries an HTTP-style status code so the API layer can map it to a
/// <c>Problem</c> / validation response without leaking provider-specific exception types.
/// </summary>
public sealed class MaxioBillingException(int statusCode, string message, Exception? inner = null)
    : Exception(message, inner)
{
    /// <summary>The provider's HTTP status code, or 502 when the provider was unreachable.</summary>
    public int StatusCode { get; } = statusCode;

    /// <summary>True when the failure is a client-side validation problem (4xx) rather than a provider outage.</summary>
    public bool IsValidationError => StatusCode is >= 400 and < 500;
}
