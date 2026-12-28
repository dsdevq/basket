using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Basket.Api.Data;
using Basket.Api.Prices.Catalog;
using Basket.Api.Prices.Fetching;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Prices.Sources;

/// <summary>
/// Aldi, read as a whole range once a night from its product API (<c>asl.api.aldi.ie</c>, open to the server while
/// <c>www.aldi.ie</c> is not). One request for the category tree, then the range sixty products at a time until
/// <c>totalCount</c>, through the polite fetcher: honest user agent, a gap between requests, and a 403 or 429 ends the sweep
/// with no retry. Every page is recorded in the combined catalog as it arrives (so a refusal half way keeps what was read), a
/// finished sweep delists what Aldi no longer lists (behind the same 90 percent guard as every sweep), and a linked product's
/// price comes out of the same read, so Aldi pages are never opened one by one. When the range is longer than the request budget a
/// sweep starts where the last one stopped (the offset is kept on its run row) and wraps to the start of the range, so each
/// product is read at least every second night. Every night that read rows hands Aldi to candidate matching, whole or not.
/// </summary>
public sealed partial class AldiCatalogSource(
    IPageFetcher fetcher,
    CatalogRecorder recorder,
    CatalogIngest sweeps,
    AppDbContext db,
    TimeProvider clock,
    ILogger<AldiCatalogSource> log) : IStorePriceSource
{
    public const int PageSize = 60;

    /// <summary>Aldi's product API. asl.api.aldi.ie answers the server while www.aldi.ie does not (docs/decisions.md).</summary>
    private const string ApiBase = "https://asl.api.aldi.ie/commerce";

    private const string TreeUrl = ApiBase + "/v2/product-category-tree?serviceType=walk-in&servicePoint=D105";

    /// <summary>
    /// The most product-search pages one sweep reads, the single category tree request not counted: the 60 polite requests a day
    /// the owner accepted for Aldi's terms: 3,600 products, which is less than the whole range (3,708 rows), so each night starts
    /// where the last stopped.
    /// </summary>
    private const int MaxPages = 60;

    public Store Store => Store.Aldi;

    public IReadOnlyCollection<string> Regions { get; } = [Ireland.Id];

    public bool SweepsCatalog => true;

    public async Task<StorePull> PullAsync(IReadOnlyList<ListingToCheck> listings, CancellationToken ct)
    {
        var startedAt = clock.GetUtcNow();
        var wanted = listings.Select(l => SkuOf(l)).Where(s => s is not null).Select(s => s!).ToHashSet(StringComparer.Ordinal);
        var quotes = new Dictionary<string, PriceQuote>(StringComparer.Ordinal);
        var discontinued = new HashSet<string>(StringComparer.Ordinal);
        var unpriced = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pages = 0;
        var anyPriced = false;

        // Where the last sweep stopped; the first ever sweep, and one that finished the range, start at the top.
        var last = await db.PricePullRuns
            .Where(r => r.Store == Store.Aldi && r.Kind == RunKind.Sweep && r.NextOffset != null)
            .OrderByDescending(r => r.FinishedAt)
            .Select(r => new { r.NextOffset, r.Outcome })
            .FirstOrDefaultAsync(ct);
        var start = last?.NextOffset ?? 0;
        var afterFailure = last?.Outcome == PullOutcome.Failed;
        var resume = start;
        var wrapped = false;

        var tree = await fetcher.GetAsync(new Uri(TreeUrl), ct);
        if (tree.Status == FetchStatus.Blocked)
        {
            await RecordSweepAsync(startedAt, PullOutcome.Blocked, 0, StorePulls.BlockedMessage(tree.Detail!), resume, ct);
            return StorePulls.Blocked(listings, tree.Detail!);
        }

        var paths = tree.Status == FetchStatus.Ok ? ReadCategoryPaths(tree.Body!) : new Dictionary<string, string>();
        string? note = tree.Status == FetchStatus.Ok
            ? null
            : $"Aldi's category tree was not read ({tree.Detail ?? "no detail"}), so products are filed without a category.";

        var complete = false;
        int? badPage = null;
        string? stopped = null;
        for (var offset = start; ; offset = resume)
        {
            if (pages >= MaxPages)
            {
                stopped = $"The sweep stopped at the request limit ({MaxPages} pages) before the end of Aldi's range; the next one starts at offset {resume}.";
                break;
            }

            var page = await fetcher.GetAsync(
                new Uri($"{ApiBase}/v3/product-search?currency={RegionRegistry.Active.CurrencyCode}&serviceType=walk-in&limit={PageSize}&offset={offset}&sort=relevance&servicePoint=D105"),
                ct);
            pages++;
            if (page.Status == FetchStatus.Blocked)
            {
                // What the earlier pages recorded stays; nothing is delisted and nothing is retried.
                await RecordSweepAsync(startedAt, PullOutcome.Blocked, seen.Count, StorePulls.BlockedMessage(page.Detail!), resume, ct);
                return StorePulls.Blocked(listings, page.Detail!);
            }

            if (page.Status != FetchStatus.Ok)
            {
                stopped = $"Aldi's product list stopped at offset {offset} ({page.Detail ?? "no detail"}).";
                badPage = offset;
                break;
            }

            AldiPage parsed;
            try
            {
                parsed = ReadPage(page.Body!, paths);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
            {
                log.LogWarning(ex, "Aldi's product list at offset {Offset} was not in the expected shape", offset);
                stopped = $"Aldi's product list at offset {offset} was not in the shape basket reads, the API may have changed.";
                badPage = offset;
                break;
            }

            if (offset > 0 && offset >= parsed.TotalCount)
            {
                // The range is shorter than where the last sweep stopped: read it from the top.
                start = 0;
                resume = 0;
                afterFailure = false;
                continue;
            }

            var live = parsed.Products.Where(p => !p.Discontinued).ToList();
            if (!anyPriced && live.Count > 0 && live.All(p => p.Item.Price is null))
            {
                log.LogWarning("None of the {Count} Aldi products at offset {Offset} carried a price", live.Count, offset);
                stopped = $"Aldi's product list at offset {offset} was not in the shape basket reads (no product had a price), the API may have changed.";
                badPage = offset;
                break;
            }

            anyPriced |= live.Any(p => p.Item.Price is not null);
            var readings = new List<CatalogReading>();
            foreach (var product in parsed.Products)
            {
                if (product.Discontinued)
                {
                    discontinued.Add(product.Sku);
                    continue;
                }

                if (!CatalogReading.TryCreate(Store.Aldi, product.Item, out var reading, out var reason))
                {
                    log.LogDebug("An Aldi product was not usable: {Reason}", reason);
                    continue;
                }

                // Offsets shift while a range changes under a sweep: a repeated product is the same product.
                if (!seen.Add(reading!.ExternalId))
                {
                    continue;
                }

                readings.Add(reading);
                if (wanted.Contains(reading.ExternalId))
                {
                    if (reading.Price.Price is null)
                    {
                        unpriced.Add(reading.ExternalId);
                    }
                    else
                    {
                        quotes[reading.ExternalId] = QuoteOf(reading);
                    }
                }
            }

            await recorder.RecordAsync(Store.Aldi, readings, clock.GetUtcNow(), ct);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();

            // The end of the range wraps to its top; the sweep is whole once it is back at the page it began on.
            resume = offset + PageSize;
            if (resume >= parsed.TotalCount)
            {
                resume = 0;
                wrapped = true;
            }

            if (wrapped && resume >= start)
            {
                complete = true;
                break;
            }

            if (parsed.Products.Count == 0)
            {
                stopped = $"Aldi's product list ended at offset {offset}, before the {parsed.TotalCount} products it counts.";
                break;
            }
        }

        if (seen.Count == 0)
        {
            var reason = stopped ?? "Aldi's product list was empty, the API may have changed.";
            // A page that cannot be read with nothing read before it is stepped over, so one bad page cannot hold the whole range back;
            // if the page it stepped to fails too, the cursor may be past the end of the range, so the next sweep starts at the top.
            var next = badPage is { } bad ? (afterFailure ? 0 : bad + PageSize) : resume;

            await RecordSweepAsync(startedAt, PullOutcome.Failed, 0, reason, next, ct);
            return Failed(listings, reason);
        }

        var message = stopped ?? note;
        var outcome = complete ? PullOutcome.Ok : PullOutcome.Partial;
        if (complete)
        {
            var close = await sweeps.CloseAsync(Store.Aldi, seen.Count, startedAt, ct);
            outcome = close.Outcome;
            message = close.Message ?? note;
            await RecordSweepAsync(startedAt, close.Outcome, close.Touched, message, resume, ct, close.Live);
        }
        else
        {
            await RecordSweepAsync(startedAt, PullOutcome.Partial, seen.Count, message, resume, ct);
            // One night reads at most 3,600 of the 4,500 or so rows, so a whole sweep is rare; the rows this night read are new to
            // the shelf all the same, and a closed sweep is not the only night worth matching after.
            await sweeps.MatchAsync(Store.Aldi, ct);
        }

        var results = new Dictionary<Guid, ListingPull>();
        foreach (var listing in listings)
        {
            var sku = SkuOf(listing);
            if (sku is not null && quotes.TryGetValue(sku, out var quote))
            {
                results[listing.ListingId] = ListingPull.Priced(quote);
            }
            else if (sku is not null && discontinued.Contains(sku))
            {
                results[listing.ListingId] = ListingPull.Failed("Aldi has discontinued this product. Link another one.");
            }
            else if (sku is not null && unpriced.Contains(sku))
            {
                results[listing.ListingId] = ListingPull.Failed("Aldi lists this product without a price today. The last price is kept.");
            }
            else if (complete)
            {
                results[listing.ListingId] = ListingPull.Failed("Aldi's range no longer lists this product. Link another one.");
            }
            else
            {
                results[listing.ListingId] = ListingPull.Failed(message ?? "The Aldi sweep did not reach this product.");
            }
        }

        var read = results.Values.Count(r => r.Quote is not null);
        if (listings.Count > 0 && read < listings.Count && outcome == PullOutcome.Ok)
        {
            outcome = read == 0 ? PullOutcome.Failed : PullOutcome.Partial;
            message ??= results.Values.Select(r => r.Error).FirstOrDefault(e => e is not null);
        }

        log.LogInformation("Aldi: {Seen} products listed in {Pages} pages, {Read} of {Listings} linked products priced", seen.Count, pages, read, listings.Count);
        return new StorePull(outcome, message, results);
    }

    /// <summary>
    /// The sweep's own run row, beside the shelf row the nightly job writes for the shop (whose counts are the linked pages'):
    /// <c>Read</c> is what the sweep listed, <c>Listings</c> the live catalog after it, which the catalog health view compares;
    /// <c>NextOffset</c> is where the next sweep starts.
    /// </summary>
    private async Task RecordSweepAsync(DateTimeOffset startedAt, PullOutcome outcome, int read, string? message, int nextOffset, CancellationToken ct, int? live = null)
    {
        db.PricePullRuns.Add(new PricePullRun
        {
            Id = Guid.NewGuid(),
            Store = Store.Aldi,
            StartedAt = startedAt,
            FinishedAt = clock.GetUtcNow(),
            Outcome = outcome,
            Kind = RunKind.Sweep,
            Listings = live ?? await db.StoreProducts.CountAsync(p => p.Store == Store.Aldi && p.DiscontinuedAt == null, ct),
            Read = read,
            NextOffset = nextOffset,
            Message = PriceRecorder.Truncate(message, 500),
        });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    private static StorePull Failed(IReadOnlyList<ListingToCheck> listings, string message) =>
        new(PullOutcome.Failed, message, listings.ToDictionary(l => l.ListingId, _ => ListingPull.Failed(message)));

    private static PriceQuote QuoteOf(CatalogReading reading) =>
        new(reading.Name, reading.Price.Price, reading.Price.WasPrice, null, null, null, null, null, reading.Price.InStock, reading.ImageUrl, reading.Category);

    private static string? SkuOf(ListingToCheck listing) => Stores.ProductId(Store.Aldi, listing.Url.ToString());

    private sealed record AldiProduct(string Sku, bool Discontinued, CatalogItem Item);

    private sealed record AldiPage(IReadOnlyList<AldiProduct> Products, int TotalCount);

    /// <summary>
    /// Category key to its path from the tree (<c>{data:[{key,name,children:[...]}]}</c>, as "Chilled Food &gt; Cheese"), outermost
    /// first.
    /// </summary>
    internal static Dictionary<string, string> ReadCategoryPaths(string json)
    {
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data))
            {
                Walk(data, [], paths, 0);
            }
        }
        catch (JsonException)
        {
            paths.Clear();
        }

        return paths;
    }

    private static void Walk(JsonElement nodes, List<string> trail, Dictionary<string, string> paths, int depth)
    {
        if (nodes.ValueKind != JsonValueKind.Array || depth > 8)
        {
            return;
        }

        foreach (var node in nodes.EnumerateArray())
        {
            if (node.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = Text(node, "name")?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            var next = new List<string>(trail) { name };
            if (Text(node, "key") is { } key)
            {
                paths[key] = string.Join(StoreListing.CategorySeparator, next);
            }

            if (node.TryGetProperty("children", out var children))
            {
                Walk(children, next, paths, depth + 1);
            }
        }
    }

    private static AldiPage ReadPage(string json, Dictionary<string, string> paths)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("no data list");
        }

        if (!root.TryGetProperty("meta", out var meta) || !meta.TryGetProperty("pagination", out var pagination)
            || !pagination.TryGetProperty("totalCount", out var count) || !count.TryGetInt32(out var total))
        {
            throw new JsonException("no total count");
        }

        var products = new List<AldiProduct>();
        foreach (var element in data.EnumerateArray())
        {
            if (element.ValueKind == JsonValueKind.Object && Text(element, "sku") is { Length: > 0 } sku)
            {
                products.Add(ReadProduct(element, sku, paths));
            }
        }

        return new AldiPage(products, total);
    }

    private static AldiProduct ReadProduct(JsonElement e, string sku, Dictionary<string, string> paths)
    {
        var name = Text(e, "name");
        var slug = Text(e, "urlSlugText");
        decimal? price = null;
        decimal? unit = null;
        decimal? was = null;
        string? basis = null;
        if (e.TryGetProperty("price", out var p) && p.ValueKind == JsonValueKind.Object)
        {
            price = Cents(p, "amount");
            unit = Cents(p, "comparison");
            was = ParseMoney(Text(p, "wasPriceDisplay"));
            var display = Text(p, "comparisonDisplay");
            var slash = display?.IndexOf('/') ?? -1;
            basis = slash >= 0 ? display![(slash + 1)..].Trim() : null;
        }

        if (was is not null && price is not null && was <= price)
        {
            was = null;
        }

        var item = new CatalogItem(
            sku,
            string.IsNullOrWhiteSpace(slug) ? null : $"https://{Store.Aldi.Host()}/product/{slug}-{sku}",
            name,
            Text(e, "brandName"),
            Text(e, "sellingSize"),
            unit,
            basis,
            null,
            CategoryOf(e, paths),
            ImageOf(e),
            price,
            was);
        return new AldiProduct(sku, e.TryGetProperty("discontinued", out var d) && d.ValueKind == JsonValueKind.True, item);
    }

    /// <summary>The tree's path of the product's deepest category (by id), null when the tree does not know any of them.</summary>
    private static string? CategoryOf(JsonElement e, Dictionary<string, string> paths)
    {
        if (!e.TryGetProperty("categories", out var categories) || categories.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        string? best = null;
        foreach (var category in categories.EnumerateArray())
        {
            if (category.ValueKind == JsonValueKind.Object && Text(category, "id") is { } id && paths.TryGetValue(id, out var path)
                && (best is null || path.Length > best.Length))
            {
                best = path;
            }
        }

        return best;
    }

    /// <summary>The first picture, at 300 pixels wide: its address is a template with <c>{width}</c> in it.</summary>
    private static string? ImageOf(JsonElement e)
    {
        if (!e.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind == JsonValueKind.Object && Text(asset, "url") is { Length: > 0 } url)
            {
                return url.Replace("{width}", "300", StringComparison.Ordinal);
            }
        }

        return null;
    }

    /// <summary>Aldi sends euro as whole cents (799 is 7.99).</summary>
    private static decimal? Cents(JsonElement e, string property)
    {
        if (!e.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var cents))
        {
            return null;
        }

        var euro = decimal.Round(cents / 100m, 2);
        return euro > 0 ? euro : null;
    }

    /// <summary>The first amount in a display such as "€2.49", "Was €2.49" or "€3.03/1 L".</summary>
    internal static decimal? ParseMoney(string? display)
    {
        if (display is null)
        {
            return null;
        }

        var match = Amount().Match(display);
        return match.Success && decimal.TryParse(match.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) && value > 0
            ? decimal.Round(value, 2)
            : null;
    }

    private static string? Text(JsonElement e, string property) =>
        e.TryGetProperty(property, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            }
            : null;

    [GeneratedRegex(@"\d+(?:\.\d{1,2})?")]
    private static partial Regex Amount();
}
