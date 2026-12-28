using System.Globalization;
using System.Text.RegularExpressions;
using Basket.Api.Prices;

namespace Basket.Api.Regions;

/// <summary>
/// What a shop is in a region: how it is named, where its site lives, which loyalty card its price needs, and which
/// addresses are product pages of it.
/// </summary>
/// <param name="ProductPath">Matches the path of a product page; its <c>id</c> group is the shop's own product id.</param>
/// <param name="CanonicalPath">The one path form a product is stored under, from its id. Null keeps the page's own path.</param>
public sealed record ShopDefinition(
    Store Store,
    string DisplayName,
    string Host,
    string LoyaltyScheme,
    string UrlExample,
    Regex ProductPath,
    Func<string, string>? CanonicalPath = null);

/// <summary>
/// A region is the one plugin that says where basket is used: the time zone prices and trips are dated in, the currency,
/// the culture shops are read in, and the shops it offers. Nothing else in basket names a country, a currency or a shop's site.
/// </summary>
/// <param name="Shops">The shops the lists, the Plan and the comparison show, the main shop first.</param>
/// <param name="RetiredShops">Shops no longer read: their stored rows still load but nothing new is added to them.</param>
public sealed record Region(
    string Id,
    string Name,
    string CountryCode,
    string TimeZoneId,
    string CurrencyCode,
    string CurrencySymbol,
    string Culture,
    IReadOnlyList<ShopDefinition> Shops,
    IReadOnlyList<ShopDefinition> RetiredShops)
{
    public TimeZoneInfo TimeZone => TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);

    /// <summary>The shop prices are compared from first.</summary>
    public Store MainShop => Shops[0].Store;

    /// <summary>The shop the main shop is compared against.</summary>
    public Store SecondShop => Shops[1].Store;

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

    public IEnumerable<ShopDefinition> AllShops => Shops.Concat(RetiredShops);

    public ShopDefinition? Shop(Store store) => AllShops.FirstOrDefault(s => s.Store == store);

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
