namespace eShop.Subscriptions.API.IntegrationEvents;

public interface ISubscriptionsIntegrationEventService
{
    Task SaveEventAndSubscriptionsContextChangesAsync(IntegrationEvent evt);
    Task PublishThroughEventBusAsync(IntegrationEvent evt);
}
