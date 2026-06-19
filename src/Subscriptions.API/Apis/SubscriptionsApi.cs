using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using eShop.Subscriptions.API.IntegrationEvents.Events;

namespace eShop.Subscriptions.API;

public static class SubscriptionsApi
{
    public static IEndpointRouteBuilder MapSubscriptionsApi(this IEndpointRouteBuilder app)
    {
        var vApi = app.NewVersionedApi("Subscriptions");
        var api = vApi.MapGroup("api/subscriptions").HasApiVersion(1, 0);

        // Anonymous: browse the catalog of available plans (UC1 step 1).
        api.MapGet("/plans", GetPlans)
            .AllowAnonymous()
            .WithName("ListPlans")
            .WithSummary("List subscription plans")
            .WithDescription("Get the recurring plans available to subscribe to.")
            .WithTags("Plans");

        // Authenticated: subscribe the current user to a plan (UC1 hero flow).
        api.MapPost("/", Subscribe)
            .RequireAuthorization()
            .WithName("Subscribe")
            .WithSummary("Subscribe to a plan")
            .WithDescription("Enroll the authenticated user in the selected recurring plan.")
            .WithTags("Subscriptions");

        // Authenticated: the current user's subscriptions (UC1 read-back, UC4 management surface).
        api.MapGet("/mine", GetMySubscriptions)
            .RequireAuthorization()
            .WithName("GetMySubscriptions")
            .WithSummary("List my subscriptions")
            .WithDescription("List the authenticated user's subscriptions with current state.")
            .WithTags("Subscriptions");

        // Authenticated: record metered usage (UC2). Owner or admin; idempotent on x-requestid.
        api.MapPost("/{id:long}/usage", RecordUsage)
            .RequireAuthorization()
            .WithName("RecordUsage")
            .WithSummary("Record metered usage")
            .WithDescription("Record a quantity of usage against the subscription's metered component.")
            .WithTags("Usage");

        // Authenticated: period-to-date usage total (UC2).
        api.MapGet("/{id:long}/usage", GetUsageTotal)
            .RequireAuthorization()
            .WithName("GetUsageTotal")
            .WithSummary("Get period-to-date usage")
            .WithDescription("Get the running usage total that will appear on the next renewal invoice.")
            .WithTags("Usage");

        // Authenticated: preview a plan change cost (UC3).
        api.MapPost("/{id:long}/plan-change/preview", PreviewPlanChange)
            .RequireAuthorization()
            .WithName("PreviewPlanChange")
            .WithSummary("Preview a plan change")
            .WithDescription("Compute the prorated charge/credit for moving to another plan now.")
            .WithTags("PlanChange");

        // Authenticated: commit a plan change (UC3).
        api.MapPost("/{id:long}/plan-change", ChangePlan)
            .RequireAuthorization()
            .WithName("ChangePlan")
            .WithSummary("Change plan")
            .WithDescription("Move to another plan now (prorated) or at next renewal (no proration).")
            .WithTags("PlanChange");

        // Authenticated: lifecycle transition (UC4).
        api.MapPost("/{id:long}/lifecycle", Lifecycle)
            .RequireAuthorization()
            .WithName("Lifecycle")
            .WithSummary("Apply a lifecycle action")
            .WithDescription("Pause, resume, cancel (immediate or end-of-period), or reactivate a subscription.")
            .WithTags("Lifecycle");

        return app;
    }

    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public static async Task<Results<Ok<IReadOnlyList<PlanDto>>, ProblemHttpResult>> GetPlans(
        [AsParameters] SubscriptionsServices services,
        CancellationToken ct)
    {
        try
        {
            var plans = await services.Billing.GetPlansAsync(ct);
            return TypedResults.Ok(plans);
        }
        catch (MaxioBillingException ex)
        {
            return TypedResults.Problem(detail: ex.Message, statusCode: ex.StatusCode);
        }
    }

    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity, "application/problem+json")]
    public static async Task<Results<Ok<SubscriptionDto>, ValidationProblem, ProblemHttpResult>> Subscribe(
        SubscribeRequest request,
        ClaimsPrincipal user,
        [AsParameters] SubscriptionsServices services,
        CancellationToken ct)
    {
        var userId = user.GetUserId();
        if (string.IsNullOrEmpty(userId))
        {
            return TypedResults.Problem(detail: "Authenticated user has no identifier.", statusCode: StatusCodes.Status401Unauthorized);
        }

        // AC-14: validate input before any provider call.
        if (string.IsNullOrWhiteSpace(request.ProductHandle))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["productHandle"] = ["A plan handle is required."]
            });
        }

        var options = services.Options.Value;
        var allowedHandles = new[] { options.DefaultProductHandle, options.AlternateProductHandle };
        if (!allowedHandles.Contains(request.ProductHandle, StringComparer.OrdinalIgnoreCase))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["productHandle"] = [$"'{request.ProductHandle}' is not a subscribable plan."]
            });
        }

        try
        {
            // UC1 idempotency at the eShop layer: if the user already holds an active subscription on this
            // plan, return it instead of creating a duplicate.
            var existingLink = await services.Context.UserSubscriptions
                .Where(s => s.UserId == userId && s.ProductHandle == request.ProductHandle && s.State == "active")
                .OrderByDescending(s => s.Id)
                .FirstOrDefaultAsync(ct);
            if (existingLink is not null)
            {
                var current = await services.Billing.GetSubscriptionAsync(existingLink.SubscriptionId, ct);
                return TypedResults.Ok(current);
            }

            // AC-04: a plan requiring a payment method cannot be subscribed via the cardless demo path.
            var plan = (await services.Billing.GetPlansAsync(ct))
                .FirstOrDefault(p => string.Equals(p.Handle, request.ProductHandle, StringComparison.OrdinalIgnoreCase));
            if (plan is null)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["productHandle"] = ["Selected plan is not available."]
                });
            }
            if (plan.RequiresPaymentMethod)
            {
                return TypedResults.Problem(
                    detail: "This plan requires a payment method. Add a card before subscribing.",
                    statusCode: StatusCodes.Status422UnprocessableEntity);
            }

            // Ensure a provider-side customer (idempotent on the eShop user id), then enroll.
            var customerId = await services.Billing.EnsureCustomerAsync(
                userId, user.GetEmail(), user.GetFirstName(), user.GetLastName(), ct);
            var subscription = await services.Billing.SubscribeAsync(customerId, request.ProductHandle, ct);

            // Persist the link + publish SubscriptionActivated through the outbox (atomic), then dispatch.
            services.Context.UserSubscriptions.Add(new UserSubscription
            {
                UserId = userId,
                CustomerId = subscription.CustomerId == 0 ? customerId : subscription.CustomerId,
                SubscriptionId = subscription.SubscriptionId,
                ProductHandle = subscription.ProductHandle,
                State = subscription.State,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            });

            var evt = new SubscriptionActivatedIntegrationEvent(
                userId, customerId, subscription.SubscriptionId, subscription.ProductHandle, subscription.State);
            await services.EventService.SaveEventAndSubscriptionsContextChangesAsync(evt);
            await services.EventService.PublishThroughEventBusAsync(evt);

            return TypedResults.Ok(subscription);
        }
        catch (MaxioBillingException ex)
        {
            // AC-15: a provider failure never persists a phantom subscription (we persist only after success).
            return TypedResults.Problem(detail: ex.Message, statusCode: ex.StatusCode);
        }
    }

    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public static async Task<Results<Ok<IReadOnlyList<SubscriptionDto>>, ProblemHttpResult>> GetMySubscriptions(
        ClaimsPrincipal user,
        [AsParameters] SubscriptionsServices services,
        CancellationToken ct)
    {
        var userId = user.GetUserId();
        if (string.IsNullOrEmpty(userId))
        {
            return TypedResults.Problem(detail: "Authenticated user has no identifier.", statusCode: StatusCodes.Status401Unauthorized);
        }

        // AC-06: only the authenticated user's subscriptions.
        var links = await services.Context.UserSubscriptions
            .Where(s => s.UserId == userId)
            .OrderByDescending(s => s.Id)
            .ToListAsync(ct);

        var result = new List<SubscriptionDto>(links.Count);
        foreach (var link in links)
        {
            try
            {
                // Read back current state from the provider (source of truth) and refresh the local view.
                var dto = await services.Billing.GetSubscriptionAsync(link.SubscriptionId, ct);
                if (link.State != dto.State)
                {
                    link.State = dto.State;
                    link.UpdatedAt = DateTime.UtcNow;
                }
                result.Add(dto);
            }
            catch (MaxioBillingException ex)
            {
                services.Logger.LogWarning(ex, "Could not read subscription {SubscriptionId} from provider; returning last-known state", link.SubscriptionId);
                result.Add(new SubscriptionDto(link.SubscriptionId, link.CustomerId, link.ProductHandle, null, link.State, null, null, null));
            }
        }

        await services.Context.SaveChangesAsync(ct);
        return TypedResults.Ok<IReadOnlyList<SubscriptionDto>>(result);
    }

    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    public static async Task<Results<Ok<UsageTotalDto>, ValidationProblem, ForbidHttpResult, ProblemHttpResult>> RecordUsage(
        long id,
        RecordUsageRequest request,
        ClaimsPrincipal user,
        [AsParameters] SubscriptionsServices services,
        [FromHeader(Name = "x-requestid")] Guid requestId,
        CancellationToken ct)
    {
        var userId = user.GetUserId();
        if (string.IsNullOrEmpty(userId))
        {
            return TypedResults.Problem(detail: "Authenticated user has no identifier.", statusCode: StatusCodes.Status401Unauthorized);
        }

        // AC-14: validate before any provider call.
        if (request.Quantity == 0)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["quantity"] = ["Quantity must be non-zero."]
            });
        }

        // AC-13: only the owner or an admin may report usage for a subscription.
        var owned = await services.Context.UserSubscriptions.AnyAsync(s => s.UserId == userId && s.SubscriptionId == id, ct);
        if (!owned && !user.IsAdmin())
        {
            return TypedResults.Forbid();
        }

        try
        {
            // AC-12: idempotent on the caller-supplied request id — redelivery does not double-bill.
            if (requestId != Guid.Empty)
            {
                var alreadyProcessed = await services.Context.ProcessedUsageRequests.AnyAsync(r => r.RequestId == requestId, ct);
                if (alreadyProcessed)
                {
                    services.Logger.LogInformation("Duplicate usage request {RequestId} ignored for subscription {SubscriptionId}", requestId, id);
                    var existingTotal = await services.Billing.GetUsageTotalAsync(id, ct);
                    return TypedResults.Ok(existingTotal);
                }
            }

            await services.Billing.RecordUsageAsync(id, request.Quantity, request.Memo, ct);

            if (requestId != Guid.Empty)
            {
                services.Context.ProcessedUsageRequests.Add(new ProcessedUsageRequest
                {
                    RequestId = requestId,
                    SubscriptionId = id,
                    Quantity = (int)request.Quantity,
                    CreatedAt = DateTime.UtcNow,
                });
                await services.Context.SaveChangesAsync(ct);
            }

            var total = await services.Billing.GetUsageTotalAsync(id, ct);
            return TypedResults.Ok(total);
        }
        catch (MaxioBillingException ex)
        {
            return TypedResults.Problem(detail: ex.Message, statusCode: ex.StatusCode);
        }
    }

    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden, "application/problem+json")]
    public static async Task<Results<Ok<UsageTotalDto>, ForbidHttpResult, ProblemHttpResult>> GetUsageTotal(
        long id,
        ClaimsPrincipal user,
        [AsParameters] SubscriptionsServices services,
        CancellationToken ct)
    {
        var userId = user.GetUserId();
        if (string.IsNullOrEmpty(userId))
        {
            return TypedResults.Problem(detail: "Authenticated user has no identifier.", statusCode: StatusCodes.Status401Unauthorized);
        }

        var owned = await services.Context.UserSubscriptions.AnyAsync(s => s.UserId == userId && s.SubscriptionId == id, ct);
        if (!owned && !user.IsAdmin())
        {
            return TypedResults.Forbid();
        }

        try
        {
            var total = await services.Billing.GetUsageTotalAsync(id, ct);
            return TypedResults.Ok(total);
        }
        catch (MaxioBillingException ex)
        {
            return TypedResults.Problem(detail: ex.Message, statusCode: ex.StatusCode);
        }
    }

    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public static async Task<Results<Ok<ProrationPreviewDto>, ValidationProblem, ForbidHttpResult, ProblemHttpResult>> PreviewPlanChange(
        long id,
        PlanChangePreviewRequest request,
        ClaimsPrincipal user,
        [AsParameters] SubscriptionsServices services,
        CancellationToken ct)
    {
        var (link, fail) = await ResolveOwnedAsync(id, user, services, ct);
        if (fail is not null) return MapPreviewFail(fail.Value);

        var validation = ValidateTarget(request.TargetProductHandle, services.Options.Value);
        if (validation is not null) return validation;

        try
        {
            var preview = await services.Billing.PreviewPlanChangeAsync(id, request.TargetProductHandle, ct);
            return TypedResults.Ok(preview);
        }
        catch (MaxioBillingException ex)
        {
            return TypedResults.Problem(detail: ex.Message, statusCode: ex.StatusCode);
        }
    }

    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public static async Task<Results<Ok<TransitionResultDto>, ValidationProblem, ForbidHttpResult, ProblemHttpResult>> ChangePlan(
        long id,
        PlanChangeRequest request,
        ClaimsPrincipal user,
        [AsParameters] SubscriptionsServices services,
        CancellationToken ct)
    {
        var (link, fail) = await ResolveOwnedAsync(id, user, services, ct);
        if (fail is not null) return MapTransitionFail(fail.Value);

        var validation = ValidateTarget(request.TargetProductHandle, services.Options.Value);
        if (validation is not null) return validation;

        try
        {
            var before = await services.Billing.GetSubscriptionAsync(id, ct);

            // AC-07b: if the customer previewed a "now" proration, reject if the amount has since drifted.
            if (request.ProrateNow && request.ExpectedChargeInCents is { } expected)
            {
                var fresh = await services.Billing.PreviewPlanChangeAsync(id, request.TargetProductHandle, ct);
                if (fresh.ChargeInCents != expected)
                {
                    return TypedResults.Problem(
                        detail: $"Stale preview: the prorated charge changed from {expected} to {fresh.ChargeInCents} cents. Re-preview and confirm.",
                        statusCode: StatusCodes.Status409Conflict);
                }
            }

            var after = await services.Billing.ChangePlanAsync(id, request.TargetProductHandle, request.ProrateNow, ct);

            var effectiveAt = request.ProrateNow ? DateTimeOffset.UtcNow : after.CurrentPeriodEndsAt;
            if (link is not null)
            {
                // Reflect immediately-applied changes; a delayed change stays on the old plan until renewal.
                if (request.ProrateNow)
                {
                    link.ProductHandle = after.ProductHandle;
                }
                link.State = after.State;
                link.UpdatedAt = DateTime.UtcNow;
            }

            var evt = new SubscriptionPlanChangedIntegrationEvent(
                user.GetUserId(), id, before.ProductHandle, request.TargetProductHandle, effectiveAt);
            await services.EventService.SaveEventAndSubscriptionsContextChangesAsync(evt);
            await services.EventService.PublishThroughEventBusAsync(evt);

            return TypedResults.Ok(new TransitionResultDto(id, before.ProductHandle, after.ProductHandle, after.ProductHandle, effectiveAt));
        }
        catch (MaxioBillingException ex)
        {
            return TypedResults.Problem(detail: ex.Message, statusCode: ex.StatusCode);
        }
    }

    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    public static async Task<Results<Ok<TransitionResultDto>, ValidationProblem, ForbidHttpResult, ProblemHttpResult>> Lifecycle(
        long id,
        LifecycleRequest request,
        ClaimsPrincipal user,
        [AsParameters] SubscriptionsServices services,
        CancellationToken ct)
    {
        var (link, fail) = await ResolveOwnedAsync(id, user, services, ct);
        if (fail is not null) return MapTransitionFail(fail.Value);

        var action = (request.Action ?? string.Empty).Trim().ToLowerInvariant();
        if (action is not ("pause" or "resume" or "cancel" or "reactivate"))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["action"] = ["Action must be one of: pause, resume, cancel, reactivate."]
            });
        }

        try
        {
            var before = await services.Billing.GetSubscriptionAsync(id, ct);

            var after = action switch
            {
                "pause" => await services.Billing.PauseAsync(id, ct),
                "resume" => await services.Billing.ResumeAsync(id, ct),
                "cancel" => await services.Billing.CancelAsync(id, request.CancelAtEndOfPeriod, request.Reason, ct),
                "reactivate" => await services.Billing.ReactivateAsync(id, ct),
                _ => before,
            };

            // End-of-period cancel defers termination to the boundary; the subscription stays active until then.
            var effectiveAt = action == "cancel" && request.CancelAtEndOfPeriod
                ? after.CurrentPeriodEndsAt
                : DateTimeOffset.UtcNow;

            if (link is not null)
            {
                link.State = after.State;
                link.UpdatedAt = DateTime.UtcNow;
            }

            var evt = new SubscriptionStateChangedIntegrationEvent(
                user.GetUserId(), id, before.State, after.State, effectiveAt);
            await services.EventService.SaveEventAndSubscriptionsContextChangesAsync(evt);
            await services.EventService.PublishThroughEventBusAsync(evt);

            return TypedResults.Ok(new TransitionResultDto(id, before.State, after.State, after.ProductHandle, effectiveAt));
        }
        catch (MaxioBillingException ex)
        {
            return TypedResults.Problem(detail: ex.Message, statusCode: ex.StatusCode);
        }
    }

    // ---- shared helpers ----

    /// <summary>Loads the user's local subscription link, enforcing owner-or-admin access (AC-13).</summary>
    private static async Task<(UserSubscription? Link, int? FailStatus)> ResolveOwnedAsync(
        long subscriptionId, ClaimsPrincipal user, SubscriptionsServices services, CancellationToken ct)
    {
        var userId = user.GetUserId();
        if (string.IsNullOrEmpty(userId))
        {
            return (null, StatusCodes.Status401Unauthorized);
        }

        var link = await services.Context.UserSubscriptions
            .FirstOrDefaultAsync(s => s.SubscriptionId == subscriptionId && s.UserId == userId, ct);

        if (link is null && !user.IsAdmin())
        {
            return (null, StatusCodes.Status403Forbidden);
        }

        return (link, null);
    }

    private static Results<Ok<ProrationPreviewDto>, ValidationProblem, ForbidHttpResult, ProblemHttpResult> MapPreviewFail(int status)
        => status == StatusCodes.Status403Forbidden
            ? TypedResults.Forbid()
            : TypedResults.Problem(detail: "Authenticated user has no identifier.", statusCode: status);

    private static Results<Ok<TransitionResultDto>, ValidationProblem, ForbidHttpResult, ProblemHttpResult> MapTransitionFail(int status)
        => status == StatusCodes.Status403Forbidden
            ? TypedResults.Forbid()
            : TypedResults.Problem(detail: "Authenticated user has no identifier.", statusCode: status);

    private static ValidationProblem? ValidateTarget(string? handle, MaxioOptions options)
    {
        if (string.IsNullOrWhiteSpace(handle))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["targetProductHandle"] = ["A target plan handle is required."]
            });
        }
        var allowed = new[] { options.DefaultProductHandle, options.AlternateProductHandle };
        if (!allowed.Contains(handle, StringComparer.OrdinalIgnoreCase))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["targetProductHandle"] = [$"'{handle}' is not an available plan."]
            });
        }
        return null;
    }
}
