namespace eShop.Subscriptions.API.IntegrationEvents.Events;

public record SubscriptionActivatedIntegrationEvent(
    string UserId,
    long CustomerId,
    long SubscriptionId,
    string ProductHandle,
    string State) : IntegrationEvent;
