namespace eShop.Subscriptions.API.IntegrationEvents.Events;

public record SubscriptionStateChangedIntegrationEvent(
    string UserId,
    long SubscriptionId,
    string OldState,
    string NewState,
    DateTimeOffset? EffectiveAt) : IntegrationEvent;
