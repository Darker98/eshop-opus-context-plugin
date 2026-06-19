using System.Net.Http.Json;

namespace eShop.WebApp.Services;

/// <summary>
/// Typed client for the Subscriptions.API (mirrors <see cref="OrderingService"/>). Registered with
/// <c>.AddApiVersion(1.0).AddAuthToken()</c> so the user's bearer token is forwarded.
/// </summary>
public class SubscriptionsService(HttpClient httpClient)
{
    private const string BaseUrl = "api/subscriptions";

    public Task<PlanRecord[]> GetPlans()
        => httpClient.GetFromJsonAsync<PlanRecord[]>($"{BaseUrl}/plans")!;

    public Task<SubscriptionRecord[]> GetMine()
        => httpClient.GetFromJsonAsync<SubscriptionRecord[]>($"{BaseUrl}/mine")!;

    public async Task<SubscriptionRecord?> Subscribe(string productHandle)
    {
        var response = await httpClient.PostAsJsonAsync($"{BaseUrl}/", new { productHandle });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<SubscriptionRecord>();
    }

    public async Task<ProrationPreviewRecord?> PreviewPlanChange(long subscriptionId, string targetProductHandle)
    {
        var response = await httpClient.PostAsJsonAsync($"{BaseUrl}/{subscriptionId}/plan-change/preview", new { targetProductHandle });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ProrationPreviewRecord>();
    }

    public async Task<TransitionRecord?> ChangePlan(long subscriptionId, string targetProductHandle, bool prorateNow, long? expectedChargeInCents)
    {
        var response = await httpClient.PostAsJsonAsync($"{BaseUrl}/{subscriptionId}/plan-change",
            new { targetProductHandle, prorateNow, expectedChargeInCents });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<TransitionRecord>();
    }

    public async Task<TransitionRecord?> Lifecycle(long subscriptionId, string action, bool cancelAtEndOfPeriod, string? reason)
    {
        var response = await httpClient.PostAsJsonAsync($"{BaseUrl}/{subscriptionId}/lifecycle",
            new { action, cancelAtEndOfPeriod, reason });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<TransitionRecord>();
    }

    public async Task<UsageTotalRecord?> RecordUsage(long subscriptionId, decimal quantity, string? memo)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/{subscriptionId}/usage")
        {
            Content = JsonContent.Create(new { quantity, memo })
        };
        request.Headers.Add("x-requestid", Guid.NewGuid().ToString());
        var response = await httpClient.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<UsageTotalRecord>();
    }

    public Task<UsageTotalRecord?> GetUsage(long subscriptionId)
        => httpClient.GetFromJsonAsync<UsageTotalRecord>($"{BaseUrl}/{subscriptionId}/usage");
}

public record PlanRecord(long Id, string Handle, string Name, string? Description, decimal Price, string Interval, bool RequiresPaymentMethod);

public record SubscriptionRecord(long SubscriptionId, long CustomerId, string ProductHandle, string? ProductName, string State,
    decimal? TotalRevenueInDollars, DateTimeOffset? CurrentPeriodEndsAt, DateTimeOffset? NextAssessmentAt);

public record ProrationPreviewRecord(string TargetProductHandle, decimal ProratedAdjustment, decimal Charge, decimal PaymentDue, decimal CreditApplied, long ChargeInCents);

public record TransitionRecord(long SubscriptionId, string OldState, string NewState, string ProductHandle, DateTimeOffset? EffectiveAt);

public record UsageTotalRecord(long SubscriptionId, string ComponentHandle, decimal Quantity, string Note);
