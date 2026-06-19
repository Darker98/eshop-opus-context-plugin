namespace eShop.Subscriptions.API.Services;

/// <summary>
/// The single integration point with Maxio Advanced Billing. Every call into the billing provider
/// goes through this service via the typed SDK client; nothing else in <c>Subscriptions.API</c> talks
/// to the provider directly. Results are normalized to domain DTOs and failures are surfaced as
/// <see cref="MaxioBillingException"/>.
/// </summary>
public interface IMaxioBillingService
{
    /// <summary>Lists the subscribable plans (products) in the configured product family.</summary>
    Task<IReadOnlyList<PlanDto>> GetPlansAsync(CancellationToken ct = default);

    /// <summary>
    /// Idempotently resolves the Maxio customer for an eShop user, identified by the stable
    /// <paramref name="reference"/> (the JWT <c>sub</c>). Returns the existing customer id if one already
    /// exists for the reference, otherwise creates one. Never creates a duplicate (UC1 / AC-03).
    /// </summary>
    Task<long> EnsureCustomerAsync(string reference, string email, string firstName, string lastName, CancellationToken ct = default);

    /// <summary>Enrolls a customer in the plan identified by <paramref name="productHandle"/>.</summary>
    Task<SubscriptionDto> SubscribeAsync(long customerId, string productHandle, CancellationToken ct = default);

    /// <summary>Reads back a single subscription's current state from the provider.</summary>
    Task<SubscriptionDto> GetSubscriptionAsync(long subscriptionId, CancellationToken ct = default);

    /// <summary>
    /// Verifies (and caches) that the configured metered component handle resolves to a component of
    /// <b>metered</b> kind on the configured product family. Throws <see cref="MaxioBillingException"/>
    /// with a clear configuration message otherwise (UC2 precondition). No usage is sent until this passes.
    /// </summary>
    Task EnsureMeteredComponentAsync(CancellationToken ct = default);

    /// <summary>Records a quantity of usage against the subscription's metered component (UC2).</summary>
    Task RecordUsageAsync(long subscriptionId, decimal quantity, string? memo, CancellationToken ct = default);

    /// <summary>Reads the period-to-date usage total for the subscription's metered component.</summary>
    Task<UsageTotalDto> GetUsageTotalAsync(long subscriptionId, CancellationToken ct = default);

    /// <summary>Previews the prorated cost of moving a subscription to another plan now (UC3).</summary>
    Task<ProrationPreviewDto> PreviewPlanChangeAsync(long subscriptionId, string targetProductHandle, CancellationToken ct = default);

    /// <summary>
    /// Commits a plan change. <paramref name="prorateNow"/> = immediate with proration; otherwise scheduled
    /// at next renewal without proration. Returns the resulting subscription state (UC3).
    /// </summary>
    Task<SubscriptionDto> ChangePlanAsync(long subscriptionId, string targetProductHandle, bool prorateNow, CancellationToken ct = default);

    /// <summary>Pauses (holds) a subscription (UC4).</summary>
    Task<SubscriptionDto> PauseAsync(long subscriptionId, CancellationToken ct = default);

    /// <summary>Resumes a paused subscription (UC4).</summary>
    Task<SubscriptionDto> ResumeAsync(long subscriptionId, CancellationToken ct = default);

    /// <summary>Cancels a subscription immediately or at the end of the current period (UC4).</summary>
    Task<SubscriptionDto> CancelAsync(long subscriptionId, bool atEndOfPeriod, string? reason, CancellationToken ct = default);

    /// <summary>Reactivates a canceled subscription (UC4).</summary>
    Task<SubscriptionDto> ReactivateAsync(long subscriptionId, CancellationToken ct = default);
}
