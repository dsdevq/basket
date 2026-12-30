using Basket.Api.Data;
using Basket.Api.Prices.Fetching;
using Basket.Api.Prices.Parsing;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Basket.Api.Prices.Catalog;

/// <summary>
/// The nightly Lidl catalog sweep. lidl.ie lists its whole range but shows an everyday price on only part of it, so this is a
/// range reader: the food listing pages found in the page sitemap are walked with <c>?offset=</c> in steps of 12, each tile is
/// stored as a catalog product through <see cref="CatalogRecorder"/> (the path every catalog sweep ends in). A sweep that
/// read every category to its end is closed through <see cref="CatalogIngest.CompleteAsync"/>, so the discontinued guard and the
/// run row are the ones every shop has; a sweep that missed any page is recorded as it was, delists nothing and still hands the shop to matching. Then the product
/// pages of at most <see cref="PricesOptions.LidlBarcodePagesPerNight"/> products with no stored barcode are opened to read the
/// GTIN. The product sitemap is read too (one request): every page it lists is a catalog row named from its slug, with no price, so
/// the catalog holds the whole range; a row linked to a shelf product has its own page read first within the same cap. It never calls Lidl's search API, and a refusal ends the sweep (nothing is tried again or worked around).
/// </summary>
public sealed class LidlCatalogSweep(
    IPageFetcher fetcher,
    AppDbContext db,
    CatalogRecorder recorder,
    CatalogIngest ingest,
    IOptions<PricesOptions> options,
    TimeProvider clock,
    ILogger<LidlCatalogSweep> log)
{
    /// <summary>Tiles per listing page; Lidl's server decides it, the sweep only steps by it.</summary>
    public const int PageSize = 12;

    /// <summary>A category is never walked past this many pages (the food range is about 60), so a page that repeats cannot loop.</summary>
    private const int MaxPagesPerCategory = 120;

    /// <summary>The sitemap index of lidl.ie (robots.txt names it); the page sitemap it lists holds the category pages.</summary>
    private static readonly Uri SitemapIndex = new("https://www.lidl.ie/static/sitemap.xml");

    public async Task RunAsync(CancellationToken ct)
    {
        var started = clock.GetUtcNow();
        var readings = new Dictionary<string, CatalogReading>(StringComparer.Ordinal);

        var discovery = await DiscoverCategoriesAsync(ct);
        var refused = discovery.Refused;
        var note = discovery.Note;

        var rejected = 0;
        var listedOnSitemap = new HashSet<string>(StringComparer.Ordinal);
        var unreadable = new HashSet<string>(StringComparer.Ordinal);
        foreach (var category in discovery.Pages)
        {
            if (refused)
            {
                break;
            }

            var walked = false;
            var listed = new HashSet<string>(StringComparer.Ordinal);
            for (var page = 0; page < MaxPagesPerCategory; page++)
            {
                var result = await fetcher.GetAsync(page == 0 ? category : new Uri($"{category}?offset={page * PageSize}"), ct);
                if (result.Status == FetchStatus.Blocked)
                {
                    refused = true;
                    note = $"{result.Detail}. basket does not try to get around a block.";
                    break;
                }

                if (result.Status == FetchStatus.NotFound)
                {
                    // A page Lidl no longer serves is gone, not unread: the sitemap lists pages (wine articles, a Black Week page) long after they are removed.
                    walked = true;
                    log.LogInformation("A Lidl listing page is gone (404), skipped ({Category})", category.AbsolutePath);
                    break;
                }

                if (result.Status != FetchStatus.Ok)
                {
                    note ??= $"A Lidl listing page was not read ({result.Detail ?? "no detail"}).";
                    break;
                }

                var tiles = LidlParser.ParseCatalogTiles(result.Body!);
                if (tiles.Count == 0)
                {
                    walked = true;
                    if (page == 0)
                    {
                        log.LogInformation("A Lidl listing page showed no products, treated as an empty category ({Category})", category.AbsolutePath);
                    }

                    break;
                }

                var fresh = new List<CatalogReading>();
                var newHere = 0;
                var repeatedHere = 0;
                foreach (var item in tiles)
                {
                    if (item.ExternalId is { Length: > 0 } id)
                    {
                        if (!listed.Add(id))
                        {
                            repeatedHere++;
                            continue;
                        }

                        newHere++;
                        if (readings.ContainsKey(id))
                        {
                            continue;
                        }
                    }

                    if (CatalogReading.TryCreate(Store.Lidl, item, out var reading, out _))
                    {
                        readings[reading!.ExternalId] = reading;
                        fresh.Add(reading);
                    }
                    else
                    {
                        rejected++;
                        if (item.ExternalId is { Length: > 0 } rejectedId)
                        {
                            unreadable.Add(rejectedId);
                        }
                    }
                }

                if (newHere == 0)
                {
                    // Past the last page it only repeats what this category already listed. A category's first page with no usable
                    // product is an empty category: logged, and the sweep goes on. Further in, tiles with no product number are a
                    // failed read of a category that still has products, so the sweep is incomplete.
                    walked = repeatedHere > 0 || page == 0;
                    if (repeatedHere == 0)
                    {
                        if (walked)
                        {
                            log.LogInformation("A Lidl listing page showed no usable products, treated as an empty category ({Category})", category.AbsolutePath);
                        }
                        else
                        {
                            note ??= $"A Lidl listing page showed no usable products ({category.AbsolutePath}).";
                        }
                    }

                    break;
                }

                await recorder.RecordAsync(Store.Lidl, fresh, clock.GetUtcNow(), ct);
                await db.SaveChangesAsync(ct);
            }

            if (!walked && !refused)
            {
                note ??= $"A Lidl category still listed new products after {MaxPagesPerCategory} pages ({category.AbsolutePath}).";
            }
        }

        if (!refused)
        {
            var list = await ReadProductListAsync(discovery.ProductSitemap, listedOnSitemap, ct);
            refused = list.Refused;
            note ??= list.Note;
        }

        if (rejected > 0)
        {
            log.LogWarning("Lidl catalog sweep: {Rejected} tiles were unusable", rejected);
        }

        if (refused)
        {
            await RecordRunAsync(started, PullOutcome.Blocked, readings.Count, note ?? "Lidl refused automated access.", ct);
            return;
        }

        if (note is not null)
        {
            log.LogWarning("Lidl catalog sweep incomplete, nothing marked discontinued: {Note}", note);
            await RecordRunAsync(
                started, readings.Count == 0 ? PullOutcome.Failed : PullOutcome.Partial, readings.Count, $"{note} Nothing was marked discontinued.", ct);
            if (readings.Count > 0 || listedOnSitemap.Count > 0)
            {
                // The rows this night did read are new to the shelf all the same: match them.
                await ingest.MatchAsync(Store.Lidl, ct);
            }
        }
        else
        {
            unreadable.ExceptWith(readings.Keys);
            var stillListed = await db.StoreProducts
                .Where(p => p.Store == Store.Lidl && unreadable.Contains(p.ExternalId) && p.LastSeenAt < started)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.LastSeenAt, clock.GetUtcNow()), ct);
            var onlyOnSitemap = listedOnSitemap.Count(id => !readings.ContainsKey(id));
            var closed = await ingest.CompleteAsync(Store.Lidl, readings.Count + onlyOnSitemap + stillListed, started, ct);
            log.LogInformation("Lidl catalog sweep: {Seen} products, {Outcome}", closed.Seen, closed.Outcome);
        }

        await ReadProductPagesAsync(readings, ct);
    }

    private sealed record Discovery(IReadOnlyList<Uri> Pages, Uri? ProductSitemap, bool Refused, string? Note);

    /// <summary>
    /// The food category pages of the page sitemap: the index names the sitemaps, the one named "pages" lists the categories.
    /// A sitemap that cannot be read leaves no categories to walk and says so; a refusal ends the sweep.
    /// </summary>
    private async Task<Discovery> DiscoverCategoriesAsync(CancellationToken ct)
    {
        var index = await fetcher.GetAsync(SitemapIndex, ct);
        if (index.Status != FetchStatus.Ok)
        {
            return Unreadable(index, "sitemap index");
        }

        var pagesSitemap = LidlParser.SitemapLocations(index.Body!)
            .FirstOrDefault(u => Path.GetFileName(u.AbsolutePath).StartsWith("pages", StringComparison.OrdinalIgnoreCase));
        if (pagesSitemap is null)
        {
            return new Discovery([], ProductSitemapOf(index.Body!), false, "The Lidl sitemap index lists no page sitemap.");
        }

        var sitemap = await fetcher.GetAsync(pagesSitemap, ct);
        if (sitemap.Status != FetchStatus.Ok)
        {
            return Unreadable(sitemap, "page sitemap");
        }

        var pages = LidlParser.FoodCategoryPages(sitemap.Body!);
        return new Discovery(pages, ProductSitemapOf(index.Body!), false, pages.Count == 0 ? "The Lidl page sitemap lists no food categories." : null);
    }

    private static Discovery Unreadable(FetchResult result, string what) =>
        result.Status == FetchStatus.Blocked
            ? new Discovery([], null, true, $"{result.Detail}. basket does not try to get around a block.")
            : new Discovery([], null, false, $"The Lidl {what} was not read ({result.Detail ?? "no detail"}).");

    private sealed record ProductList(bool Refused, string? Note);

    private static Uri? ProductSitemapOf(string indexXml) =>
        LidlParser.SitemapLocations(indexXml)
            .FirstOrDefault(u => Path.GetFileName(u.AbsolutePath).StartsWith("product_sitemap", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Reads the product sitemap (one request) and keeps every page it lists as a catalog row. A product the catalog has not got is
    /// created from its slug with no price; one it has is only marked seen, so a tile's real name, size and price are never
    /// replaced by a slug. <paramref name="listed"/> receives every product number the sitemap named. A sitemap that cannot be read
    /// leaves the sweep incomplete (nothing is delisted); a refusal ends it.
    /// </summary>
    private async Task<ProductList> ReadProductListAsync(Uri? sitemap, HashSet<string> listed, CancellationToken ct)
    {
        if (sitemap is null)
        {
            return new ProductList(false, "The Lidl sitemap index lists no product sitemap.");
        }

        var result = await fetcher.GetAsync(sitemap, ct);
        if (result.Status == FetchStatus.Blocked)
        {
            return new ProductList(true, $"{result.Detail}. basket does not try to get around a block.");
        }

        if (result.Status != FetchStatus.Ok)
        {
            return new ProductList(false, $"The Lidl product sitemap was not read ({result.Detail ?? "no detail"}).");
        }

        var items = LidlParser.ParseSitemapProducts(result.Body!);
        if (items.Count == 0)
        {
            return new ProductList(false, "The Lidl product sitemap lists no products.");
        }

        var now = clock.GetUtcNow();
        var known = new HashSet<string>(
            await db.StoreProducts.Where(p => p.Store == Store.Lidl).Select(p => p.ExternalId).ToListAsync(ct), StringComparer.Ordinal);
        var fresh = new List<CatalogReading>();
        foreach (var item in items)
        {
            listed.Add(item.ExternalId!);
            if (!known.Contains(item.ExternalId!) && CatalogReading.TryCreate(Store.Lidl, item, out var reading, out _))
            {
                fresh.Add(reading!);
            }
        }

        foreach (var batch in fresh.Chunk(500))
        {
            await recorder.RecordAsync(Store.Lidl, batch, now, ct);
            await db.SaveChangesAsync(ct);
        }

        var existing = listed.Where(known.Contains).ToList();
        foreach (var batch in existing.Chunk(1000))
        {
            await db.StoreProducts
                .Where(p => p.Store == Store.Lidl && batch.Contains(p.ExternalId))
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.LastSeenAt, now).SetProperty(p => p.DiscontinuedAt, (DateTimeOffset?)null), ct);
        }

        log.LogInformation("Lidl catalog sweep: {New} new products from the product sitemap, {Listed} listed", fresh.Count, items.Count);
        return new ProductList(false, null);
    }

    /// <summary>
    /// Opens product pages, at most the nightly cap, and records what each states. A product linked to a shelf product that still
    /// lacks a barcode, photo or category comes first (its page is the only source for a product the listing tiles never showed);
    /// the rest of the cap goes to tile products with no stored barcode. Each group is read from a place that moves on by the cap
    /// every UTC day, so pages that never give what is missing cannot take the whole cap every night. A page that is gone, down or
    /// without a valid GTIN is skipped and tried again on a later night; a refusal ends it.
    /// </summary>
    private async Task ReadProductPagesAsync(Dictionary<string, CatalogReading> readings, CancellationToken ct)
    {
        var cap = Math.Max(options.Value.LidlBarcodePagesPerNight, 0);
        if (cap == 0)
        {
            return;
        }

        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).DayNumber;
        List<string> Rotate(List<string> ids)
        {
            var first = ids.Count == 0 ? 0 : (int)(day * (long)cap % ids.Count);
            return ids.Skip(first).Concat(ids.Take(first)).ToList();
        }

        var linked = Rotate(await db.StoreProducts
            .Where(p => p.Store == Store.Lidl && p.DiscontinuedAt == null && (p.Barcode == null || p.ImageUrl == null || p.Category == null)
                && db.StoreListings.Any(l => l.StoreProductId == p.Id))
            .OrderBy(p => p.ExternalId)
            .Select(p => p.ExternalId)
            .ToListAsync(ct));
        var ids = readings.Keys.ToList();
        var tiled = Rotate(await db.StoreProducts
            .Where(p => p.Store == Store.Lidl && p.Barcode == null && ids.Contains(p.ExternalId))
            .OrderBy(p => p.ExternalId)
            .Select(p => p.ExternalId)
            .ToListAsync(ct));
        var wanted = linked.Concat(tiled.Except(linked)).Take(cap).ToList();
        if (wanted.Count == 0)
        {
            return;
        }

        var found = 0;
        var opened = 0;
        foreach (var id in wanted)
        {
            var stored = await db.StoreProducts.AsNoTracking().SingleAsync(p => p.Store == Store.Lidl && p.ExternalId == id, ct);
            var page = await fetcher.GetAsync(new Uri(stored.Url), ct);
            opened++;
            if (page.Status == FetchStatus.Blocked)
            {
                log.LogWarning("Lidl refused a product page while the product pages were read: {Detail}", page.Detail);
                break;
            }

            if (page.Status != FetchStatus.Ok)
            {
                continue;
            }

            var read = LidlParser.ParseProductPage(page.Body!, id, stored.Url);
            if (read.Barcode is null && read.ImageUrl is null && read.Category is null && read.Price is null)
            {
                continue;
            }

            if (await BuildReadingAsync(stored, read, readings.GetValueOrDefault(id), ct) is { } reading)
            {
                await recorder.RecordAsync(Store.Lidl, [reading], clock.GetUtcNow(), ct);
                await db.SaveChangesAsync(ct);
                found++;
            }
        }

        log.LogInformation("Lidl catalog sweep: {Found} product pages recorded of {Opened} opened", found, opened);
    }

    /// <summary>
    /// The reading a product page gives for a stored product. What the row already holds wins where the page says nothing: a tile's
    /// name, size and price stay, and only a name made from the slug is replaced by the page's. A price the page states is used only
    /// when the row has none, so an offer's was price, card price and dates are never wiped by a page that carries a plain one.
    /// </summary>
    private async Task<CatalogReading?> BuildReadingAsync(StoreProduct stored, CatalogItem read, CatalogReading? fromTile, CancellationToken ct)
    {
        var latest = await db.StoreProductPrices
            .Where(x => x.StoreProductId == stored.Id)
            .OrderByDescending(x => x.ObservedOn)
            .FirstOrDefaultAsync(ct);
        var slugName = LidlParser.NameFromSlug(new Uri(stored.Url).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1) ?? string.Empty);
        var useCurrentPrice = latest is { Price: not null } or { LoyaltyPrice: not null };
        var item = new CatalogItem(
            stored.ExternalId,
            stored.Url,
            stored.Name == slugName ? read.Name ?? stored.Name : stored.Name,
            Brand: stored.Brand ?? read.Brand,
            SizeText: stored.SizeText,
            UnitPrice: stored.UnitPrice,
            UnitPriceBasis: stored.UnitPriceBasis,
            Barcode: read.Barcode ?? stored.Barcode,
            Category: stored.Category ?? read.Category,
            ImageUrl: stored.ImageUrl ?? read.ImageUrl,
            Price: useCurrentPrice ? latest!.Price : read.Price,
            WasPrice: useCurrentPrice ? latest!.WasPrice : null,
            LoyaltyPrice: useCurrentPrice ? latest!.LoyaltyPrice : null,
            LoyaltyScheme: useCurrentPrice ? latest!.LoyaltyScheme : null,
            PromoText: useCurrentPrice ? latest!.PromoText : null,
            ValidFrom: useCurrentPrice ? latest!.ValidFrom : null,
            ValidUntil: useCurrentPrice ? latest!.ValidUntil : null,
            InStock: latest?.InStock ?? true);
        return CatalogReading.TryCreate(Store.Lidl, item, out var reading, out _) ? reading : null;
    }

    private async Task RecordRunAsync(DateTimeOffset started, PullOutcome outcome, int seen, string message, CancellationToken ct)
    {
        db.PricePullRuns.Add(new PricePullRun
        {
            Id = Guid.NewGuid(),
            Store = Store.Lidl,
            StartedAt = started,
            FinishedAt = clock.GetUtcNow(),
            Outcome = outcome,
            Kind = RunKind.Sweep,
            Read = seen,
            Message = PriceRecorder.Truncate(message, 500),
        });
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// The nightly Lidl catalog job. Separate from <see cref="PricePullJob"/> because that reads the shelf's listings and this the
/// shop's range; a sweep that fails leaves the price pull alone.
/// </summary>
public sealed class LidlCatalogJob(IServiceScopeFactory scopes, TimeProvider clock, ILogger<LidlCatalogJob> log)
{
    public const string Id = "lidl-catalog-sweep";

    [AutomaticRetry(Attempts = 0)]
    [DisableConcurrentExecution(timeoutInSeconds: 3600)]
    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<LidlCatalogSweep>().RunAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "The Lidl catalog sweep failed");
            await RecordFailureAsync(ex.Message, ct);
        }
    }

    private async Task RecordFailureAsync(string message, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = clock.GetUtcNow();
            db.PricePullRuns.Add(new PricePullRun
            {
                Id = Guid.NewGuid(),
                Store = Store.Lidl,
                StartedAt = now,
                FinishedAt = now,
                Outcome = PullOutcome.Failed,
                Kind = RunKind.Sweep,
                Message = PriceRecorder.Truncate($"Unexpected error in the catalog sweep: {message}", 500),
            });
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Could not record the failed Lidl catalog sweep");
        }
    }

    /// <summary>Half an hour after the price pull, so the two never share the shop's politeness gap.</summary>
    public static void Schedule(IRecurringJobManager jobs) =>
        jobs.AddOrUpdate<LidlCatalogJob>(
            Id,
            job => job.RunAsync(CancellationToken.None),
            "30 3 * * *",
            new RecurringJobOptions { TimeZone = RegionRegistry.Active.TimeZone });
}
