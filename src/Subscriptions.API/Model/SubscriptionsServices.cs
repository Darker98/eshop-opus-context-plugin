using Microsoft.AspNetCore.Mvc;

namespace eShop.Subscriptions.API.Model;

/// <summary>
/// Aggregator of the dependencies each Subscriptions endpoint needs, injected via <c>[AsParameters]</c>
/// (mirrors <c>CatalogServices</c>): the local DbContext, the single Maxio integration point, the
/// outbox-backed event service, typed options, and a logger.
/// </summary>
public class SubscriptionsServices(
    SubscriptionsContext context,
    [FromServices] IMaxioBillingService billing,
    [FromServices] ISubscriptionsIntegrationEventService eventService,
    IOptions<MaxioOptions> options,
    ILogger<SubscriptionsServices> logger)
{
    public SubscriptionsContext Context { get; } = context;
    public IMaxioBillingService Billing { get; } = billing;
    public ISubscriptionsIntegrationEventService EventService { get; } = eventService;
    public IOptions<MaxioOptions> Options { get; } = options;
    public ILogger<SubscriptionsServices> Logger { get; } = logger;
}
