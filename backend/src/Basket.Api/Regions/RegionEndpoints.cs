using Basket.Api.Prices;

namespace Basket.Api.Regions;

public sealed record RegionShopResponse(string Slug, string Name, string LoyaltyScheme, string UrlExample);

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
    /// <summary>Signed-in people only. The one place the frontend reads the time zone, culture, currency and shop names from.</summary>
    public static void MapRegionEndpoints(this IEndpointRouteBuilder api) =>
        api.MapGet("/region", () => Results.Ok(Describe(RegionRegistry.Active)));

    public static RegionResponse Describe(Region region) => new(
        region.Id,
        region.Name,
        region.TimeZoneId,
        region.Culture,
        region.CurrencyCode,
        region.CurrencySymbol,
        region.MainShop.Slug(),
        region.SecondShop.Slug(),
        region.Shops.Select(s => new RegionShopResponse(s.Store.Slug(), s.DisplayName, s.LoyaltyScheme, s.UrlExample)).ToList());
}
