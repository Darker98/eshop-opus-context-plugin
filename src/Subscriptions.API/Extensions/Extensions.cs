using MaxioAdvancedBilling;
using MaxioAdvancedBilling.Core.Authentication.Basic;
using MaxioAdvancedBilling.Servers;

namespace eShop.Subscriptions.API.Extensions;

public static class Extensions
{
    public static void AddApplicationServices(this IHostApplicationBuilder builder)
    {
        var services = builder.Services;

        // Validate eShop's JWT tokens (shared Identity); see §2.4.
        builder.AddDefaultAuthentication();

        // Typed configuration; secrets (Maxio:ApiKey) flow via user-secrets / AppHost params, never source.
        services.AddOptions<MaxioOptions>()
            .BindConfiguration("Maxio")
            .ValidateDataAnnotations();

        // Avoid loading full database config and migrations when invoked from build-time OpenAPI generation.
        if (builder.Environment.IsBuild())
        {
            services.AddDbContext<SubscriptionsContext>();
        }
        else
        {
            builder.AddNpgsqlDbContext<SubscriptionsContext>("subscriptionsdb");
            services.AddMigration<SubscriptionsContext>();

            // Outbox + event bus (§2.5).
            services.AddTransient<IIntegrationEventLogService, IntegrationEventLogService<SubscriptionsContext>>();
            services.AddTransient<ISubscriptionsIntegrationEventService, SubscriptionsIntegrationEventService>();
            builder.AddRabbitMqEventBus("eventbus");
        }

        // Register the Maxio SDK client (Basic auth, configured server) via the SDK's DI extension (§: no raw HttpClient).
        var maxio = builder.Configuration.GetSection("Maxio");
        services.AddMaxioAdvancedBillingClient(options =>
        {
            var apiKey = maxio["ApiKey"] ?? string.Empty;
            var subdomain = maxio["Subdomain"] ?? string.Empty;
            var environment = maxio["Environment"];

            options.Environment = string.Equals(environment, "EU", StringComparison.OrdinalIgnoreCase)
                ? ServerEnvironment.Eu
                : ServerEnvironment.Us;

            // Basic auth: username = API key, password = literal "x".
            options.BasicAuth = new BasicAuthCredentials { Username = apiKey, Password = "x" };

            // Fill the {site} template parameter for the chosen environment.
            options.Server.Production.Us.Site = subdomain;
            options.Server.Production.Eu.Site = subdomain;
        });

        // The single integration point with the billing provider. Singleton so the metered-component
        // validation (UC2 precondition) is verified once and cached; it holds no scoped state.
        services.AddSingleton<IMaxioBillingService, MaxioBillingService>();

        // Verify at startup that the configured metered component is of metered kind (best-effort; the
        // per-call gate in the billing service enforces it before any usage is recorded regardless).
        if (!builder.Environment.IsBuild())
        {
            services.AddHostedService<MeteredComponentValidationHostedService>();
        }

        services.AddHttpContextAccessor();
        services.AddScoped<SubscriptionsServices>();
    }
}
