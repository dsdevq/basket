using System.Text.RegularExpressions;
using Basket.Api.Prices;

namespace Basket.Api.Regions;

/// <summary>
/// Ireland, the first region and the default: Dublin time, the euro, Lidl as the main shop and Aldi as the second.
/// Its readers (<c>LidlPriceSource</c>, <c>AldiCatalogSource</c>) declare <see cref="Id"/> as a region they serve.
/// Tesco and Dunnes are retired: their stored rows load, but they are in no shop list.
/// </summary>
public static class Ireland
{
    public const string Id = "ie";

    public static Region Region { get; } = new(
        Id,
        "Ireland",
        CountryCode: "IE",
        TimeZoneId: "Europe/Dublin",
        CurrencyCode: "EUR",
        CurrencySymbol: "€",
        Culture: "en-IE",
        Shops:
        [
            new ShopDefinition(
                Store.Lidl, "Lidl", "www.lidl.ie", "Lidl Plus",
                "https://www.lidl.ie/p/aubergine/p11214436",
                new Regex(@"^/p/[a-z0-9-]+/p(?<id>\d{4,12})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
            new ShopDefinition(
                Store.Aldi, "Aldi", "www.aldi.ie", string.Empty,
                "https://www.aldi.ie/product/clonbawn-protein-milk-000000000000422541",
                new Regex(@"^/product/[a-z0-9-]+-(?<id>\d{6,})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ],
        RetiredShops:
        [
            // tesco.ie's canonical address is /shop/..., the older /groceries/... redirects to it. Both are one key, the
            // /groceries form the stored listings already use, so a /shop address finds an existing listing.
            new ShopDefinition(
                Store.Tesco, "Tesco", "www.tesco.ie", "Clubcard",
                "https://www.tesco.ie/groceries/en-IE/products/254317390",
                new Regex(@"^/(?:groceries|shop)/en-IE/products/(?<id>\d{4,12})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                id => "/groceries/en-IE/products/" + id),
            new ShopDefinition(
                Store.Dunnes, "Dunnes", "www.dunnesstoresgrocery.com", string.Empty,
                "https://www.dunnesstoresgrocery.com/product/dunnes-stores-swede-100317581",
                new Regex(@"^/product/[a-z0-9-]+-(?<id>\d{6,12})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ]);
}
