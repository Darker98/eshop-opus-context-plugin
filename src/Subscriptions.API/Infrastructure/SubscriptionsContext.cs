namespace eShop.Subscriptions.API.Infrastructure;

/// <remarks>
/// Add migrations using the following command inside the 'Subscriptions.API' project directory:
///
/// dotnet ef migrations add --context SubscriptionsContext [migration-name]
/// </remarks>
public class SubscriptionsContext(DbContextOptions<SubscriptionsContext> options) : DbContext(options)
{
    public DbSet<UserSubscription> UserSubscriptions => Set<UserSubscription>();
    public DbSet<ProcessedUsageRequest> ProcessedUsageRequests => Set<ProcessedUsageRequest>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<UserSubscription>(cfg =>
        {
            cfg.ToTable("UserSubscriptions");
            cfg.HasKey(x => x.Id);
            cfg.Property(x => x.UserId).HasMaxLength(200);
            cfg.Property(x => x.ProductHandle).HasMaxLength(100);
            cfg.Property(x => x.State).HasMaxLength(50);
            cfg.HasIndex(x => x.UserId);
            cfg.HasIndex(x => x.SubscriptionId).IsUnique();
        });

        builder.Entity<ProcessedUsageRequest>(cfg =>
        {
            cfg.ToTable("ProcessedUsageRequests");
            cfg.HasKey(x => x.RequestId);
        });

        // Add the outbox table to this context.
        builder.UseIntegrationEventLogs();
    }
}
