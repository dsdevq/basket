using System.Text.Json;
using System.Text.Json.Serialization;
using Basket.Api.Auth;
using Basket.Api.Data;
using Basket.Api.Lists;
using Basket.Api.Prices;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Basket.Api.Matching;

/// <summary>One catalogue row worth a decision: what a person would look at to say it is the same thing.</summary>
public sealed record MapCatalogueRow(Guid Catalogue, string Name, string? Size, decimal? Price, string? Category, bool Photo, int? Score);

/// <summary>A proposal the matcher or fleet already made, with the catalogue row it points at when the catalogue has it.</summary>
public sealed record MapSuggestion(Guid? Catalogue, string Url, string? Title, string Basis, int Score);

public sealed record MapShop(string Shop, string? Linked, bool LinkedByBasket, bool Confirmed, IReadOnlyList<MapSuggestion> Suggestions, IReadOnlyList<MapCatalogueRow> Candidates);

public sealed record MapProduct(Guid Product, string Name, int Trips, bool Usual, IReadOnlyList<MapShop> Shops);

public sealed record MapExport(string Schema, long GeneratedEpoch, IReadOnlyList<MapProduct> Products);

/// <summary>One line of a decisions file. <see cref="Confidence"/> is <c>sure</c> or <c>unsure</c>; both are applied.</summary>
public sealed record MapDecision(Guid Product, string Shop, Guid Catalogue, string Confidence);

public sealed record MapDecisions(IReadOnlyList<MapDecision> Decisions);

public sealed record MapSkip(Guid Product, string Shop, string Reason);

public sealed record MapApplied(string Schema, Guid Run, int Linked, IReadOnlyList<MapSkip> Skipped);

/// <summary>
/// The container commands for the crew's mapping (docs/decisions.md "The crew links matches"): <c>map-products export</c> lists every Shelf
/// product with what a decision needs, <c>map-products apply FILE</c> (<c>-</c> reads standard input, the way into the read-only container) links the decided pairs as one run, and <c>map-products undo RUN</c>
/// takes that run back. Like <c>fleet-queue</c> they run before the web host exists and speak JSON on stdout; export's database
/// session is read-only. Apply and undo write only through <see cref="CrewLinks"/>.
/// </summary>
public static class MapProducts
{
    public const string Command = "map-products";

    public const string ExportSchema = "basket-map-products.v1";

    /// <summary>Catalogue rows listed per product and shop: enough to choose from, few enough to read 450 products at once.</summary>
    public const int MaxCandidates = 8;

    private const string Usage = "usage: map-products export | map-products apply DECISIONS-FILE-OR-DASH | map-products undo RUN-ID";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static async Task<int> RunAsync(string[] args, IConfiguration configuration, TextWriter stdout, TextWriter stderr, CancellationToken ct = default, TextReader? stdin = null)
    {
        try
        {
            var connectionString = configuration.GetConnectionString("Default") ?? throw new InvalidOperationException("ConnectionStrings:Default is not set");
            switch (args)
            {
                case ["export"]:
                    // A read-only session: whatever export does, the database refuses a write.
                    await using (var scope = Open(new NpgsqlConnectionStringBuilder(connectionString) { Options = "-c default_transaction_read_only=on" }.ConnectionString, out var readDb))
                    {
                        await stdout.WriteLineAsync(JsonSerializer.Serialize(await ExportAsync(readDb, DateTimeOffset.UtcNow, ct), Json));
                    }

                    return 0;
                case ["apply", var file]:
                    var decisions = JsonSerializer.Deserialize<MapDecisions>(file == "-" ? await (stdin ?? Console.In).ReadToEndAsync(ct) : await File.ReadAllTextAsync(file, ct), Json) ?? throw new ArgumentException("the decisions file is empty");
                    await using (var scope = Open(connectionString, out var db))
                    {
                        await stdout.WriteLineAsync(JsonSerializer.Serialize(await ApplyAsync(db, decisions, Guid.NewGuid(), DateTimeOffset.UtcNow, ct), Json));
                    }

                    return 0;
                case ["undo", var id] when Guid.TryParse(id, out var run):
                    await using (var scope = Open(connectionString, out var db))
                    {
                        await stdout.WriteLineAsync($"{await CrewLinks.UndoAsync(db, run, ct)} links removed");
                    }

                    return 0;
                default:
                    throw new ArgumentException(Usage);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await stderr.WriteLineAsync($"{Command}: {ex.GetType().Name}: {ex.Message.ReplaceLineEndings(" ")}");
            return 1;
        }
    }

    /// <summary>The context's model reads Identity's schema version from the service provider, as the app registers it (Auth/AuthSetup.cs).</summary>
    private static AsyncServiceScope Open(string connectionString, out AppDbContext db)
    {
        var services = new ServiceCollection()
            .Configure<IdentityOptions>(options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version3)
            .AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString))
            .BuildServiceProvider();
        var scope = services.CreateAsyncScope();
        db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return scope;
    }

    /// <summary>Every Shelf product, most bought first, with its state and suggestions in each listed shop and the catalogue rows worth a look.</summary>
    public static async Task<MapExport> ExportAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var habits = (await HabitEndpoints.LoadAsync(db, ct)).ToDictionary(h => h.ProductId);
        var products = await db.Products.AsNoTracking().ToListAsync(ct);
        var listings = (await db.StoreListings.AsNoTracking().ToListAsync(ct)).ToLookup(l => l.ProductId);
        var open = (await db.MatchCandidates.AsNoTracking().Where(c => c.Status == CandidateStatus.Proposed).ToListAsync(ct)).ToLookup(c => c.ProductId);
        var aliases = await ProductAliases.TextsAsync(db, null, ct);
        var linkedIds = listings.SelectMany(g => g).Where(l => l.ConfirmedAt != null && l.StoreProductId != null).Select(l => l.StoreProductId!.Value).ToList();
        var linked = await db.StoreProducts.AsNoTracking().Where(p => linkedIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        var rowsByUrl = new Dictionary<(Store, string), Guid>();
        var rejected = (await db.MatchCandidates.AsNoTracking().Where(c => c.Status == CandidateStatus.Rejected).Select(c => new { c.ProductId, c.Store, c.Url }).ToListAsync(ct))
            .ToLookup(c => (c.ProductId, c.Store), c => c.Url);

        var result = new List<MapProduct>();
        foreach (var product in products.OrderByDescending(p => habits.TryGetValue(p.Id, out var h) ? h.BoughtIn : 0).ThenBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.Id))
        {
            var own = listings[product.Id].ToList();
            var names = ProductAliases.FactsWithAliases(ServerCandidates.FactsOf(product, own, linked), aliases[product.Id]);
            var shops = new List<MapShop>();
            foreach (var store in Stores.Listed)
            {
                var listing = own.FirstOrDefault(l => l.Store == store);
                var suggestions = new List<MapSuggestion>();
                foreach (var c in open[product.Id].Where(c => c.Store == store).OrderByDescending(c => c.Score).ThenBy(c => c.Url, StringComparer.Ordinal))
                {
                    if (!rowsByUrl.TryGetValue((store, c.Url), out var id))
                    {
                        id = await db.StoreProducts.AsNoTracking().Where(p => p.Store == store && p.Url == c.Url).Select(p => p.Id).FirstOrDefaultAsync(ct);
                        rowsByUrl[(store, c.Url)] = id;
                    }

                    suggestions.Add(new MapSuggestion(id == Guid.Empty ? null : id, c.Url, c.Title, c.Basis, c.Score));
                }

                var candidates = listing is null ? await CandidatesAsync(db, store, names, rejected[(product.Id, store)].ToHashSet(StringComparer.Ordinal), ct) : [];
                shops.Add(new MapShop(store.Slug(), listing?.Url, listing?.LinkedByBasketAt is not null, listing?.ConfirmedAt is not null, suggestions, candidates));
            }

            habits.TryGetValue(product.Id, out var habit);
            result.Add(new MapProduct(product.Id, product.Name, habit?.BoughtIn ?? 0, habit?.Usual ?? false, shops));
        }

        return new MapExport(ExportSchema, now.ToUnixTimeSeconds(), result);
    }

    /// <summary>
    /// The catalogue rows worth comparing (by barcode, size, and the receipt-name words), the ones the matcher accepts first and best,
    /// then the rest in the full-text rank order, at most <see cref="MaxCandidates"/>.
    /// </summary>
    private static async Task<IReadOnlyList<MapCatalogueRow>> CandidatesAsync(AppDbContext db, Store store, IReadOnlyList<ProductFacts> names, IReadOnlySet<string> rejected, CancellationToken ct)
    {
        var rows = new Dictionary<Guid, StoreProduct>();
        foreach (var name in names)
        {
            foreach (var row in await CatalogRows.NarrowAsync(db, store, name, ct))
            {
                rows.TryAdd(row.Id, row);
            }

            foreach (var row in await CatalogRows.NarrowByWordsAsync(db, store, name, ct))
            {
                rows.TryAdd(row.Id, row);
            }
        }

        // As the matcher does, leave out a page a person turned down (an Unlinked crew link included), so it takes no slot and is never picked again.
        var scored = rows.Values
            .Where(row => !Stores.TryNormalizeProductUrl(store, row.Url, out var page) || !rejected.Contains(page.ToString()))
            .Select((row, order) => (Row: row, Order: order, Verdict: CandidateMatcher.EvaluateAny(names, new CandidateFacts(CatalogRows.TitleOf(row), row.Barcode, row.Category, CatalogRows.SizeOf(row)), receiptNames: true)))
            .OrderByDescending(r => r.Verdict?.Score ?? -1).ThenBy(r => r.Order)
            .Take(MaxCandidates)
            .ToList();
        var ids = scored.Select(s => s.Row.Id).ToList();
        var prices = await db.StoreProductPrices.AsNoTracking()
            .Where(p => ids.Contains(p.StoreProductId))
            .ToListAsync(ct);
        var latest = prices.GroupBy(p => p.StoreProductId).ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.ObservedOn).First());
        return scored.Select(s => new MapCatalogueRow(
            s.Row.Id,
            CatalogRows.TitleOf(s.Row),
            s.Row.SizeText,
            latest.TryGetValue(s.Row.Id, out var price) ? price.Price : null,
            s.Row.Category,
            !string.IsNullOrEmpty(s.Row.ImageUrl),
            s.Verdict?.Score)).ToList();
    }

    /// <summary>Links each decided pair that is still open, as one run, and says why each other one was skipped.</summary>
    public static async Task<MapApplied> ApplyAsync(AppDbContext db, MapDecisions file, Guid run, DateTimeOffset now, CancellationToken ct)
    {
        var prices = new PriceRecorder(db);
        var skipped = new List<MapSkip>();
        var linked = 0;
        foreach (var d in file.Decisions ?? [])
        {
            string? reason = null;
            if (d.Confidence is not ("sure" or "unsure"))
            {
                reason = "confidence_invalid";
            }
            else if (!Stores.TryParseListed(d.Shop, out var store))
            {
                reason = "unknown_shop";
            }
            else if (!await db.Products.AnyAsync(p => p.Id == d.Product, ct))
            {
                reason = "unknown_product";
            }
            else if (await db.StoreProducts.SingleOrDefaultAsync(p => p.Id == d.Catalogue && p.Store == store, ct) is not { } row)
            {
                reason = "unknown_catalogue_row";
            }
            else
            {
                reason = (await CrewLinks.LinkAsync(db, prices, d.Product, row, run, now, ct)) switch
                {
                    CrewLinkOutcome.Linked => null,
                    CrewLinkOutcome.CatalogueRowGone => "catalogue_row_gone",
                    CrewLinkOutcome.AlreadyLinked => "already_linked",
                    CrewLinkOutcome.Rejected => "rejected",
                    _ => "unknown_shop",
                };
            }

            if (reason is null)
            {
                try
                {
                    await db.SaveChangesAsync(ct);
                    linked++;
                    continue;
                }
                catch (DbUpdateException)
                {
                    db.ChangeTracker.Clear();
                    reason = "conflict";
                }
            }

            skipped.Add(new MapSkip(d.Product, d.Shop, reason));
        }

        return new MapApplied("basket-map-apply.v1", run, linked, skipped);
    }
}
