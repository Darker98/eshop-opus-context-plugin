namespace eShop.Subscriptions.API.Services;

/// <summary>
/// At startup, verifies the configured metered component resolves to a metered-kind component on the
/// product family (UC2 precondition). Failures are logged, not fatal — the per-call gate in
/// <see cref="MaxioBillingService"/> still blocks usage recording until validation passes.
/// </summary>
public sealed class MeteredComponentValidationHostedService(
    IMaxioBillingService billing,
    ILogger<MeteredComponentValidationHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await billing.EnsureMeteredComponentAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Metered component validation failed at startup; usage recording will be refused until it succeeds.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
