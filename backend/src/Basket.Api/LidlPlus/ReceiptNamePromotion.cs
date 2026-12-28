using Basket.Api.Data;
using Basket.Api.Prices;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.LidlPlus;

/// <param name="RunId">The pass's id for <see cref="ReceiptNamePromotion.UndoAsync"/>; null when nothing was recorded.</param>
public sealed record ReceiptLinkResult(Guid? RunId, int ProductsCreated, int LinesLinked)
{
    public static readonly ReceiptLinkResult None = new(null, 0, 0);
}

/// <summary>What one name cost on a receipt pulled tonight, so a product made from it starts with its last paid price.</summary>
public readonly record struct PaidLine(DateTimeOffset At, decimal Price);

/// <summary>
/// Makes shelf products out of receipt names. A name that matches no product stays plain text on its trip until it has been on
/// <see cref="TripsToBecomeProduct"/> trips; then it becomes a product and every earlier plain-text line of that name is linked to it.
/// Each pass records the lines it linked (<see cref="ReceiptLinkedLine"/>), so <see cref="UndoAsync"/> sets exactly those back to null.
/// </summary>
public sealed class ReceiptNamePromotion(AppDbContext db, TimeProvider clock)
{
    public const int TripsToBecomeProduct = 2;

    /// <param name="boughtNow">The names on the receipts pulled now, with their paid lines. After the first pass only these names are looked at.</param>
    public async Task<ReceiptLinkResult> PromoteAsync(
        Guid owner,
        IReadOnlyDictionary<string, List<PaidLine>> boughtNow,
        CancellationToken ct)
    {
        var firstPass = !await db.ReceiptLinkRuns.AnyAsync(ct);
        var scope = new HashSet<string>(boughtNow.Keys, StringComparer.OrdinalIgnoreCase);
        if (!firstPass && scope.Count == 0)
        {
            return ReceiptLinkResult.None;
        }

        var plain = (await (
                from item in db.TripItems
                join trip in db.Trips on item.TripId equals trip.Id
                where trip.Source == TripSources.LidlPlus && item.ProductId == null
                select new { item.Id, item.TripId, item.Text })
            .ToListAsync(ct))
            .Where(l => firstPass || scope.Contains(l.Text))
            .GroupBy(l => l.Text, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Lines: g.ToList(), Trips: g.Select(l => l.TripId).Distinct().Count()))
            .OrderByDescending(g => g.Trips)
            .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var products = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var product in await db.Products.AsNoTracking().OrderBy(p => p.AddedAt).ThenBy(p => p.Id).Select(p => new { p.Id, p.Name }).ToListAsync(ct))
        {
            products.TryAdd(product.Name, product.Id);
        }

        var room = ProductEndpoints.MaxProducts - await db.Products.CountAsync(ct);
        var run = new ReceiptLinkRun { Id = Guid.NewGuid(), RanAt = clock.GetUtcNow() };
        var now = clock.GetUtcNow();
        var created = 0;
        var linked = 0;
        foreach (var (name, lines, trips) in plain)
        {
            if (!products.TryGetValue(name, out var productId))
            {
                if (trips < TripsToBecomeProduct || room <= 0)
                {
                    continue;
                }

                productId = Guid.NewGuid();
                db.Products.Add(new Product { Id = productId, Name = name, AddedAt = now, AddedByUserId = owner });
                products[name] = productId;
                room--;
                created++;
                AddPaidPrices(productId, boughtNow.GetValueOrDefault(name));
            }

            var ids = lines.Select(l => l.Id).ToList();
            foreach (var item in await db.TripItems.Where(i => ids.Contains(i.Id)).ToListAsync(ct))
            {
                item.ProductId = productId;
                item.Store = Store.Lidl;
                db.ReceiptLinkedLines.Add(new ReceiptLinkedLine { TripItemId = item.Id, RunId = run.Id, ProductId = productId });
                linked++;
            }
        }

        if (!firstPass && linked == 0)
        {
            return ReceiptLinkResult.None;
        }

        run.ProductsCreated = created;
        run.LinesLinked = linked;
        db.ReceiptLinkRuns.Add(run);
        await db.SaveChangesAsync(ct);
        return new ReceiptLinkResult(run.Id, created, linked);
    }

    /// <summary>
    /// Sets the lines a pass linked back to plain text (no product, no shop), only where the line still points at the product the
    /// pass gave it. The products the pass made stay on the shelf; the person deletes them there. Returns how many lines were reset.
    /// </summary>
    public async Task<int> UndoAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.ReceiptLinkRuns.FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null || run.UndoneAt is not null)
        {
            return 0;
        }

        var links = await db.ReceiptLinkedLines.Where(l => l.RunId == runId).ToListAsync(ct);
        var ids = links.Select(l => l.TripItemId).ToList();
        var byId = links.ToDictionary(l => l.TripItemId);
        var reset = 0;
        foreach (var item in await db.TripItems.Where(i => ids.Contains(i.Id)).ToListAsync(ct))
        {
            if (item.ProductId == byId[item.Id].ProductId)
            {
                item.ProductId = null;
                item.Store = null;
                reset++;
            }
        }

        db.ReceiptLinkedLines.RemoveRange(links);
        run.UndoneAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return reset;
    }

    private void AddPaidPrices(Guid productId, List<PaidLine>? paid)
    {
        foreach (var day in (paid ?? []).GroupBy(p => PriceRecorder.DublinDay(p.At)))
        {
            var last = day.MaxBy(p => p.At);
            db.PaidPrices.Add(new PaidPrice { Id = Guid.NewGuid(), ProductId = productId, Store = Store.Lidl, PaidOn = day.Key, Price = last.Price, PaidAt = last.At });
        }
    }
}
