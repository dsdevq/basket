using Basket.Api.Data;
using Basket.Api.Prices;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Matching;

/// <summary>Why a crew link was not made: <c>linked</c> when it was.</summary>
public enum CrewLinkOutcome
{
    Linked,
    UnknownProduct,
    UnknownShop,
    UnknownCatalogueRow,
    CatalogueRowGone,
    AlreadyLinked,
    Rejected,
}

/// <summary>
/// Pages linked by basket's crew (<c>map-products apply</c>, docs/decisions.md "The crew links matches"). A crew link is a listing with
/// <see cref="StoreListing.ConfirmedAt"/> set, so the plan, the usual offers and the matcher's skip count it as they count a person's
/// choice, and <see cref="StoreListing.LinkedByBasketAt"/> says whose it is: it is open to Unlink, and a person choosing a page
/// clears it. The proposals a link sets aside are kept as <see cref="CandidateStatus.Settled"/>, so Unlink and undo can bring them back.
/// </summary>
public static class CrewLinks
{
    /// <summary>
    /// Links the product's page in <paramref name="row"/>'s shop to that catalogue row, for the run. Only a shop with no page yet is linked:
    /// whatever a person or the matcher chose is never touched, which is also what lets undo remove exactly what a run made.
    /// Applies to the context; the caller saves.
    /// </summary>
    public static async Task<CrewLinkOutcome> LinkAsync(AppDbContext db, PriceRecorder prices, Guid productId, StoreProduct row, Guid runId, DateTimeOffset now, CancellationToken ct)
    {
        if (row.DiscontinuedAt is not null)
        {
            return CrewLinkOutcome.CatalogueRowGone;
        }

        if (!Stores.Listed.Contains(row.Store) || !Stores.TryNormalizeProductUrl(row.Store, row.Url, out var page))
        {
            return CrewLinkOutcome.UnknownShop;
        }

        if (await db.StoreListings.AnyAsync(l => l.ProductId == productId && l.Store == row.Store, ct))
        {
            return CrewLinkOutcome.AlreadyLinked;
        }

        var url = page.ToString();
        if (await db.MatchCandidates.AnyAsync(c => c.ProductId == productId && c.Store == row.Store && c.Url == url && c.Status == CandidateStatus.Rejected, ct))
        {
            return CrewLinkOutcome.Rejected;
        }

        var listing = await ProductEndpoints.ListingFromCatalogAsync(db, prices, productId, row, page, byPerson: false, now, ct);
        listing.ConfirmedAt = now;
        listing.LinkedByBasketAt = now;
        listing.LinkRunId = runId;

        foreach (var open in await db.MatchCandidates.Where(c => c.ProductId == productId && c.Store == row.Store && c.Status == CandidateStatus.Proposed).ToListAsync(ct))
        {
            open.Status = CandidateStatus.Settled;
            open.SettledByRunId = runId;
        }

        return CrewLinkOutcome.Linked;
    }

    /// <summary>
    /// Removes a listing. One the crew linked is recorded as rejected first, so neither the crew nor the matcher links the pair again,
    /// and the proposals its link set aside are open again. Saves.
    /// </summary>
    public static async Task UnlinkAsync(AppDbContext db, StoreListing listing, CancellationToken ct)
    {
        if (listing.LinkedByBasketAt is not null)
        {
            var rows = await db.MatchCandidates.Where(c => c.ProductId == listing.ProductId && c.Store == listing.Store).ToListAsync(ct);
            if (rows.FirstOrDefault(c => c.Url == listing.Url) is { } same)
            {
                same.Status = CandidateStatus.Rejected;
                same.SettledByRunId = null;
            }
            else
            {
                db.MatchCandidates.Add(new MatchCandidate
                {
                    Id = Guid.NewGuid(),
                    ProductId = listing.ProductId,
                    Store = listing.Store,
                    Url = listing.Url,
                    Title = listing.Title,
                    Basis = MatchBasis.Crew,
                    Score = 0,
                    Status = CandidateStatus.Rejected,
                    ProposedAt = listing.LinkedByBasketAt.Value,
                });
            }

            Reopen(rows.Where(c => c.Status == CandidateStatus.Settled));
        }

        db.StoreListings.Remove(listing);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Removes exactly the links one run made that nobody has taken over since, and reopens the proposals they set aside. Returns the links removed.</summary>
    public static async Task<int> UndoAsync(AppDbContext db, Guid runId, CancellationToken ct)
    {
        // One transaction: a failure between the delete and the reopening would leave proposals hidden with no link to explain it.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var removed = await db.StoreListings.Where(l => l.LinkRunId == runId && l.LinkedByBasketAt != null).ExecuteDeleteAsync(ct);
        Reopen(await db.MatchCandidates.Where(c => c.SettledByRunId == runId && c.Status == CandidateStatus.Settled).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return removed;
    }

    private static void Reopen(IEnumerable<MatchCandidate> settled)
    {
        foreach (var row in settled)
        {
            row.Status = CandidateStatus.Proposed;
            row.SettledByRunId = null;
        }
    }
}
