using Basket.Api.Data;
using Basket.Api.Lists;
using Basket.Api.Prices;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Basket.Api.LidlPlus;

public enum ReceiptImportOutcome
{
    /// <summary>Every receipt that could be read is filed (there may have been none).</summary>
    Done,

    NotConnected,

    /// <summary>Lidl refused the saved token, or it cannot be read; the owner has to paste a new one.</summary>
    NeedsNewToken,

    /// <summary>Lidl could not be reached or stopped answering; what was filed before that stays, the rest waits for the next pull.</summary>
    Unavailable,

    /// <summary>There is no owner to record the new products against.</summary>
    NoOwner,
}

/// <param name="Receipts">Receipts filed as trips by this pull.</param>
/// <param name="Products">Products added to the shelf by this pull, from names now bought on two trips.</param>
/// <param name="Skipped">Receipts Lidl refused or basket could not read, left for the next pull. They do not use up the pull's limit.</param>
/// <param name="Waiting">New receipts left unopened because the pull's limit was reached or Lidl stopped answering; the next pull takes them.</param>
public sealed record ReceiptImportResult(ReceiptImportOutcome Outcome, int Receipts, int Products, int Skipped, int Waiting)
{
    public static ReceiptImportResult Stopped(ReceiptImportOutcome outcome) => new(outcome, 0, 0, 0, 0);
}

/// <summary>
/// Pulls the household's Lidl Plus receipts in, the way the receipts list of the Lidl Plus app shows them: each receipt becomes a
/// closed trip on the day it was printed, with its lines. A line is matched to a product by its name, letter case aside; a name with
/// no product becomes one once it is on two trips (<see cref="ReceiptNamePromotion"/>). The price paid for each product is kept with its day (the plan and the Prices page
/// read the latest). A receipt that is already filed is never opened again, so a pull can run any number of times.
/// </summary>
public sealed partial class LidlReceiptImport(
    AppDbContext db,
    LidlPlusConnectionService connection,
    ILidlPlusTickets tickets,
    ReceiptNamePromotion promotion,
    IOptions<LidlPlusOptions> options,
    ILogger<LidlReceiptImport> log)
{
    // One household, one app instance: a pull that finds another running waits for it and then finds its receipts filed.
    private static readonly SemaphoreSlim Pulling = new(1, 1);

    public async Task<ReceiptImportResult> PullAsync(CancellationToken ct)
    {
        await Pulling.WaitAsync(ct);
        try
        {
            return await PullCoreAsync(ct);
        }
        finally
        {
            Pulling.Release();
        }
    }

    private async Task<ReceiptImportResult> PullCoreAsync(CancellationToken ct)
    {
        var settings = options.Value;
        var access = await connection.AccessAsync(ct);
        switch (access.State)
        {
            case LidlPlusState.NotConnected:
                return ReceiptImportResult.Stopped(ReceiptImportOutcome.NotConnected);
            case LidlPlusState.NeedsNewToken or LidlPlusState.Unreadable:
                return ReceiptImportResult.Stopped(ReceiptImportOutcome.NeedsNewToken);
        }

        if (access.AccessToken is not { } accessToken)
        {
            return ReceiptImportResult.Stopped(ReceiptImportOutcome.Unavailable);
        }

        if (await ProductEndpoints.OwnerIdAsync(db, ct) is not { } owner)
        {
            return ReceiptImportResult.Stopped(ReceiptImportOutcome.NoOwner);
        }

        var filed = (await db.Trips.AsNoTracking()
                .Where(t => t.Source == TripSources.LidlPlus && t.ExternalId != null)
                .Select(t => t.ExternalId!)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);

        // The list is newest first. Every page is read (a page of filed receipts says nothing about the older ones, which a
        // capped earlier pull may have left); only receipts not yet filed are opened, until the limit of readable ones is reached.
        var pending = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var page = 1; page <= settings.MaxReceiptPages; page++)
        {
            var list = await tickets.ListAsync(accessToken, page, ct);
            if (list.Outcome != LidlTicketsOutcome.Ok)
            {
                log.LogWarning("Lidl Plus receipts list page {Page} could not be read; nothing more is pulled this time", page);
                return await FileAsync(pending, ReceiptImportOutcome.Unavailable, accessToken, owner, ct);
            }

            if (list.Receipts.Count == 0)
            {
                break;
            }

            pending.AddRange(list.Receipts.Select(r => r.Id).Where(id => !filed.Contains(id) && seen.Add(id)));

            await PauseAsync(ct);
        }

        return await FileAsync(pending, ReceiptImportOutcome.Done, accessToken, owner, ct);
    }

    private async Task<ReceiptImportResult> FileAsync(
        IReadOnlyList<string> pending,
        ReceiptImportOutcome outcome,
        string accessToken,
        Guid owner,
        CancellationToken ct)
    {
        var receipts = new List<LidlReceipt>();
        var skipped = 0;
        var waiting = 0;
        for (var i = 0; i < pending.Count; i++)
        {
            if (receipts.Count >= options.Value.MaxNewReceiptsPerPull)
            {
                waiting = pending.Count - i;
                break;
            }

            await PauseAsync(ct);
            var result = await tickets.GetAsync(accessToken, pending[i], ct);
            if (result.Outcome == LidlTicketsOutcome.Unavailable)
            {
                outcome = ReceiptImportOutcome.Unavailable;
                waiting = pending.Count - i;
                break;
            }

            if (result.Receipt is { } receipt)
            {
                receipts.Add(receipt);
            }
            else
            {
                skipped++;
                log.LogWarning("A Lidl Plus receipt could not be read and was left for the next pull");
            }
        }

        var products = new Dictionary<string, Product>(StringComparer.OrdinalIgnoreCase);
        var unmatched = new Dictionary<string, List<PaidLine>>(StringComparer.OrdinalIgnoreCase);
        foreach (var product in await db.Products.AsNoTracking().OrderBy(p => p.AddedAt).ThenBy(p => p.Id).ToListAsync(ct))
        {
            products.TryAdd(product.Name, product);
        }

        var added = 0;
        foreach (var receipt in receipts)
        {
            var (filedNow, names) = await FileReceiptAsync(receipt, products, ct);
            added += filedNow ? 1 : 0;
            if (filedNow)
            {
                foreach (var (name, paid) in names)
                {
                    unmatched.TryAdd(name, []);
                    unmatched[name].AddRange(paid);
                }
            }
        }

        var promoted = await promotion.PromoteAsync(owner, unmatched, ct);
        var productsAdded = promoted.ProductsCreated;

        log.LogInformation(
            "Lidl Plus receipts: {Outcome}, {Receipts} filed, {Products} products added, {Skipped} unreadable, {Waiting} waiting",
            outcome,
            added,
            productsAdded,
            skipped,
            waiting);
        return new ReceiptImportResult(outcome, added, productsAdded, skipped, waiting);
    }

    /// <summary>
    /// Files one receipt (trip, lines and paid prices) in a single save, so it is there whole or not at all. A save that
    /// loses a race to another pull is looked at again: if that pull filed this receipt its copy stands, if it only took the day's
    /// paid price, the receipt is built again against what is there now. Returns the names of its lines that are no product yet.
    /// </summary>
    private async Task<(bool Filed, Dictionary<string, List<PaidLine>> Unmatched)> FileReceiptAsync(
        LidlReceipt receipt,
        Dictionary<string, Product> products,
        CancellationToken ct)
    {
        var externalId = PriceRecorder.Truncate(receipt.Id, 64);
        for (var attempt = 0; ; attempt++)
        {
            var unmatched = await StageReceiptAsync(receipt, externalId, products, ct);
            try
            {
                await db.SaveChangesAsync(ct);
                return (true, unmatched);
            }
            catch (DbUpdateException ex) when (ListEndpoints.IsUniqueViolation(ex))
            {
                db.ChangeTracker.Clear();
                if (attempt == 1 || await db.Trips.AnyAsync(t => t.Source == TripSources.LidlPlus && t.ExternalId == externalId, ct))
                {
                    return (false, []);
                }
            }
        }
    }

    private async Task<Dictionary<string, List<PaidLine>>> StageReceiptAsync(
        LidlReceipt receipt,
        string? externalId,
        Dictionary<string, Product> products,
        CancellationToken ct)
    {
        decimal? total = receipt.Total is { } t and >= 0 and < 100_000_000m ? Math.Round(t, 2) : null;
        var (folded, ticked) = await FoldTickOffTripsAsync(receipt, ct);
        var trip = folded ?? new Trip { Id = Guid.NewGuid() };
        trip.ClosedAt = receipt.Date;
        trip.Source = TripSources.LidlPlus;
        trip.ExternalId = externalId;
        trip.Total = total;
        var paidOn = RegionRegistry.Active.DayOf(receipt.Date);
        var unmatched = new Dictionary<string, List<PaidLine>>(StringComparer.OrdinalIgnoreCase);
        var bought = new Dictionary<Guid, (decimal Price, bool IsWeight)>();
        var items = new List<TripItem>();

        // A line scanned twice is one line of the trip; the paid price is the last scan's.
        foreach (var line in receipt.Lines.Where(IsPurchase))
        {
            var name = UserNames.Clean(line.Description, Product.MaxNameLength);
            if (name is null)
            {
                continue;
            }

            products.TryGetValue(name, out var product);
            if (product is null)
            {
                unmatched.TryAdd(name, []);
                unmatched[name].Add(new PaidLine(receipt.Date, PaidEach(line), IsPerKilo(line)));
            }

            var linePrice = Math.Min(Math.Round(line.Amount!.Value, 2), 99_999_999m);
            var existing = items.Concat(ticked).FirstOrDefault(i =>
                string.Equals(i.Text, name, StringComparison.OrdinalIgnoreCase)
                || (product is not null && ticked.Contains(i) && i.ProductId == product.Id));
            if (existing is not null)
            {
                // Already a line of the trip, either scanned twice or ticked off the list that day: the tick stays, and the line takes the till's price.
                existing.Price = (existing.Price ?? 0m) + linePrice;
                if (product is not null)
                {
                    bought[product.Id] = (PaidEach(line), IsPerKilo(line));
                }

                continue;
            }

            items.Add(new TripItem
            {
                Id = Guid.NewGuid(),
                TripId = trip.Id,
                Text = name,
                CheckedAt = receipt.Date,
                ProductId = product?.Id,
                Store = product is null ? null : Store.Lidl,
                Price = linePrice,
            });
            if (product is not null)
            {
                bought[product.Id] = (PaidEach(line), IsPerKilo(line));
            }
        }

        if (folded is null)
        {
            db.Trips.Add(trip);
        }
        db.TripItems.AddRange(items);

        var boughtIds = bought.Keys.ToList();
        var sameDay = await db.PaidPrices
            .Where(p => p.Store == Store.Lidl && p.PaidOn == paidOn && boughtIds.Contains(p.ProductId))
            .ToDictionaryAsync(p => p.ProductId, ct);
        foreach (var (productId, (price, isWeight)) in bought)
        {
            if (sameDay.TryGetValue(productId, out var existing))
            {
                if (existing.PaidAt is not { } at || receipt.Date > at)
                {
                    existing.Price = price;
                    existing.IsWeight = isWeight;
                    existing.PaidAt = receipt.Date;
                }
            }
            else
            {
                db.PaidPrices.Add(new PaidPrice { Id = Guid.NewGuid(), ProductId = productId, Store = Store.Lidl, PaidOn = paidOn, Price = price, IsWeight = isWeight, PaidAt = receipt.Date });
            }
        }

        return unmatched;
    }

    /// <summary>
    /// The tick-off trip(s) of the receipt's Dublin day that were to Lidl or to no recorded shop, folded into one that the receipt then
    /// takes over, so the visit is stored once: it keeps its ticks (their order is what walk order learns from) and its lines are now
    /// known to be bought at Lidl. A line whose shop was not recorded becomes Lidl; one the person set to another shop stays, and a
    /// trip whose lines are all for another shop is a different visit and is left alone. The lines marked unavailable on a folded trip
    /// move with it and are read the same way: one with no shop recorded was not at Lidl, and they count when deciding whether a trip was
    /// to Lidl. The changes are tracked, so they are saved (or dropped) with the receipt. Null trip when no trip was ticked off that day.
    /// </summary>
    private async Task<(Trip? Trip, List<TripItem> Ticked)> FoldTickOffTripsAsync(LidlReceipt receipt, CancellationToken ct)
    {
        var day = RegionRegistry.Active.DayOf(receipt.Date);
        var candidates = (await db.Trips
                .Where(t => t.Source == null && t.ClosedAt != null && t.ClosedAt > receipt.Date.AddDays(-2) && t.ClosedAt < receipt.Date.AddDays(2))
                .ToListAsync(ct))
            .Where(t => RegionRegistry.Active.DayOf(t.ClosedAt!.Value) == day)
            .OrderBy(t => t.ClosedAt)
            .ThenBy(t => t.Id)
            .ToList();
        var candidateIds = candidates.Select(t => t.Id).ToList();
        var lines = (await db.TripItems.Where(i => candidateIds.Contains(i.TripId)).ToListAsync(ct))
            .ToLookup(i => i.TripId);
        var unavailable = (await db.UnavailableItems.Where(u => candidateIds.Contains(u.TripId)).ToListAsync(ct))
            .ToLookup(u => u.TripId);
        var trips = candidates
            .Where(t => lines[t.Id].Any(i => i.BoughtStore is null or Store.Lidl) || unavailable[t.Id].Any(u => u.Store is null or Store.Lidl))
            .ToList();
        if (trips.Count == 0)
        {
            return (null, []);
        }

        var target = trips[0];
        var ticked = trips.SelectMany(t => lines[t.Id]).ToList();
        foreach (var item in ticked)
        {
            item.TripId = target.Id;
            item.BoughtStore ??= Store.Lidl;
        }

        // Moved before the other trips are removed: removing a trip deletes what is still on it.
        foreach (var missed in trips.SelectMany(t => unavailable[t.Id]))
        {
            missed.TripId = target.Id;
            missed.Store ??= Store.Lidl;
        }

        db.ChangeTracker.DetectChanges();
        db.Trips.RemoveRange(trips.Skip(1));
        return (target, ticked);
    }

    /// <summary>A line that was bought: it has a name, came to money and is not a bottle deposit. The deposit charged ("0.25 Deposit", "12 x 0.15 Deposit") is positive and is not a product; the deposit refund, refunds and discount lines are negative or zero.</summary>
    private static bool IsPurchase(LidlReceiptLine line) =>
        !string.IsNullOrWhiteSpace(line.Description) && line.Amount is > 0 && line.Quantity > 0 && !IsDeposit(line.Description);

    /// <summary>Whether a line (or product) name is a bottle deposit: the word "deposit" on its own.</summary>
    public static bool IsDeposit(string name) => DepositWord().IsMatch(name);

    [GeneratedRegex(@"\bdeposit\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DepositWord();

    private static bool IsPerKilo(LidlReceiptLine line) => line is { IsWeight: true, UnitPrice: > 0 };

    /// <summary>What one cost: the line's amount over its quantity, or the price per kilo for a weighed line.</summary>
    private static decimal PaidEach(LidlReceiptLine line)
    {
        var each = IsPerKilo(line) ? line.UnitPrice!.Value : line.Amount!.Value / line.Quantity;
        return Math.Min(Math.Round(each, 2), 99_999_999m);
    }

    private Task PauseAsync(CancellationToken ct) =>
        options.Value.ReceiptPauseMilliseconds > 0 ? Task.Delay(options.Value.ReceiptPauseMilliseconds, ct) : Task.CompletedTask;
}

/// <summary>The nightly receipts pull. Nothing to do (and nothing logged as a problem) until the owner has connected Lidl Plus.</summary>
public sealed class LidlReceiptsJob(LidlReceiptImport import, ILogger<LidlReceiptsJob> log)
{
    public const string Id = "lidl-receipts";

    public async Task RunAsync(CancellationToken ct)
    {
        var result = await import.PullAsync(ct);
        if (result.Outcome is ReceiptImportOutcome.NeedsNewToken or ReceiptImportOutcome.Unavailable or ReceiptImportOutcome.NoOwner)
        {
            log.LogWarning("The nightly Lidl Plus receipts pull stopped: {Outcome}", result.Outcome);
        }
    }

    public static void Schedule(IRecurringJobManager jobs) =>
        jobs.AddOrUpdate<LidlReceiptsJob>(
            Id,
            job => job.RunAsync(CancellationToken.None),
            "0 5 * * *",
            new RecurringJobOptions { TimeZone = RegionRegistry.Active.TimeZone });
}
