using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Basket.Api.Data;
using Basket.Api.Matching;
using Basket.Api.Prices.Catalog;

namespace Basket.Api.Prices.Parsing;

/// <summary>
/// Reads lidl.ie. Lidl shows no everyday shelf prices online, only the offers of the week: the offer pages carry a
/// tile per product with the price, the Lidl Plus price and the dates. The catalog sweep reads the category listing pages
/// the same way, and a product page gives the barcode.
/// </summary>
public static partial class LidlParser
{
    /// <summary>The priced tiles of an offer or category page, keyed by Lidl's product number.</summary>
    public static IReadOnlyDictionary<string, PriceQuote> ParseOfferTiles(string html)
    {
        var quotes = new Dictionary<string, PriceQuote>(StringComparer.Ordinal);
        foreach (var tile in PageData.GridTiles(html))
        {
            var id = PageData.String(tile, "erpNumber") ?? PageData.String(tile, "productId");
            if (id is null || TileQuote(tile) is not { } quote)
            {
                continue;
            }

            quotes[id] = quote;
        }

        return quotes;
    }

    /// <summary>
    /// Every product tile of a category listing page as a catalog item, priced or not: Lidl lists its whole range online but
    /// shows a regular price on only part of it, so a tile with no price is a product without one, never an error. A tile
    /// with no product number or no address is still returned, without that field, so the caller can count it as unusable. The barcode is not on tiles; it comes from the product page
    /// (<see cref="ParseGtin"/>).
    /// </summary>
    public static IReadOnlyList<CatalogItem> ParseCatalogTiles(string html)
    {
        var items = new List<CatalogItem>();
        foreach (var tile in PageData.GridTiles(html))
        {
            var id = PageData.String(tile, "erpNumber");
            var path = PageData.String(tile, "canonicalUrl") ?? PageData.String(tile, "canonicalPath");
            var quote = TileQuote(tile);
            items.Add(new CatalogItem(
                id,
                path is not null && path.StartsWith('/') ? "https://" + Store.Lidl.Host() + path : null,
                PageData.Clean(PageData.String(tile, "fullTitle") ?? PageData.String(tile, "title")),
                Brand: PageData.Clean(PageData.String(tile, "brand", "name")),
                SizeText: PageData.Clean(PageData.String(tile, "price", "packaging", "text")),
                Category: TileCategory(tile),
                ImageUrl: TileImage(tile),
                Price: quote?.Price,
                WasPrice: quote?.WasPrice,
                LoyaltyPrice: quote?.LoyaltyPrice,
                LoyaltyScheme: quote?.LoyaltyScheme,
                PromoText: quote?.PromoText,
                ValidFrom: quote?.ValidFrom,
                ValidUntil: quote?.ValidUntil));
        }

        return items;
    }

    /// <summary>
    /// Lidl's own category path of a tile (<c>keyfacts.wonCategoryPrimary</c>, "Worlds of need/Food and near food/Meat &amp; Poultry/Poultry")
    /// as a basket category path, without the root every product shares.
    /// </summary>
    private static string? TileCategory(JsonElement tile)
    {
        var raw = PageData.String(tile, "keyfacts", "wonCategoryPrimary");
        if (raw is null)
        {
            return null;
        }

        var parts = raw.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(part => !string.Equals(part, "Worlds of need", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return parts.Length == 0 ? null : string.Join(StoreListing.CategorySeparator, parts);
    }

    /// <summary>The addresses of a sitemap or sitemap index (<c>&lt;loc&gt;</c> elements), in order.</summary>
    public static IReadOnlyList<Uri> SitemapLocations(string xml)
    {
        var found = new List<Uri>();
        foreach (Match loc in SitemapLoc().Matches(xml))
        {
            if (Uri.TryCreate(WebUtility.HtmlDecode(loc.Groups["url"].Value.Trim()), UriKind.Absolute, out var uri)
                && uri.Scheme == Uri.UriSchemeHttps
                && string.Equals(uri.Host, Store.Lidl.Host(), StringComparison.OrdinalIgnoreCase))
            {
                found.Add(uri);
            }
        }

        return found;
    }

    private static readonly string[] FoodWords =
    [
        "food", "drink", "drinks", "fruit", "vegetables", "meat", "poultry", "fish", "seafood", "dairy", "cheese", "eggs", "bakery",
        "bread", "chilled", "frozen", "snacks", "sweets", "chocolate", "biscuits", "cereal", "pasta", "rice", "sauces", "tea",
        "coffee", "juice", "water", "wine", "beer", "cider", "spirits", "grocery", "pantry", "deli",
    ];

    /// <summary>
    /// The listing pages (<c>/c/&lt;slug&gt;/s&lt;id&gt;</c>) of a pages sitemap whose slug names food or drink, i.e. contains one
    /// of <see cref="FoodWords"/> as a whole word of its hyphenated name. Query and fragment are dropped; each page once.
    /// </summary>
    public static IReadOnlyList<Uri> FoodCategoryPages(string sitemapXml)
    {
        var pages = new List<Uri>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var uri in SitemapLocations(sitemapXml))
        {
            var match = CategoryPath().Match(uri.AbsolutePath.TrimEnd('/'));
            if (!match.Success
                || !match.Groups["slug"].Value.Split('-').Any(word => FoodWords.Contains(word, StringComparer.OrdinalIgnoreCase)))
            {
                continue;
            }

            var page = new Uri($"https://{Store.Lidl.Host()}{uri.AbsolutePath.TrimEnd('/')}");
            if (seen.Add(page.AbsoluteUri))
            {
                pages.Add(page);
            }
        }

        return pages;
    }

    /// <summary>
    /// The products of Lidl's product sitemap (<c>/p/&lt;slug&gt;/p&lt;number&gt;</c>), each as a catalog item with only what the
    /// address says: the product number, the page and a name made from the slug. Each product once, in sitemap order; an address
    /// that is not a product page of lidl.ie is skipped.
    /// </summary>
    public static IReadOnlyList<CatalogItem> ParseSitemapProducts(string sitemapXml)
    {
        var items = new List<CatalogItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var uri in SitemapLocations(sitemapXml))
        {
            if (!Stores.TryNormalizeProductUrl(Store.Lidl, uri.AbsoluteUri, out var page)
                || Stores.ProductId(Store.Lidl, page.AbsoluteUri) is not { } id
                || !seen.Add(id))
            {
                continue;
            }

            var slug = page.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1) ?? string.Empty;
            items.Add(new CatalogItem(id, page.AbsoluteUri, NameFromSlug(slug)));
        }

        return items;
    }

    /// <summary>"dairyfield-unsalted-butter" as "Dairyfield Unsalted Butter": the name a product has until its own page is read.</summary>
    public static string NameFromSlug(string slug) =>
        string.Join(' ', slug.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

    /// <summary>
    /// What a Lidl product page states, as a catalog item for <paramref name="id"/> at <paramref name="url"/>: the JSON-LD name,
    /// brand, first photo, barcode and offer price, and the category path of the page's data. Anything the page leaves out is
    /// null, so the caller keeps what it already knew.
    /// </summary>
    public static CatalogItem ParseProductPage(string html, string id, string url)
    {
        if (PageData.ProductJsonLd(html) is not { } ld)
        {
            return new CatalogItem(id, url, null);
        }

        var brand = PageData.Clean(PageData.String(ld, "brand", "name"));
        var name = PageData.Clean(PageData.String(ld, "name"));
        if (name is not null && brand is not null && !name.StartsWith(brand, StringComparison.OrdinalIgnoreCase))
        {
            name = $"{brand} {name}";
        }

        decimal? price = null;
        if (ld.TryGetProperty("offers", out var offers))
        {
            var list = offers.ValueKind == JsonValueKind.Array ? offers.EnumerateArray().ToArray() : [offers];
            price = list.Select(o => o.ValueKind == JsonValueKind.Object ? PageData.Money(o, "price") : null).FirstOrDefault(p => p is not null);
        }

        return new CatalogItem(
            id,
            url,
            name,
            Brand: brand,
            Barcode: ParseGtin(html),
            Category: PageCategory(html),
            ImageUrl: ld.TryGetProperty("image", out var image) ? PageData.ImageUrl(image) : null,
            Price: price);
    }

    private static string? PageCategory(string html)
    {
        var match = PageCategoryPrimary().Match(html);
        if (!match.Success)
        {
            return null;
        }

        var parts = WebUtility.HtmlDecode(match.Groups["path"].Value)
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(part => !string.Equals(part, "Worlds of need", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return parts.Length == 0 ? null : string.Join(StoreListing.CategorySeparator, parts);
    }

    [GeneratedRegex("\"wonCategoryPrimary\"\\s*:\\s*\"(?<path>[^\"]+)\"")]
    private static partial Regex PageCategoryPrimary();

    /// <summary>
    /// The barcode of a Lidl product page: the first valid GTIN of the JSON-LD <c>gtin13</c> (Lidl writes a list, one per pack
    /// variant). Null when the page has none or only malformed ones; a wrong barcode is never stored.
    /// </summary>
    public static string? ParseGtin(string html)
    {
        if (PageData.ProductJsonLd(html) is not { } product)
        {
            return null;
        }

        if (!product.TryGetProperty("gtin13", out var value))
        {
            return null;
        }

        var candidates = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : [value];
        foreach (var candidate in candidates)
        {
            if (candidate.ValueKind == JsonValueKind.String && Gtin.TryNormalize(candidate.GetString(), out var gtin))
            {
                return gtin;
            }
        }

        return null;
    }

    [GeneratedRegex(@"<loc>\s*(?<url>[^<]+?)\s*</loc>", RegexOptions.IgnoreCase)]
    private static partial Regex SitemapLoc();

    [GeneratedRegex(@"^/c/(?<slug>[a-z0-9-]+)/s\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex CategoryPath();

    private static PriceQuote? TileQuote(JsonElement tile)
    {
        var price = PageData.Money(tile, "price", "price");

        decimal? loyaltyPrice = null;
        string? promo = null;
        if (tile.TryGetProperty("lidlPlus", out var plus) && plus.ValueKind == JsonValueKind.Array && plus.GetArrayLength() > 0)
        {
            loyaltyPrice = PageData.Money(plus[0], "price", "price");
            promo = PageData.Clean(PageData.String(plus[0], "highlightText"));
        }

        if (price is null && loyaltyPrice is null)
        {
            return null;
        }

        promo ??= PageData.Clean(PageData.String(tile, "regionsPrices", "1", "currentLidlPlusPrice", "highlightText"));

        var was = PageData.Money(tile, "regionsPrices", "1", "currentPrice", "oldPrice")
            ?? PageData.Money(tile, "regionsPrices", "1", "currentLidlPlusPrice", "price", "oldPrice");
        string[] window = price is not null
            ? ["regionsPrices", "1", "currentPrice"]
            : ["regionsPrices", "1", "currentLidlPlusPrice", "price"];
        var title = PageData.Clean(PageData.String(tile, "fullTitle") ?? PageData.String(tile, "title"));

        return new PriceQuote(
            title,
            price,
            was,
            loyaltyPrice,
            loyaltyPrice is null ? null : Store.Lidl.LoyaltyScheme(),
            promo,
            PageData.CalendarDate(tile, [.. window, "startDate"]) ?? PageData.CalendarDate(tile, "storeStartDate"),
            PageData.CalendarDate(tile, [.. window, "endDate"]) ?? PageData.CalendarDate(tile, "storeEndDate"),
            InStock: true,
            ImageUrl: TileImage(tile));
    }

    /// <summary>The tile's own photo, or the first of its gallery.</summary>
    private static string? TileImage(JsonElement tile) =>
        PageData.ImageUrl(tile.TryGetProperty("image", out var image) ? image : null)
        ?? PageData.ImageUrl(tile.TryGetProperty("imageList", out var list) ? list : null);
}
