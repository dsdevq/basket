using System.Text.RegularExpressions;
using Basket.Api.Data;
using Basket.Api.Prices;

namespace Basket.Api.Regions;

/// <summary>
/// Ireland, the first region and the default: Dublin time, the euro, Lidl as the main shop and Aldi as the second (the shops with
/// the reader role). Its readers (<c>LidlPriceSource</c>, <c>AldiCatalogSource</c>) declare <see cref="Id"/> as a region they serve.
/// Tesco, Dunnes, Centra and Polonez are card and receipt shops: no reader, so no product page is linked.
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
                Store.Lidl, "Lidl", "www.lidl.ie", ShopRoles.Reader | ShopRoles.Card | ShopRoles.Receipts, "Lidl Plus",
                "https://www.lidl.ie/p/aubergine/p11214436",
                new Regex(@"^/p/[a-z0-9-]+/p(?<id>\d{4,12})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                CardFormat: CardFormat.Qr,
                CardHint: "The text behind the QR code in the Lidl Plus app"),
            new ShopDefinition(
                Store.Aldi, "Aldi", "www.aldi.ie", ShopRoles.Reader | ShopRoles.Receipts, string.Empty,
                "https://www.aldi.ie/product/clonbawn-protein-milk-000000000000422541",
                new Regex(@"^/product/[a-z0-9-]+-(?<id>\d{6,})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
            // Tesco, Dunnes, Centra and Polonez have no nightly source basket may read (docs/decisions.md, "More shops"), so none is a
            // reader. Tesco and Dunnes keep their product-page forms so rows stored before still resolve their shop's own id.
            // tesco.ie's canonical address is /shop/..., the older /groceries/... redirects to it; both are one key, the /groceries form.
            new ShopDefinition(
                Store.Tesco, "Tesco", "www.tesco.ie", ShopRoles.Card | ShopRoles.Receipts, "Clubcard",
                "https://www.tesco.ie/groceries/en-IE/products/254317390",
                new Regex(@"^/(?:groceries|shop)/en-IE/products/(?<id>\d{4,12})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                id => "/groceries/en-IE/products/" + id,
                CardHint: "The Clubcard number"),
            new ShopDefinition(
                Store.Dunnes, "Dunnes", "www.dunnesstoresgrocery.com", ShopRoles.Card | ShopRoles.Receipts, "Value Club",
                "https://www.dunnesstoresgrocery.com/product/dunnes-stores-swede-100317581",
                new Regex(@"^/product/[a-z0-9-]+-(?<id>\d{6,12})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                CardHint: "The Value Club card number"),
            new ShopDefinition(
                Store.Centra, "Centra", "www.centra.ie", ShopRoles.Card | ShopRoles.Receipts, "My Centra",
                string.Empty, ProductPath: null,
                CardHint: "The My Centra card number"),
            new ShopDefinition(
                Store.Polonez, "Polonez", string.Empty, ShopRoles.Card | ShopRoles.Receipts, "SAVE Club",
                string.Empty, ProductPath: null,
                CardHint: "The SAVE Club card number"),
        ]);
}
