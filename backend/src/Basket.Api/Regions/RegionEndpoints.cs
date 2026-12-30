using Basket.Api.Cards;
using Basket.Api.Data;
using Basket.Api.Prices;
using Basket.Api.Settings;

namespace Basket.Api.Regions;

/// <param name="Roles">What the shop does: <c>reader</c>, <c>card</c> and <c>receipts</c>.</param>
/// <param name="CardFormat">The code the shop's card normally shows, <c>code128</c> or <c>qr</c>.</param>
public sealed record RegionShopResponse(string Slug, string Name, string LoyaltyScheme, string UrlExample, IReadOnlyList<string> Roles, string CardFormat, string CardHint);

public sealed record RegionResponse(
    string Id,
    string Name,
    string TimeZone,
    string Culture,
    string CurrencyCode,
    string CurrencySymbol,
    string MainShop,
    string SecondShop,
    IReadOnlyList<RegionShopResponse> Shops);

public static class RegionEndpoints
{
    /// <summary>
    /// Signed-in people only. The one place the frontend reads the time zone, culture, currency and shop names from. Its shops are the
    /// ones the household chose (My shops), so every picker and list reads them from here.
    /// </summary>
    public static void MapRegionEndpoints(this IEndpointRouteBuilder api) =>
        api.MapGet("/region", async (AppDbContext db, CancellationToken ct) =>
            Results.Ok(Describe(RegionRegistry.Active, await HouseholdSettings.ChosenShopsAsync(db, ct))));

    public static RegionResponse Describe(Region region, IReadOnlyCollection<Store> chosen) => new(
        region.Id,
        region.Name,
        region.TimeZoneId,
        region.Culture,
        region.CurrencyCode,
        region.CurrencySymbol,
        region.MainShop.Slug(),
        region.SecondShop.Slug(),
        region.Shops.Where(s => chosen.Contains(s.Store))
            .Select(s => new RegionShopResponse(s.Store.Slug(), s.DisplayName, s.LoyaltyScheme, s.UrlExample, RoleNames(s), CardNumbers.FormatName(s.CardFormat), s.CardHint))
            .ToList());

    private static List<string> RoleNames(ShopDefinition shop) =>
        Enum.GetValues<ShopRoles>().Where(r => r != ShopRoles.None && shop.Has(r)).Select(r => r.ToString().ToLowerInvariant()).ToList();
}
