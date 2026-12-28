using Basket.Api.Data;
using Basket.Api.Matching;
using Basket.Api.Prices.Ingest;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Prices.Catalog;

public sealed record CatalogIngestRequest(string? Store, IReadOnlyList<CatalogItem?>? Items);

public sealed record CatalogCompleteRequest(string? Store, int? Seen, DateTimeOffset? StartedAt);

/// <summary>A reader tells basket that a shop refused it and the sweep that began at <c>StartedAt</c> stopped there; <c>Reason</c> is what the reader saw.</summary>
public sealed record CatalogBlockedRequest(string? Store, DateTimeOffset? StartedAt, string? Reason);

/// <summary>What a refused sweep left: the products it listed before the refusal (kept) and the live catalog after it.</summary>
public sealed record CatalogBlockedResponse(string Store, int Listed, int Live);

/// <summary>
/// How a closed sweep ended. <see cref="Guarded"/> is true when too little of the known catalog was seen and nothing was
/// marked discontinued; <see cref="Outcome"/> is what the <c>price_pull_run</c> row says (<c>Ok</c>, <c>Partial</c>, <c>Failed</c>).
/// </summary>
public sealed record CatalogCompleteResponse(string Store, int Seen, int PreviousLive, int Discontinued, bool Guarded, string Outcome);

/// <summary>
/// The HTTP door of the combined catalog, beside <see cref="PriceIngest"/> and written the same way: each product stands
/// alone, a bad one is rejected with a stable reason and the others are kept. The shop is one value for the whole batch.
/// Products are dated by the server's clock, never the poster's, and written through <see cref="CatalogRecorder"/>, the same
/// path the server's own sweeps use. A sweep is closed by <see cref="CloseAsync"/>, which then hands the shop to <see cref="ServerCandidates"/>.
/// </summary>
public sealed class CatalogIngest(AppDbContext db, CatalogRecorder recorder, TimeProvider clock, ServerCandidates? candidates = null)
{
    public const int MaxBatch = PriceIngest.MaxBatch;

    /// <summary>A sweep that saw less than this share of the shop's known live products must not delist the rest: it half-failed.</summary>
    public const int DiscontinueGuardPercent = 90;

    /// <summary>How far back a sweep may have started (the slowest PC sweep takes hours) and how far ahead a poster's clock may run.</summary>
    public static readonly TimeSpan MaxSweepAge = TimeSpan.FromHours(24);

    public static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);

    public static class Reasons
    {
        public const string UnknownStore = PriceIngest.Reasons.UnknownStore;
        public const string StoreNotIngested = PriceIngest.Reasons.StoreNotIngested;
        public const string Duplicate = PriceIngest.Reasons.Duplicate;
    }

    /// <summary>The shops that may post a catalog: the ones read from the PC. The server reads the others itself.</summary>
    public static bool Accepts(Store store) => store.ReadBy() == "pc";

    public async Task<IngestResponse> IngestAsync(string? storeName, IReadOnlyList<CatalogItem?> items, CancellationToken ct)
    {
        var results = new IngestItemResult[items.Count];
        string? shopReason = null;
        Store store = default;
        if (!Stores.TryParse(storeName, out store))
        {
            shopReason = Reasons.UnknownStore;
        }
        else if (!Accepts(store))
        {
            shopReason = Reasons.StoreNotIngested;
        }

        if (shopReason is not null)
        {
            for (var i = 0; i < items.Count; i++)
            {
                results[i] = new IngestItemResult(i, false, shopReason);
            }

            return Respond(results);
        }

        var readings = new List<CatalogReading>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
        {
            if (!CatalogReading.TryCreate(store, items[i]!, out var reading, out var reason))
            {
                results[i] = new IngestItemResult(i, false, reason);
            }
            else if (!seen.Add(reading!.ExternalId))
            {
                // The first of a repeated id stands; a batch that lists a product twice is a reader bug worth seeing.
                results[i] = new IngestItemResult(i, false, Reasons.Duplicate);
            }
            else
            {
                results[i] = new IngestItemResult(i, true, null);
                readings.Add(reading);
            }
        }

        await recorder.RecordAsync(store, readings, clock.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);
        return Respond(results);
    }

    private static IngestResponse Respond(IngestItemResult[] results)
    {
        var accepted = results.Count(r => r.Accepted);
        return new IngestResponse(accepted, results.Length - accepted, results);
    }

    /// <summary>
    /// Closes a sweep of <paramref name="store"/> that began at <paramref name="startedAt"/>. Products the sweep did not list
    /// (last seen before it began) are marked discontinued, but only when the sweep covered at least
    /// <see cref="DiscontinueGuardPercent"/> percent of the live products known before it: both the reader's own
    /// <paramref name="seen"/> count and the server's count of the known products it actually saw must clear the bar, so a
    /// half-failed sweep, a lying count or a skewed clock cannot delist half a shop. One <c>price_pull_run</c> row records the sweep.
    /// </summary>
    public async Task<CatalogCompleteResponse> CompleteAsync(Store store, int seen, DateTimeOffset startedAt, CancellationToken ct)
    {
        var close = await CloseAsync(store, seen, startedAt, ct);
        db.PricePullRuns.Add(new PricePullRun
        {
            Id = Guid.NewGuid(),
            Store = store,
            StartedAt = startedAt,
            FinishedAt = clock.GetUtcNow(),
            Outcome = close.Outcome,
            Kind = RunKind.Sweep,
            Listings = close.Live,
            Read = close.Touched,
            Message = close.Message,
        });
        await db.SaveChangesAsync(ct);

        return new CatalogCompleteResponse(store.Slug(), seen, close.PreviousLive, close.Discontinued, !close.Passes, close.Outcome.ToString());
    }

    /// <summary>
    /// Records that <paramref name="store"/> refused the reader part way (or at its first page) and the sweep stopped, as one
    /// <c>price_pull_run</c> row of kind <see cref="RunKind.Sweep"/> and outcome <see cref="PullOutcome.Blocked"/>, so the shop's
    /// catalog health shows a stalled row instead of a silent miss. Nothing is delisted (a refused sweep is never closed); the
    /// products it listed before the refusal stay and are looked at by the matcher, as a partial sweep's are.
    /// </summary>
    public async Task<CatalogBlockedResponse> BlockedAsync(Store store, DateTimeOffset startedAt, string? reason, CancellationToken ct)
    {
        var shop = db.StoreProducts.Where(p => p.Store == store);
        var listed = await shop.CountAsync(p => p.LastSeenAt >= startedAt, ct);
        var live = await shop.CountAsync(p => p.DiscontinuedAt == null, ct);
        var why = UserNames.Clean(reason, 160) ?? "no reason given";
        db.PricePullRuns.Add(new PricePullRun
        {
            Id = Guid.NewGuid(),
            Store = store,
            StartedAt = startedAt,
            FinishedAt = clock.GetUtcNow(),
            Outcome = PullOutcome.Blocked,
            Kind = RunKind.Sweep,
            Listings = live,
            Read = listed,
            Message = PriceRecorder.Truncate($"The shop refused the PC reader and the catalog sweep stopped ({why}); nothing was marked discontinued.", 500),
        });
        await db.SaveChangesAsync(ct);
        if (listed > 0)
        {
            await MatchAsync(store, ct);
        }

        return new CatalogBlockedResponse(store.Slug(), listed, live);
    }

    /// <summary>
    /// The matching half of a closed sweep, also for a sweep that did not finish (it delists nothing). The sweep brought rows the
    /// shelf may have been waiting for: look for the equivalents of every product with an open gap in this shop. Best effort inside
    /// (a failure is logged, never raised), so a closed sweep stays closed.
    /// </summary>
    public async Task MatchAsync(Store store, CancellationToken ct)
    {
        if (candidates is not null)
        {
            await candidates.RunForStoreAsync(store, ct);
        }
    }

    /// <summary>
    /// The delisting half of <see cref="CompleteAsync"/>, with the guard, for a caller that writes its own run row (the nightly
    /// Aldi sweep, whose run row is the job's). Marks the products and returns what happened; the run row is the caller's.
    /// </summary>
    /// <param name="guarded">
    /// False for a shop whose one page is the whole truth and turns over by design (Centra's weekly offers: about half the page is new
    /// every other Wednesday, which the 90 percent guard would read as a sweep that lost half the shop). The sweep still has to
    /// have listed something, so an empty or unreadable page delists nothing.
    /// </param>
    public async Task<CatalogClose> CloseAsync(Store store, int seen, DateTimeOffset startedAt, CancellationToken ct, bool guarded = true)
    {
        var now = clock.GetUtcNow();
        var shop = db.StoreProducts.Where(p => p.Store == store);
        var previousLive = await shop.CountAsync(p => p.DiscontinuedAt == null && p.FirstSeenAt < startedAt, ct);
        var seenKnown = await shop.CountAsync(p => p.DiscontinuedAt == null && p.FirstSeenAt < startedAt && p.LastSeenAt >= startedAt, ct);
        var touched = await shop.CountAsync(p => p.LastSeenAt >= startedAt, ct);

        // A sweep that listed nothing never passes. With nothing known yet the server's own count is the only evidence, so a
        // reader that counts more than the server saw is not trusted; once products are known, `seen` is only the lower bound
        // of the 90 percent guard (a rejected or repeated item must not stop a healthy sweep from ever delisting anything).
        var passes = touched > 0
            && (!guarded
                || (previousLive == 0
                    ? seen <= touched
                    : seen * 100L >= previousLive * (long)DiscontinueGuardPercent && seenKnown * 100L >= previousLive * (long)DiscontinueGuardPercent));
        var discontinued = passes
            ? await shop.Where(p => p.DiscontinuedAt == null && p.LastSeenAt < startedAt)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.DiscontinuedAt, now), ct)
            : 0;

        var live = await shop.CountAsync(p => p.DiscontinuedAt == null, ct);
        var outcome = passes ? PullOutcome.Ok
            : touched == 0 || (previousLive > 0 && seenKnown == 0) ? PullOutcome.Failed
            : PullOutcome.Partial;
        var message = passes
            ? (discontinued > 0 ? $"{discontinued} products were no longer listed and are marked discontinued." : null)
            : PriceRecorder.Truncate(
                previousLive > 0
                    ? $"The catalog sweep listed {seenKnown} of the {previousLive} known products; at least {DiscontinueGuardPercent} percent are needed, so nothing was marked discontinued."
                        + (seen * 100L < previousLive * (long)DiscontinueGuardPercent ? $" The reader counted {seen}." : "")
                    : $"The catalog sweep listed {touched} products (the reader counted {seen}); nothing was marked discontinued.",
                500);

        if (touched > 0)
        {
            await MatchAsync(store, ct);
        }

        return new CatalogClose(passes, previousLive, discontinued, live, touched, outcome, message);
    }
}

/// <summary>What closing a sweep did: whether the guard let it delist, and the numbers for the run row.</summary>
public sealed record CatalogClose(bool Passes, int PreviousLive, int Discontinued, int Live, int Touched, PullOutcome Outcome, string? Message);
