using Basket.Api.Regions;

namespace Basket.Api.Prices;

/// <summary>
/// The key a shop is stored under, for every shop any region has offered (the catalog and price history rows name it). A region's
/// definition (<see cref="Region"/>) says which of them it offers and everything else about each; a new shop adds a member here.
/// </summary>
public enum Store
{
    Lidl,
    Aldi,
    Tesco,
    Dunnes,
    // Retired (docs/decisions.md, "Centra"): basket reads no Centra prices and Centra is in no shop list. The member stays so
    // the rows stored under it (the catalog and price history kept from before) still load; nothing iterates it.
    Centra,
}

public static class Stores
{
    /// <summary>Every shop with stored rows in the active region, retired ones included.</summary>
    public static IReadOnlyList<Store> All => RegionRegistry.Active.AllShops.Select(s => s.Store).ToList();

    /// <summary>
    /// The shops the lists, the Plan, By shop and the comparison show: the active region's shops, the main shop first. A retired
    /// shop's rows stay in the database and in <see cref="All"/>, unshown.
    /// </summary>
    public static IReadOnlyList<Store> Listed => RegionRegistry.Active.Shops.Select(s => s.Store).ToList();

    /// <summary>The shop named by <paramref name="value"/> (any case), as it appears in an address or a posted batch.</summary>
    public static bool TryParse(string? value, out Store store)
    {
        store = default;
        foreach (var candidate in All)
        {
            if (string.Equals(candidate.ToString(), value, StringComparison.OrdinalIgnoreCase))
            {
                store = candidate;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// <see cref="TryParse"/> for a door that takes a shop from a new request: a shop left off <see cref="Listed"/> is refused,
    /// so a retired shop can be read back from old rows but never added, linked or proposed.
    /// </summary>
    public static bool TryParseListed(string? value, out Store store) =>
        TryParse(value, out store) && Listed.Contains(store);

    /// <summary>The lower-case name a shop goes by in addresses and in the API (<c>lidl</c>).</summary>
    public static string Slug(this Store store) => store.ToString().ToLowerInvariant();

    public static string DisplayName(this Store store) => Definition(store).DisplayName;

    public static string Host(this Store store) => Definition(store).Host;

    /// <summary>The card whose price counts for this shop (Q7 of the plan).</summary>
    public static string LoyaltyScheme(this Store store) => RegionRegistry.Active.Shop(store)?.LoyaltyScheme ?? string.Empty;

    /// <summary>What a pasted address has to look like, for the message that explains a refusal.</summary>
    public static string UrlExample(this Store store) => Definition(store).UrlExample;

    /// <summary>
    /// Accepts only an https product page on the shop's own host and returns it without query or fragment. The
    /// fetchers only ever call addresses that passed here, so a pasted link cannot aim them elsewhere. A shop whose site has more
    /// than one address form for a product comes back as its canonical form.
    /// </summary>
    public static bool TryNormalizeProductUrl(Store store, string? raw, out Uri url)
    {
        url = null!;
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 400 || !Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (RegionRegistry.Active.Shop(store) is not { } shop)
        {
            return false;
        }

        var host = shop.Host;
        if (parsed.Scheme != Uri.UriSchemeHttps || !(parsed.Host == host || host == "www." + parsed.Host) || !parsed.IsDefaultPort)
        {
            return false;
        }

        var path = parsed.AbsolutePath.TrimEnd('/');
        var match = shop.ProductPath.Match(path);
        if (!match.Success)
        {
            return false;
        }

        if (shop.CanonicalPath is { } canonical)
        {
            path = canonical(match.Groups["id"].Value);
        }

        url = new Uri($"https://{host}{path}");
        return true;
    }

    /// <summary>
    /// The shop's own product id off a normalized product address (Aldi's trailing number, Lidl's <c>p&lt;number&gt;</c>). It is the
    /// <c>external_id</c> the catalog keys the product under, so it is how a listing finds its catalog row. Null for an address
    /// that is not a product page of that shop.
    /// </summary>
    public static string? ProductId(Store store, string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || RegionRegistry.Active.Shop(store) is not { } shop)
        {
            return null;
        }

        var match = shop.ProductPath.Match(parsed.AbsolutePath.TrimEnd('/'));
        return match.Success ? match.Groups["id"].Value : null;
    }

    /// <summary>Lidl's own product number, the key the offer pages list a product under (the "p11214436" in its address).</summary>
    public static string? LidlProductId(Uri url) => ProductId(Store.Lidl, url.AbsoluteUri);

    private static ShopDefinition Definition(Store store) =>
        RegionRegistry.Active.Shop(store) ?? throw new ArgumentOutOfRangeException(nameof(store));
}
