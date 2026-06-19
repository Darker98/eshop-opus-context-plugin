using System.Net.Http;
using MaxioAdvancedBilling;
using MaxioAdvancedBilling.Core.ErrorResponse;
using MaxioAdvancedBilling.Core.Exceptions;
using MaxioAdvancedBilling.Errors;
using MaxioAdvancedBilling.Models;
using MaxioAdvancedBilling.Models.Enums;

namespace eShop.Subscriptions.API.Services;

public sealed class MaxioBillingService(
    MaxioAdvancedBillingClient client,
    IOptions<MaxioOptions> options,
    ILogger<MaxioBillingService> logger) : IMaxioBillingService
{
    private readonly MaxioOptions _options = options.Value;
    private readonly SemaphoreSlim _meteredGate = new(1, 1);
    private volatile bool _meteredValidated;

    public async Task<IReadOnlyList<PlanDto>> GetPlansAsync(CancellationToken ct = default)
    {
        var products = await CallAsync<IReadOnlyList<ProductResponse>, ListProductsForProductFamilyError>(
            () => client.ProductFamilies.ListProductsForProductFamily(
                _options.ProductFamilyId.ToString(),
                dateField: null,
                filter: null,
                startDate: null,
                endDate: null,
                startDatetime: null,
                endDatetime: null,
                includeArchived: false,
                include: null,
                page: 1,
                perPage: 200,
                ct),
            nameof(GetPlansAsync));

        return products
            .Select(r => r.Product)
            .Where(p => p is { Id: not null, ArchivedAt: null })
            .Select(MapPlan)
            .ToList();
    }

    public async Task<long> EnsureCustomerAsync(string reference, string email, string firstName, string lastName, CancellationToken ct = default)
    {
        try
        {
            var existing = await CallAsync<CustomerResponse, RawError>(
                () => client.Customers.ReadCustomerByReference(reference, ct),
                nameof(EnsureCustomerAsync));
            logger.LogInformation("Found existing Maxio customer {CustomerId} for reference {Reference}", existing.Customer.Id, reference);
            return (long)existing.Customer.Id!.Value;
        }
        catch (MaxioBillingException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            // No customer for this eShop user yet — create one linked by reference (idempotent on retry).
            var created = await CallAsync<CustomerResponse, CreateCustomerError>(
                () => client.Customers.CreateCustomer(new CreateCustomerRequest
                {
                    Customer = new CreateCustomer
                    {
                        FirstName = string.IsNullOrWhiteSpace(firstName) ? "eShop" : firstName,
                        LastName = string.IsNullOrWhiteSpace(lastName) ? "Customer" : lastName,
                        Email = string.IsNullOrWhiteSpace(email) ? $"{reference}@eshop.local" : email,
                        Reference = reference,
                    },
                }, ct),
                nameof(EnsureCustomerAsync));
            logger.LogInformation("Created Maxio customer {CustomerId} for reference {Reference}", created.Customer.Id, reference);
            return (long)created.Customer.Id!.Value;
        }
    }

    public async Task<SubscriptionDto> SubscribeAsync(long customerId, string productHandle, CancellationToken ct = default)
    {
        var response = await CallAsync<SubscriptionResponse, CreateSubscriptionError>(
            () => client.Subscriptions.CreateSubscription(new CreateSubscriptionRequest
            {
                Subscription = new CreateSubscription
                {
                    CustomerId = customerId,
                    ProductHandle = productHandle,
                    // The seeded plans don't require a card, but a recurring balance still needs a collection
                    // method. Remittance (invoice) lets the cardless demo path activate without a payment profile.
                    PaymentCollectionMethod = CollectionMethod.Remittance,
                },
            }, ct),
            nameof(SubscribeAsync));

        return MapSubscription(response.Subscription!);
    }

    public async Task<SubscriptionDto> GetSubscriptionAsync(long subscriptionId, CancellationToken ct = default)
    {
        var response = await CallAsync<SubscriptionResponse, RawError>(
            () => client.Subscriptions.ReadSubscription(subscriptionId, include: null, ct),
            nameof(GetSubscriptionAsync));

        return MapSubscription(response.Subscription!);
    }

    public async Task EnsureMeteredComponentAsync(CancellationToken ct = default)
    {
        if (_meteredValidated)
        {
            return;
        }

        await _meteredGate.WaitAsync(ct);
        try
        {
            if (_meteredValidated)
            {
                return;
            }

            var response = await CallAsync<ComponentResponse, RawError>(
                () => client.Components.ReadComponent(_options.ProductFamilyId, $"handle:{_options.MeteredComponentHandle}", ct),
                nameof(EnsureMeteredComponentAsync));

            var component = response.Component;
            if (component is null)
            {
                throw new MaxioBillingException(StatusCodes.Status500InternalServerError,
                    $"Configured metered component '{_options.MeteredComponentHandle}' was not found on family '{_options.ProductFamilyHandle}'.");
            }
            if (component.Kind?.Value != ComponentKind.MeteredComponent.Value)
            {
                throw new MaxioBillingException(StatusCodes.Status500InternalServerError,
                    $"Component '{_options.MeteredComponentHandle}' is of kind '{component.Kind?.Value}', expected 'metered_component'. Recreate it as Metered (it cannot be converted in place).");
            }

            logger.LogInformation("Validated metered component '{Handle}' (id {Id}) on family {FamilyId}",
                _options.MeteredComponentHandle, component.Id, _options.ProductFamilyId);
            _meteredValidated = true;
        }
        finally
        {
            _meteredGate.Release();
        }
    }

    // NOTE: CreateUsage/ListUsages are correct usage of the SDK's typed API, but are non-functional in
    // AsadAli.AdvancedBilling.Sdk 1.0.0 due to a path-parameter serialization defect in the AnyOf types
    // (SubscriptionIdOrReference / ComponentIdModel). See SDK-GAP-UC2.md at the repo root. No raw-HTTP
    // workaround is used, per the integration's hard rules.
    public async Task RecordUsageAsync(long subscriptionId, decimal quantity, string? memo, CancellationToken ct = default)
    {
        // Refuse to send usage unless the component is confirmed metered (no usage on misconfiguration).
        await EnsureMeteredComponentAsync(ct);

        await CallAsync<UsageResponse, CreateUsageError>(
            () => client.SubscriptionComponents.CreateUsage(
                (double)subscriptionId,
                (double)_options.MeteredComponentId,
                new CreateUsageRequest
                {
                    Usage = new CreateUsage { Quantity = quantity, Memo = memo },
                },
                ct),
            nameof(RecordUsageAsync));
    }

    public async Task<UsageTotalDto> GetUsageTotalAsync(long subscriptionId, CancellationToken ct = default)
    {
        await EnsureMeteredComponentAsync(ct);

        // Period-to-date: bound the query to the current billing period start.
        var subscription = await CallAsync<SubscriptionResponse, RawError>(
            () => client.Subscriptions.ReadSubscription(subscriptionId, include: null, ct),
            nameof(GetUsageTotalAsync));
        var periodStart = subscription.Subscription?.CurrentPeriodStartedAt;

        var usages = await CallAsync<IReadOnlyList<UsageResponse>, RawError>(
            () => client.SubscriptionComponents.ListUsages(
                (double)subscriptionId,
                (double)_options.MeteredComponentId,
                sinceId: null,
                maxId: null,
                sinceDate: periodStart,
                untilDate: null,
                page: 1,
                perPage: 200,
                ct),
            nameof(GetUsageTotalAsync));

        decimal total = 0;
        foreach (var u in usages)
        {
            if (u.Usage.Quantity is { } q && q.TryGetDouble(out var d))
            {
                total += (decimal)d;
            }
            else if (u.Usage.Quantity is { } qs && qs.TryGetString(out var s) && decimal.TryParse(s, out var parsed))
            {
                total += parsed;
            }
        }

        // Negative corrections never push the billable balance below zero.
        if (total < 0)
        {
            total = 0;
        }

        return new UsageTotalDto(subscriptionId, _options.MeteredComponentHandle, total,
            "This usage will appear on the next renewal invoice.");
    }

    public async Task<ProrationPreviewDto> PreviewPlanChangeAsync(long subscriptionId, string targetProductHandle, CancellationToken ct = default)
    {
        var response = await CallAsync<SubscriptionMigrationPreviewResponse, PreviewSubscriptionProductMigrationError>(
            () => client.SubscriptionProducts.PreviewSubscriptionProductMigration(
                subscriptionId,
                new SubscriptionMigrationPreviewRequest
                {
                    Migration = new SubscriptionMigrationPreviewOptions { ProductHandle = targetProductHandle },
                },
                ct),
            nameof(PreviewPlanChangeAsync));

        var m = response.Migration;
        return new ProrationPreviewDto(
            TargetProductHandle: targetProductHandle,
            ProratedAdjustment: (m.ProratedAdjustmentInCents ?? 0) / 100m,
            Charge: (m.ChargeInCents ?? 0) / 100m,
            PaymentDue: (m.PaymentDueInCents ?? 0) / 100m,
            CreditApplied: (m.CreditAppliedInCents ?? 0) / 100m,
            ChargeInCents: m.ChargeInCents ?? 0);
    }

    public async Task<SubscriptionDto> ChangePlanAsync(long subscriptionId, string targetProductHandle, bool prorateNow, CancellationToken ct = default)
    {
        if (prorateNow)
        {
            // Immediate migration with proration (default migration behaviour).
            var migrated = await CallAsync<SubscriptionResponse, MigrateSubscriptionProductError>(
                () => client.SubscriptionProducts.MigrateSubscriptionProduct(
                    subscriptionId,
                    new SubscriptionProductMigrationRequest
                    {
                        Migration = new SubscriptionProductMigration { ProductHandle = targetProductHandle },
                    },
                    ct),
                nameof(ChangePlanAsync));
            return MapSubscription(migrated.Subscription!);
        }

        // Scheduled at next renewal, without proration.
        var updated = await CallAsync<SubscriptionResponse, UpdateSubscriptionError>(
            () => client.Subscriptions.UpdateSubscription(
                subscriptionId,
                new UpdateSubscriptionRequest
                {
                    Subscription = new UpdateSubscription
                    {
                        ProductHandle = targetProductHandle,
                        ProductChangeDelayed = true,
                    },
                },
                ct),
            nameof(ChangePlanAsync));
        return MapSubscription(updated.Subscription!);
    }

    public async Task<SubscriptionDto> PauseAsync(long subscriptionId, CancellationToken ct = default)
    {
        var response = await CallAsync<SubscriptionResponse, PauseSubscriptionError>(
            () => client.SubscriptionStatus.PauseSubscription(subscriptionId, body: null, ct),
            nameof(PauseAsync));
        return MapSubscription(response.Subscription!);
    }

    public async Task<SubscriptionDto> ResumeAsync(long subscriptionId, CancellationToken ct = default)
    {
        var response = await CallAsync<SubscriptionResponse, ResumeSubscriptionError>(
            () => client.SubscriptionStatus.ResumeSubscription(subscriptionId, calendarBillingResumptionCharge: null, ct),
            nameof(ResumeAsync));
        return MapSubscription(response.Subscription!);
    }

    public async Task<SubscriptionDto> CancelAsync(long subscriptionId, bool atEndOfPeriod, string? reason, CancellationToken ct = default)
    {
        var response = await CallAsync<SubscriptionResponse, CancelSubscriptionApiError>(
            () => client.SubscriptionStatus.CancelSubscription(
                subscriptionId,
                new CancellationRequest
                {
                    Subscription = new CancellationOptions
                    {
                        CancelAtEndOfPeriod = atEndOfPeriod,
                        CancellationMessage = reason,
                    },
                },
                ct),
            nameof(CancelAsync));
        return MapSubscription(response.Subscription!);
    }

    public async Task<SubscriptionDto> ReactivateAsync(long subscriptionId, CancellationToken ct = default)
    {
        var response = await CallAsync<SubscriptionResponse, ReactivateSubscriptionError>(
            () => client.SubscriptionStatus.ReactivateSubscription(subscriptionId, body: null, ct),
            nameof(ReactivateAsync));
        return MapSubscription(response.Subscription!);
    }

    private static SubscriptionDto MapSubscription(Subscription s) => new(
        SubscriptionId: (long)(s.Id ?? 0),
        CustomerId: (long)(s.Customer?.Id ?? 0),
        ProductHandle: s.Product?.Handle ?? string.Empty,
        ProductName: s.Product?.Name,
        State: s.State?.Value ?? "unknown",
        TotalRevenueInDollars: s.TotalRevenueInCents is { } cents ? cents / 100m : null,
        CurrentPeriodEndsAt: s.CurrentPeriodEndsAt,
        NextAssessmentAt: s.NextAssessmentAt);

    private static PlanDto MapPlan(Product p) => new(
        Id: (long)p.Id!.Value,
        Handle: p.Handle ?? string.Empty,
        Name: p.Name ?? string.Empty,
        Description: p.Description,
        Price: (p.PriceInCents ?? 0) / 100m,
        Interval: $"{(p.Interval is { } i ? (int)i : 1)} {(p.IntervalUnit?.Value ?? "month")}",
        // Only require_credit_card blocks subscribing without a payment method; request_credit_card is a
        // softer signup-page hint and is left out deliberately (matches the seeded "payment method off" plans).
        RequiresPaymentMethod: p.RequireCreditCard ?? false);

    /// <summary>
    /// Executes a typed SDK call and normalizes any provider error (typed or raw) or transport failure
    /// into a <see cref="MaxioBillingException"/> carrying an HTTP-style status code.
    /// </summary>
    private async Task<TResult> CallAsync<TResult, TError>(Func<Task<TResult>> call, string operation)
    {
        try
        {
            return await call();
        }
        catch (SdkException<TError> ex)
        {
            throw Normalize(ex.Error, operation, ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            logger.LogError(ex, "Maxio provider unreachable during {Operation}", operation);
            throw new MaxioBillingException(StatusCodes.Status502BadGateway,
                $"Billing provider was unreachable during {operation}.", ex);
        }
    }

    private MaxioBillingException Normalize(object? error, string operation, Exception inner)
    {
        int status;
        string body;

        switch (error)
        {
            case RawError raw:
                status = (int)raw.StatusCode;
                body = SafeRead(raw);
                break;
            case ApiError api when api.TryGetRawError(out var raw):
                status = (int)raw.StatusCode;
                body = SafeRead(raw);
                break;
            default:
                // Typed error the SDK parsed into a structured shape (e.g. a 404/422 body) without a raw
                // payload. Treat as a client-side validation problem.
                status = StatusCodes.Status422UnprocessableEntity;
                body = error?.ToString() ?? "Billing provider rejected the request.";
                break;
        }

        logger.LogWarning("Maxio {Operation} failed with status {Status}: {Body}", operation, status, body);
        return new MaxioBillingException(status, $"Billing provider rejected {operation} (HTTP {status}).", inner);
    }

    private static string SafeRead(RawError raw)
    {
        try { return raw.ReadAsString(); }
        catch { return "<unreadable error body>"; }
    }
}
