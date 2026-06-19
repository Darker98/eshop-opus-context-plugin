using System.ComponentModel.DataAnnotations;

namespace eShop.Subscriptions.API.Model;

/// <summary>
/// Idempotency ledger for usage reports (UC2 / AC-12). A usage report carries a caller-supplied request
/// id; once recorded here it is never sent to the provider again, so event-bus redeliveries or retries
/// do not double-bill.
/// </summary>
public class ProcessedUsageRequest
{
    /// <summary>Caller-supplied idempotency key (e.g. <c>x-requestid</c>).</summary>
    [Key]
    public required Guid RequestId { get; set; }

    public long SubscriptionId { get; set; }

    public int Quantity { get; set; }

    public DateTime CreatedAt { get; set; }
}
