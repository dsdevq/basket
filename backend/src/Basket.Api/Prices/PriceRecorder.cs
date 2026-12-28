using Basket.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Prices;

/// <summary>
/// The one way a reading enters the history, whoever took it: the nightly price pulls and the catalog sweeps. Applies to the
/// context; the caller saves.
/// </summary>
public sealed class PriceRecorder(AppDbContext db)
{
    /// <summary>Stores the reading as that day's one observation for the listing, replacing an earlier one of the same day.</summary>
    public async Task RecordAsync(StoreListing listing, PriceQuote quote, DateTimeOffset observedAt, CancellationToken ct)
    {
        var day = RegionRegistry.Active.DayOf(observedAt);
        var observation = await db.PriceObservations.SingleOrDefaultAsync(o => o.ListingId == listing.Id && o.ObservedOn == day, ct);
        if (observation is null)
        {
            observation = new PriceObservation { Id = Guid.NewGuid(), ListingId = listing.Id, ObservedOn = day };
            db.PriceObservations.Add(observation);
        }

        observation.ObservedAt = observedAt;
        observation.Price = quote.Price;
        observation.WasPrice = quote.WasPrice;
        observation.LoyaltyPrice = quote.LoyaltyPrice;
        observation.LoyaltyScheme = Truncate(quote.LoyaltyScheme, 32);
        observation.PromoText = Truncate(quote.PromoText, 200);
        observation.ValidFrom = quote.ValidFrom;
        observation.ValidUntil = quote.ValidUntil;
        observation.InStock = quote.InStock;

        listing.LastCheckedAt = observedAt;
        listing.LastError = null;
        listing.Title = Truncate(quote.Title, 300) ?? listing.Title;
        // A page that showed no photo this time does not take the one we have away; an address that fails the check
        // is no address at all, so it can never replace a good one either.
        listing.ImageUrl = ImageUrls.TryNormalize(quote.ImageUrl, out var image) ? image : listing.ImageUrl;
        listing.Category = Truncate(quote.Category, StoreListing.MaxCategoryLength) ?? listing.Category;
    }

    /// <summary>A reading that did not work: the last known price stays, the listing says why it is stale.</summary>
    public static void RecordFailure(StoreListing listing, string error, DateTimeOffset at)
    {
        listing.LastCheckedAt = at;
        listing.LastError = Truncate(error, 500);
    }

    public static string? Truncate(string? value, int max) =>
        value is null ? null : value.Length <= max ? value : value[..max];
}
