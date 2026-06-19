namespace eShop.Subscriptions.API.IntegrationEvents.Events;

public record SubscriptionPlanChangedIntegrationEvent(
    string UserId,
    long SubscriptionId,
    string OldProductHandle,
    string NewProductHandle,
    DateTimeOffset? EffectiveAt) : IntegrationEvent;
