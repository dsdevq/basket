using Basket.Api.Auth;
using Basket.Api.Data;
using Basket.Api.Prices;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Matching;

/// <summary>One result of a shop's search, as the reader or a person's client saw it.</summary>
public sealed record SearchResult(string? Url, string? Title, string? Barcode);

public sealed record ProposeRequest(string? Store, IReadOnlyList<SearchResult>? Results);

public sealed record SetBarcodeRequest(string? Barcode);

/// <summary>What happened to one posted search result: <c>proposed</c>, or the reason it was not.</summary>
public sealed record ProposeOutcome(string? Url, string Outcome);

public sealed record CandidateResponse(Guid Id, string Store, string Url, string? Title, string? Barcode, string Basis, int Score);

/// <summary>
/// Deterministic candidate matching. A shop's search results are posted against a product; each is checked by
/// <see cref="CandidateMatcher"/> and the ones that pass are stored as proposals, apart from the confirmed listings. The
/// app never fetches a shop's search itself (aldi.ie refuses the VPS), so a person brings the results.
/// </summary>
public static class MatchEndpoints
{
    /// <summary>Most results one post may carry.</summary>
    public const int MaxResults = 50;

    /// <summary>Most open proposals kept per product and shop; a better one pushes the weakest out.</summary>
    public const int MaxProposalsPerStore = 5;

    public static void MapMatchEndpoints(this IEndpointRouteBuilder api)
    {
        var products = api.MapGroup("/products");
        // Reading proposals needs a signed-in person; writing them or a barcode is basket:catalog-add. Confirming a proposal is a
        // person's act and has no route here.
        products.MapGet("/{id:guid}/candidates", GetCandidates).RequireAuthorization(Policies.CatalogRead);
        products.MapPost("/{id:guid}/candidates", Propose).RequireAuthorization(Policies.CatalogAdd);
        products.MapPut("/{id:guid}/barcode", SetBarcode).RequireAuthorization(Policies.CatalogAdd);
        // The match sheet's two answers. No policy of their own: like the rest of the group they take a signed-in person
        // only, so a fleet token can read and propose but never decide.
        products.MapPost("/{id:guid}/candidates/{candidateId:guid}/confirm", Confirm);
        products.MapPost("/{id:guid}/candidates/{candidateId:guid}/reject", Reject);
    }

    private static async Task<IResult> GetCandidates(Guid id, AppDbContext db, CancellationToken ct)
    {
        if (!await db.Products.AnyAsync(p => p.Id == id, ct))
        {
            return Results.NotFound();
        }

        var open = await db.MatchCandidates.AsNoTracking()
            .Where(c => c.ProductId == id && c.Status == CandidateStatus.Proposed && Stores.Listed.Contains(c.Store))
            .ToListAsync(ct);
        var ordered = open
            .OrderBy(c => c.Store)
            .ThenByDescending(c => c.Score)
            .ThenBy(c => c.Url, StringComparer.Ordinal)
            .Select(c => new CandidateResponse(c.Id, c.Store.ToString().ToLowerInvariant(), c.Url, c.Title, c.Barcode, c.Basis, c.Score))
            .ToList();
        return Results.Ok(new { candidates = ordered });
    }

    private static async Task<IResult> Propose(Guid id, ProposeRequest request, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!Stores.TryParseListed(request.Store, out var store))
        {
            return Results.Json(new { error = "unknown_store", message = "Name one of lidl or aldi." }, statusCode: 400);
        }

        if (request.Results is not { Count: > 0 and <= MaxResults } results)
        {
            return Results.Json(new { error = "results_invalid", message = $"Send between 1 and {MaxResults} search results." }, statusCode: 400);
        }

        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (product is null)
        {
            return Results.NotFound();
        }

        var listing = await db.StoreListings.AsNoTracking().SingleOrDefaultAsync(l => l.ProductId == id && l.Store == store, ct);
        if (listing?.ConfirmedAt is not null)
        {
            // The owner already chose this shop's page. Matching never proposes beside it, let alone over it.
            return Results.Json(
                new { error = "match_confirmed", message = $"{store.DisplayName()} already has a confirmed page for this product." },
                statusCode: 409);
        }

        var names = ProductAliases.FactsWithAliases(
            new ProductFacts(product.Name, product.Barcode),
            await db.ProductAliases.AsNoTracking().Where(a => a.ProductId == id).Select(a => a.Text).ToListAsync(ct));
        var all = await db.MatchCandidates.Where(c => c.ProductId == id && c.Store == store).ToDictionaryAsync(c => c.Url, StringComparer.Ordinal, ct);
        var now = clock.GetUtcNow();
        var outcomes = new List<ProposeOutcome>(results.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var passed = new List<Proposal>();
        var passedAt = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var result in results)
        {
            if (result is null || !Stores.TryNormalizeProductUrl(store, result.Url, out var uri))
            {
                outcomes.Add(new ProposeOutcome(result?.Url, "url_invalid"));
                continue;
            }

            var url = uri.ToString();
            if (!seen.Add(url))
            {
                outcomes.Add(new ProposeOutcome(url, "duplicate"));
                continue;
            }

            if (listing is not null && listing.Url == url)
            {
                outcomes.Add(new ProposeOutcome(url, "already_linked"));
                continue;
            }

            if (all.TryGetValue(url, out var known) && known.Status == CandidateStatus.Rejected)
            {
                // A person already said no to this page; it is not proposed again.
                outcomes.Add(new ProposeOutcome(url, "rejected"));
                continue;
            }

            var title = UserNames.Clean(result.Title, 300);
            var verdict = CandidateMatcher.EvaluateAny(names, new CandidateFacts(title, result.Barcode));
            if (verdict is null)
            {
                outcomes.Add(new ProposeOutcome(url, "no_match"));
                continue;
            }

            passed.Add(new Proposal(url, title, result.Barcode, verdict));
            passedAt[url] = outcomes.Count;
            outcomes.Add(new ProposeOutcome(url, "proposed"));
        }

        foreach (var url in CandidateBook.Apply(db, id, store, all, passed, now))
        {
            outcomes[passedAt[url]] = outcomes[passedAt[url]] with { Outcome = "outranked" };
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two posts for the same product and shop raced on the same page; the other one won, so ask again.
            return Results.Json(new { error = "conflict", message = "Another post for this product was saving; send it again." }, statusCode: 409);
        }

        return Results.Ok(new { proposed = outcomes.Count(o => o.Outcome == "proposed"), results = outcomes });
    }

    /// <summary>
    /// A person says an open proposal is the product's equivalent in that shop: the shop's listing now points at it and is
    /// confirmed (the same as pasting the page), and the shop's other proposals, open or set aside by the crew, are deleted. Rejected rows stay.
    /// </summary>
    private static async Task<IResult> Confirm(Guid id, Guid candidateId, AppDbContext db, ServerCandidates candidates, TimeProvider clock, CancellationToken ct)
    {
        var candidate = await db.MatchCandidates.SingleOrDefaultAsync(c => c.Id == candidateId && c.ProductId == id && c.Status == CandidateStatus.Proposed && Stores.Listed.Contains(c.Store), ct);
        if (candidate is null)
        {
            return Results.NotFound();
        }

        var now = clock.GetUtcNow();
        var listing = await db.StoreListings.SingleOrDefaultAsync(l => l.ProductId == id && l.Store == candidate.Store, ct);
        listing = await ProductEndpoints.PointListingAsync(db, listing, id, candidate.Store, candidate.Url, now, ct);
        listing.ConfirmedAt = now;
        listing.LinkedByBasketAt = null;
        listing.LinkRunId = null;
        await db.MatchCandidates.Where(c => c.ProductId == id && c.Store == candidate.Store && c.Status != CandidateStatus.Rejected).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        // A confirmed page tells the product its barcode, size and category: look again at the shops it still has no page in.
        await candidates.RunForProductAsync(id, ct);
        return Results.Ok(new ListingResponse(listing.Url, listing.Title, listing.LastCheckedAt, listing.LastError, listing.Category, listing.ImageUrl, true, false, listing.StoreProductId, false));
    }

    /// <summary>A person says an open proposal is not the equivalent. It is kept as rejected so it never comes back.</summary>
    private static async Task<IResult> Reject(Guid id, Guid candidateId, AppDbContext db, CancellationToken ct)
    {
        var candidate = await db.MatchCandidates.SingleOrDefaultAsync(c => c.Id == candidateId && c.ProductId == id && c.Status == CandidateStatus.Proposed, ct);
        if (candidate is null)
        {
            return Results.NotFound();
        }

        candidate.Status = CandidateStatus.Rejected;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SetBarcode(Guid id, SetBarcodeRequest request, AppDbContext db, CancellationToken ct)
    {
        var product = await db.Products.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (product is null)
        {
            return Results.NotFound();
        }

        string? barcode = null;
        if (!string.IsNullOrWhiteSpace(request.Barcode) && !Gtin.TryNormalize(request.Barcode, out barcode))
        {
            return Results.Json(new { error = "barcode_invalid", message = "That is not a valid barcode (8, 12, 13 or 14 digits with a correct check digit)." }, statusCode: 400);
        }

        if (barcode is not null && await db.Products.AnyAsync(p => p.Barcode == barcode && p.Id != id, ct))
        {
            return BarcodeExists();
        }

        product.Barcode = barcode;

        var names = ProductAliases.FactsWithAliases(
            new ProductFacts(product.Name, barcode),
            await db.ProductAliases.AsNoTracking().Where(a => a.ProductId == id).Select(a => a.Text).ToListAsync(ct));
        foreach (var candidate in await db.MatchCandidates.Where(c => c.ProductId == id && c.Status == CandidateStatus.Proposed).ToListAsync(ct))
        {
            var verdict = CandidateMatcher.EvaluateAny(names, new CandidateFacts(candidate.Title, candidate.Barcode));
            if (verdict is null)
            {
                db.MatchCandidates.Remove(candidate);
                continue;
            }

            candidate.Basis = verdict.Basis;
            candidate.Score = verdict.Score;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return BarcodeExists();
        }

        return Results.Ok(new { barcode });
    }

    internal static IResult BarcodeExists() =>
        Results.Json(new { error = "barcode_exists", message = "Another product already has that barcode." }, statusCode: 409);
}
