using System.Text.Json;
using Basket.Api.Data;
using Basket.Api.Language;
using Basket.Api.Lists;
using Basket.Api.Prices;
using Basket.Api.Prices.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Guess;

/// <summary>
/// A product a guess offers. <see cref="ProductId"/> is the Shelf product it already is, when there is one (the page is linked to it, or a
/// Shelf product has the name it would get); null means a pick puts it on the Shelf first. <see cref="Name"/> is the name it would have there.
/// </summary>
public sealed record GuessProductResponse(string Name, Guid? ProductId, CatalogItemResponse Catalog);

/// <summary><see cref="Best"/> is the one the provider is confident of, or null; <see cref="Others"/> are the rest. Both empty: nothing fits.</summary>
public sealed record GuessResponse(GuessProductResponse? Best, IReadOnlyList<GuessProductResponse> Others, bool Cached);

public sealed record GuessStatusResponse(bool Available);

/// <summary>
/// <c>POST /api/list/items/{id}/guess</c>: one tap asks the provider which catalogue products a typed line means, and answers within
/// <see cref="GuessOptions.TimeoutSeconds"/>. <c>GET /api/list/guess</c> says whether there is a provider at all, so a household without a key sees no button.
/// An answer is cached per normalised words for <see cref="GuessOptions.CacheDays"/> days and a day's model calls are capped; neither a
/// cached answer nor a refusal by the cap touches the provider. Picking is not here: the List links the line as for any Yes.
/// </summary>
public static class GuessEndpoints
{
    public static void MapGuessEndpoints(this RouteGroupBuilder list)
    {
        list.MapGet("/guess", (IServiceProvider services) => Results.Ok(new GuessStatusResponse(services.GetService<IProductGuesser>() is not null)));
        list.MapPost("/items/{id:guid}/guess", GuessAsync);
    }

    private static async Task<IResult> GuessAsync(
        Guid id,
        IServiceProvider services,
        AppDbContext db,
        IGuessCatalogue catalogue,
        Microsoft.Extensions.Options.IOptions<GuessOptions> settings,
        TimeProvider clock,
        ILogger<GuessUsage> log,
        CancellationToken ct)
    {
        var guesser = services.GetService<IProductGuesser>();
        if (guesser is null)
        {
            return Results.Json(new { error = "guess_unavailable", message = "Guess is not set up on this basket." }, statusCode: 503);
        }

        var options = settings.Value;
        var line = await db.ListItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct);
        if (line is null)
        {
            return Results.NotFound();
        }

        if (line.ProductId is not null)
        {
            return Results.Json(new { error = "already_linked", message = "That line is already linked to a product." }, statusCode: 409);
        }

        // The words the matcher reads, without an amount or a count: the same words a Yes would save, and the key cached answers share.
        var words = (await ListWords.LoadAsync(db, ct)).Interpret(line.Text).Keyed;
        var key = TextFold.Key(words);
        if (key.Length == 0 || key.Length > GuessCacheEntry.MaxKeyLength)
        {
            return Results.Json(new { error = "words_unusable", message = "Those words cannot be guessed." }, statusCode: 400);
        }

        var now = clock.GetUtcNow();
        var fresh = now.AddDays(-options.CacheDays);
        var cached = await db.GuessCache.AsNoTracking().SingleOrDefaultAsync(e => e.Key == key && e.CreatedAt > fresh, ct);
        if (cached is not null && Stored.TryRead(cached.Answer) is { } kept)
        {
            return Results.Ok(await ResolveAsync(db, clock, kept, true, ct));
        }

        var startOfDay = RegionRegistry.Active.StartOfDay(RegionRegistry.Active.DayOf(now));
        if (await db.GuessCalls.CountAsync(c => c.At >= startOfDay, ct) >= options.DailyCap)
        {
            return Results.Json(new { error = "guess_cap", message = "Guess has reached today's limit. Try again tomorrow." }, statusCode: 429);
        }

        GuessAnswer answer;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            limit.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
            try
            {
                answer = await guesser.GuessAsync(new GuessQuestion(words), catalogue, limit.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Results.Json(new { error = "guess_timeout", message = "Guess took too long. Try again." }, statusCode: 504);
            }
            catch (GuessFailedException ex)
            {
                log.LogWarning(ex, "Guess failed: {Reason}", ex.Message);
                return Results.Json(new { error = "guess_failed", message = "Guess could not answer. Try again later." }, statusCode: 502);
            }
        }

        // The tokens are logged and counted whatever the answer was: they were spent.
        log.LogInformation("Guess used {InputTokens} input and {OutputTokens} output tokens on {Model}", answer.Usage.InputTokens, answer.Usage.OutputTokens, answer.Usage.Model);
        db.GuessCalls.Add(new GuessCall { Id = Guid.NewGuid(), At = now, Model = answer.Usage.Model, InputTokens = answer.Usage.InputTokens, OutputTokens = answer.Usage.OutputTokens });
        var stored = new Stored(answer.Best, answer.Others.ToList());
        var json = JsonSerializer.Serialize(stored);
        if (await db.GuessCache.SingleOrDefaultAsync(e => e.Key == key, ct) is { } old)
        {
            old.Answer = json;
            old.CreatedAt = now;
        }
        else
        {
            db.GuessCache.Add(new GuessCacheEntry { Key = key, Answer = json, CreatedAt = now });
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ListEndpoints.IsUniqueViolation(ex))
        {
            // Another phone guessed the same words a moment ago; its answer stands and this one is still returned.
            db.ChangeTracker.Clear();
        }

        return Results.Ok(await ResolveAsync(db, clock, stored, false, ct));
    }

    private sealed record Stored(Guid? Best, List<Guid> Others)
    {
        public static Stored? TryRead(string json)
        {
            try
            {
                return JsonSerializer.Deserialize<Stored>(json);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>The catalogue rows a stored answer names, as the List shows them. A row the shops no longer list is dropped.</summary>
    private static async Task<GuessResponse> ResolveAsync(AppDbContext db, TimeProvider clock, Stored stored, bool cached, CancellationToken ct)
    {
        var ids = (stored.Best is { } b ? [b] : Enumerable.Empty<Guid>()).Concat(stored.Others).Distinct().ToList();
        var rows = (await db.StoreProducts.AsNoTracking().Where(p => ids.Contains(p.Id) && p.DiscontinuedAt == null && Stores.Listed.Contains(p.Store)).ToListAsync(ct)).ToDictionary(p => p.Id);
        var prices = await CatalogEndpoints.LatestPricesAsync(db, rows.Keys.ToList(), ct);
        var today = RegionRegistry.Active.DayOf(clock.GetUtcNow());

        var linked = (await db.StoreListings.AsNoTracking().Where(l => l.StoreProductId != null && rows.Keys.Contains(l.StoreProductId.Value)).Select(l => new { Row = l.StoreProductId!.Value, l.ProductId }).ToListAsync(ct))
            .GroupBy(l => l.Row).ToDictionary(g => g.Key, g => g.First().ProductId);
        var shelf = (await db.Products.AsNoTracking().Select(p => new { p.Id, p.Name }).ToListAsync(ct)).GroupBy(p => p.Name.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First().Id);

        GuessProductResponse? Show(Guid id)
        {
            if (!rows.TryGetValue(id, out var row))
            {
                return null;
            }

            var name = CatalogNames.ShelfName(row);
            Guid? product = linked.TryGetValue(id, out var l) ? l : shelf.TryGetValue(name.ToLowerInvariant(), out var s) ? s : null;
            return new GuessProductResponse(name, product, CatalogEndpoints.ToItem(row, prices.GetValueOrDefault(id), today));
        }

        var best = stored.Best is { } one ? Show(one) : null;
        var others = stored.Others.Select(Show).OfType<GuessProductResponse>().Take(best is null ? 3 : 2).ToList();
        return new GuessResponse(best, others, cached);
    }
}
