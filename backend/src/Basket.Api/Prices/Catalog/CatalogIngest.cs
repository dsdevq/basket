using Basket.Api.Data;
using Basket.Api.Matching;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Prices.Catalog;

/// <summary>
/// How a closed sweep ended. <see cref="Guarded"/> is true when too little of the known catalog was seen and nothing was
/// marked discontinued; <see cref="Outcome"/> is what the <c>price_pull_run</c> row says (<c>Ok</c>, <c>Partial</c>, <c>Failed</c>).
/// </summary>
public sealed record CatalogCompleteResponse(string Store, int Seen, int PreviousLive, int Discontinued, bool Guarded, string Outcome);

/// <summary>
/// Closes the server's sweeps of a shop: a sweep that saw too little of the known catalog must not delist the rest. Products are written through <see cref="CatalogRecorder"/>, the same path the nightly reads use.
/// A sweep is closed by <see cref="CloseAsync"/>, which then hands the shop to <see cref="ServerCandidates"/>.
/// </summary>
public sealed class CatalogIngest(AppDbContext db, TimeProvider clock, ServerCandidates? candidates = null)
{
    /// <summary>A sweep that saw less than this share of the shop's known live products must not delist the rest: it half-failed.</summary>
    public const int DiscontinueGuardPercent = 90;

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
    /// False for a shop whose listing turns over by design, so the 90 percent guard would read a healthy turnover as a sweep that
    /// lost half the shop. The sweep still has to have listed something, so an empty or unreadable page delists nothing.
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
