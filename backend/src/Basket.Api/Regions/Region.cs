using System.Globalization;
using System.Text.RegularExpressions;
using Basket.Api.Cards;
using Basket.Api.Data;
using Basket.Api.Prices;

namespace Basket.Api.Regions;

/// <summary>What a shop does for the household. A shop has any set of these.</summary>
[Flags]
public enum ShopRoles
{
    None = 0,

    /// <summary>A catalogue source exists that basket may read nightly: the Plan, the Shelf prices and matching use only these shops.</summary>
    Reader = 1,

    /// <summary>The shop has a loyalty card the household can keep in basket.</summary>
    Card = 2,

    /// <summary>The shop's prices can come from the household's own receipts.</summary>
    Receipts = 4,
}

/// <summary>
/// What a shop is in a region: how it is named, where its site lives, what roles it plays, which loyalty card its price needs,
/// and which addresses are product pages of it.
/// </summary>
/// <param name="LoyaltyScheme">The loyalty card's name; empty for a shop without one.</param>
/// <param name="ProductPath">Matches the path of a product page; its <c>id</c> group is the shop's own product id. Null for a shop with no product pages of its own to link.</param>
/// <param name="CanonicalPath">The one path form a product is stored under, from its id. Null keeps the page's own path.</param>
/// <param name="CardFormat">The code the shop's own card or app shows, so that adding a card needs only the number.</param>
/// <param name="CardHint">What to type when adding the card, as the shop calls it.</param>
public sealed record ShopDefinition(
    Store Store,
    string DisplayName,
    string Host,
    ShopRoles Roles,
    string LoyaltyScheme,
    string UrlExample,
    Regex? ProductPath,
    Func<string, string>? CanonicalPath = null,
    CardFormat CardFormat = CardFormat.Code128,
    string CardHint = "The number on the card")
{
    public bool Has(ShopRoles role) => (Roles & role) == role;
}

/// <summary>
/// A region is the one plugin that says where basket is used: the time zone prices and trips are dated in, the currency,
/// the culture shops are read in, and the shops it offers. Nothing else in basket names a country, a currency or a shop's site.
/// </summary>
/// <param name="Shops">Every shop the region offers. Those with the reader role are the ones the Plan, the Shelf prices and the comparison use, the main shop first.</param>
public sealed record Region(
    string Id,
    string Name,
    string CountryCode,
    string TimeZoneId,
    string CurrencyCode,
    string CurrencySymbol,
    string Culture,
    IReadOnlyList<ShopDefinition> Shops)
{
    public TimeZoneInfo TimeZone => TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);

    /// <summary>The shops with a nightly reader, in the region's order.</summary>
    public IReadOnlyList<ShopDefinition> ReaderShops => Shops.Where(s => s.Has(ShopRoles.Reader)).ToList();

    /// <summary>The shop prices are compared from first: the first with the reader role.</summary>
    public Store MainShop => ReaderShops[0].Store;

    /// <summary>The shop the main shop is compared against: the second with the reader role.</summary>
    public Store SecondShop => ReaderShops[1].Store;

    public CultureInfo CultureInfo => CultureInfo.GetCultureInfo(Culture);

    /// <summary>The calendar day a moment belongs to here (shops change prices at local midnight).</summary>
    public DateOnly DayOf(DateTimeOffset moment) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(moment, TimeZone).DateTime);

    /// <summary>The start of a local day, as the moment it is in UTC.</summary>
    public DateTimeOffset StartOfDay(DateOnly day) =>
        new(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), TimeZone), TimeSpan.Zero);

    /// <summary>
    /// The last local day that is over by <paramref name="end"/> (rounded up to the minute): a coupon valid until then never counts on a
    /// day that runs past its stated end, in summer time or winter time. An end of 23:59 local time is that day; an end of 23:59 UTC in
    /// July (00:59 the next day in a zone an hour ahead) is also that day, not the next.
    /// </summary>
    public DateOnly LastDayOver(DateTimeOffset end) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(end, TimeZone).DateTime.AddMinutes(1)).AddDays(-1);

    public ShopDefinition? Shop(Store store) => Shops.FirstOrDefault(s => s.Store == store);

    /// <summary>A whole amount loses its cents: €4, €4.50.</summary>
    public string FormatMoney(decimal value) =>
        CurrencySymbol + value.ToString(value == decimal.Truncate(value) ? "0" : "0.00", CultureInfo.InvariantCulture);
}

public static class RegionRegistry
{
    private static Region active = Ireland.Region;

    public static IReadOnlyList<Region> All { get; } = [Ireland.Region];

    /// <summary>The region a fresh install uses.</summary>
    public static Region Default => Ireland.Region;

    /// <summary>The region this install runs in; set once at start from the <c>Region:Id</c> setting.</summary>
    public static Region Active => active;

    public static Region Select(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return active = Default;
        }

        var region = All.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Region:Id '{id}' is not a known region. Known: {string.Join(", ", All.Select(r => r.Id))}.");
        return active = region;
    }
}
