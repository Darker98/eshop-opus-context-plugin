using System.ComponentModel.DataAnnotations;

namespace eShop.Subscriptions.API.Model;

/// <summary>
/// eShop's local view of the link between an eShop user (JWT <c>sub</c>) and a Maxio subscription.
/// Maxio is the source of truth; this row is a sync record powering <c>GET /mine</c> and idempotency.
/// </summary>
public class UserSubscription
{
    public int Id { get; set; }

    /// <summary>eShop user identity (JWT <c>sub</c> claim) — also used as the Maxio customer reference.</summary>
    [Required]
    public required string UserId { get; set; }

    /// <summary>Maxio customer id.</summary>
    public long CustomerId { get; set; }

    /// <summary>Maxio subscription id.</summary>
    public long SubscriptionId { get; set; }

    [Required]
    public required string ProductHandle { get; set; }

    [Required]
    public required string State { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}
