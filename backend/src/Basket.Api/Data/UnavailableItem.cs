using Basket.Api.Prices;

namespace Basket.Api.Data;

/// <summary>
/// A list line someone found unavailable while shopping: not on the shelf at the shop, out of stock or not found. It is recorded in
/// the open trip beside the ticked lines, so "Done shopping" files it into History; the line itself stays on the list, set aside
/// from what is still to buy until the trip closes.
/// </summary>
public sealed class UnavailableItem
{
    public Guid Id { get; set; }

    public Guid TripId { get; set; }

    public string Text { get; set; } = string.Empty;

    /// <summary>The product the line was picked as; null for a free-text line, and once the product is deleted.</summary>
    public Guid? ProductId { get; set; }

    /// <summary>
    /// The shop it was not available at: the one the line was picked from, else the one the plan suggested, until the person
    /// changes it. Null when neither named one.
    /// </summary>
    public Store? Store { get; set; }

    public DateTimeOffset MarkedAt { get; set; }

    /// <summary>Who marked it; null once that person's account is gone.</summary>
    public Guid? MarkedByUserId { get; set; }

    /// <summary>
    /// The list line while the trip is open, so the list shows the line as unavailable and ticking it or putting it back takes the
    /// record out. Set null when the trip closes or the line is deleted; the record stays with its trip either way.
    /// </summary>
    public Guid? ListItemId { get; set; }
}
