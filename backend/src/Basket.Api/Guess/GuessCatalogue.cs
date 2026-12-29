using Basket.Api.Data;
using Basket.Api.Prices;
using Basket.Api.Prices.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Guess;

/// <summary>The catalogue a guess reads: the existing catalogue search, the region's main shop first and then its other shops.</summary>
public sealed class GuessCatalogue(AppDbContext db, TimeProvider clock) : IGuessCatalogue
{
    /// <summary>Most rows one shop adds to a search answer: enough to choose from, few enough to keep the model's reading short.</summary>
    public const int PerShop = 6;

    public async Task<IReadOnlyList<GuessHit>> SearchAsync(string query, CancellationToken ct)
    {
        var tokens = CatalogEndpoints.Words(query);
        if (tokens.Count == 0)
        {
            return [];
        }

        var rows = new List<StoreProduct>();
        foreach (var shop in RegionRegistry.Active.Shops)
        {
            rows.AddRange(await CatalogEndpoints.FindRowsAsync(db, tokens, shop.Store, PerShop, ct));
        }

        var prices = await CatalogEndpoints.LatestPricesAsync(db, rows.Select(r => r.Id).ToList(), ct);
        var today = RegionRegistry.Active.DayOf(clock.GetUtcNow());
        return rows.Select(r => new GuessHit(r.Id, r.Store.Slug(), r.Name, r.Brand, r.SizeText, BestPrice(prices.GetValueOrDefault(r.Id), today))).ToList();
    }

    public async Task<GuessDetail?> ReadAsync(Guid id, CancellationToken ct)
    {
        var row = await db.StoreProducts.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id && p.DiscontinuedAt == null && Stores.Listed.Contains(p.Store), ct);
        if (row is null)
        {
            return null;
        }

        var price = (await CatalogEndpoints.LatestPricesAsync(db, [id], ct)).GetValueOrDefault(id);
        return new GuessDetail(row.Id, row.Store.Slug(), row.Name, row.Brand, row.SizeText, BestPrice(price, RegionRegistry.Active.DayOf(clock.GetUtcNow())), row.UnitPrice, row.UnitPriceBasis, row.Category);
    }

    private static decimal? BestPrice(StoreProductPrice? price, DateOnly today) => price is null ? null : CatalogEndpoints.ToPrice(price, today).Best;
}
