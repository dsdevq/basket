using Basket.Api.Data;
using Basket.Api.Prices;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Basket.Api.LidlPlus;

/// <param name="RunId">The pass's id for <see cref="ReceiptNamePromotion.UndoAsync"/>; null when nothing was recorded.</param>
public sealed record ReceiptLinkResult(Guid? RunId, int ProductsCreated, int LinesLinked)
{
    public static readonly ReceiptLinkResult None = new(null, 0, 0);
}

/// <param name="LinesReset">Trip lines set back to plain text.</param>
/// <param name="ProductsDeleted">Products the pass made that were taken off the shelf.</param>
public sealed record ReceiptUndoResult(int LinesReset, int ProductsDeleted);

/// <summary>What one name cost on a receipt pulled tonight, so a product made from it starts with its last paid price.</summary>
public readonly record struct PaidLine(DateTimeOffset At, decimal Price, bool IsWeight);

/// <summary>
/// Makes shelf products out of receipt names. A name that matches no product stays plain text on its trip until it has been on
/// <see cref="TripsToBecomeProduct"/> trips; then it becomes a product and every earlier plain-text line of that name is linked to it.
/// Each pass records the lines it linked (<see cref="ReceiptLinkedLine"/>) and the products it made (<see cref="ReceiptLinkedProduct"/>), so <see cref="UndoAsync"/> sets exactly those lines back to null and removes exactly those products.
/// </summary>
public sealed class ReceiptNamePromotion(AppDbContext db, TimeProvider clock)
{
    public const int TripsToBecomeProduct = 2;

    public const string UndoCommand = "undo-receipt-links";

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
                select new { item.Id, item.TripId, item.Text, item.BoughtStore })
            .ToListAsync(ct))
            .Where(l => firstPass || scope.Contains(l.Text))
            .GroupBy(l => l.Text, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Lines: g.ToList(), Trips: g.Select(l => l.TripId).Distinct().Count(), Printed: g.Any(l => l.BoughtStore is null)))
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
        foreach (var (name, lines, trips, printed) in plain)
        {
            if (!products.TryGetValue(name, out var productId))
            {
                if (!printed || name.Length > Product.MaxNameLength || trips < TripsToBecomeProduct || room <= 0)
                {
                    continue;
                }

                productId = Guid.NewGuid();
                db.Products.Add(new Product { Id = productId, Name = name, AddedAt = now, AddedByUserId = owner });
                db.ReceiptLinkedProducts.Add(new ReceiptLinkedProduct { ProductId = productId, RunId = run.Id });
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
    /// pass gave it, and takes the products the pass made off the shelf. Deleting a product removes what hangs on it: its paid prices,
    /// aliases and store pages go, and a list or trip line that used it turns back to text. Zero and zero when the run is unknown or
    /// already undone.
    /// </summary>
    public async Task<ReceiptUndoResult> UndoAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.ReceiptLinkRuns.FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null || run.UndoneAt is not null)
        {
            return new ReceiptUndoResult(0, 0);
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
        var madeIds = await db.ReceiptLinkedProducts.Where(m => m.RunId == runId).Select(m => m.ProductId).ToListAsync(ct);
        var made = await db.Products.Where(p => madeIds.Contains(p.Id)).ToListAsync(ct);
        db.Products.RemoveRange(made);
        run.UndoneAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return new ReceiptUndoResult(reset, made.Count);
    }

    /// <summary>
    /// <c>undo-receipt-links RUN-ID</c> (<c>dotnet Basket.Api.dll undo-receipt-links RUN-ID</c>): undoes one pass on the database in
    /// the app's connection string and prints how many lines it reset and products it deleted. Starts no web host and no migration. Exit code 1 and one line on
    /// stderr when the id is not a run id or the database cannot be reached; 0 and "0 lines reset, 0 products deleted" for a run already undone or not found.
    /// </summary>
    public static async Task<int> RunUndoAsync(string[] args, IConfiguration configuration, TextWriter stdout, TextWriter stderr, CancellationToken ct = default)
    {
        try
        {
            if (args is not [var id] || !Guid.TryParse(id, out var runId))
            {
                throw new ArgumentException("usage: undo-receipt-links RUN-ID");
            }

            var connectionString = configuration.GetConnectionString("Default") ?? throw new InvalidOperationException("ConnectionStrings:Default is not set");
            // The context's model reads Identity's schema version from the service provider, as the app registers it (Auth/AuthSetup.cs).
            await using var services = new ServiceCollection()
                .Configure<IdentityOptions>(options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version3)
                .AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString))
                .BuildServiceProvider();
            await using var scope = services.CreateAsyncScope();
            var promotion = new ReceiptNamePromotion(scope.ServiceProvider.GetRequiredService<AppDbContext>(), TimeProvider.System);
            var undone = await promotion.UndoAsync(runId, ct);
            await stdout.WriteLineAsync($"{undone.LinesReset} lines reset, {undone.ProductsDeleted} products deleted");
            return 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await stderr.WriteLineAsync($"{UndoCommand}: {ex.GetType().Name}: {ex.Message.ReplaceLineEndings(" ")}");
            return 1;
        }
    }

    private void AddPaidPrices(Guid productId, List<PaidLine>? paid)
    {
        foreach (var day in (paid ?? []).GroupBy(p => RegionRegistry.Active.DayOf(p.At)))
        {
            // Scan order is the receipt's order, so of equal times the last scan stays: the import's rule for a line scanned twice.
            var last = day.OrderBy(p => p.At).Last();
            db.PaidPrices.Add(new PaidPrice { Id = Guid.NewGuid(), ProductId = productId, Store = Store.Lidl, PaidOn = day.Key, Price = last.Price, IsWeight = last.IsWeight, PaidAt = last.At });
        }
    }
}
