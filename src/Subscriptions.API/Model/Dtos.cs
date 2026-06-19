namespace eShop.Subscriptions.API.Model;

/// <summary>A subscribable plan, normalized from the billing provider's product.</summary>
public record PlanDto(
    long Id,
    string Handle,
    string Name,
    string? Description,
    decimal Price,
    string Interval,
    bool RequiresPaymentMethod);

/// <summary>Normalized subscription state returned to the storefront.</summary>
public record SubscriptionDto(
    long SubscriptionId,
    long CustomerId,
    string ProductHandle,
    string? ProductName,
    string State,
    decimal? TotalRevenueInDollars,
    DateTimeOffset? CurrentPeriodEndsAt,
    DateTimeOffset? NextAssessmentAt);

/// <summary>Request to subscribe the current user to a plan.</summary>
public record SubscribeRequest(string ProductHandle);

/// <summary>Preview of the cost of moving a subscription to another plan now (UC3).</summary>
public record ProrationPreviewDto(
    string TargetProductHandle,
    decimal ProratedAdjustment,
    decimal Charge,
    decimal PaymentDue,
    decimal CreditApplied,
    long ChargeInCents);

/// <summary>Request to preview a plan change.</summary>
public record PlanChangePreviewRequest(string TargetProductHandle);

/// <summary>
/// Request to commit a plan change. When <paramref name="ProrateNow"/> is true the change applies
/// immediately with proration; otherwise it is scheduled at next renewal without proration.
/// <paramref name="ExpectedChargeInCents"/> (optional) is the amount the customer previously previewed —
/// if it no longer matches, the commit is rejected as a stale preview (AC-07b).
/// </summary>
public record PlanChangeRequest(string TargetProductHandle, bool ProrateNow, long? ExpectedChargeInCents);

/// <summary>Request to apply a lifecycle transition (UC4).</summary>
public record LifecycleRequest(string Action, bool CancelAtEndOfPeriod, string? Reason);

/// <summary>Result of a lifecycle/plan-change transition returned to the caller.</summary>
public record TransitionResultDto(
    long SubscriptionId,
    string OldState,
    string NewState,
    string ProductHandle,
    DateTimeOffset? EffectiveAt);

/// <summary>Request to record metered usage against a subscription.</summary>
public record RecordUsageRequest(decimal Quantity, string? Memo);

/// <summary>Period-to-date usage total for a metered component on a subscription.</summary>
public record UsageTotalDto(
    long SubscriptionId,
    string ComponentHandle,
    decimal Quantity,
    string Note);
