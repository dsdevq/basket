using Basket.Api.Data;
using Basket.Api.Language;
using Basket.Api.Prices;
using Basket.Api.Settings;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Lists;

public sealed record MatchResponse(Guid ProductId, string Name, string Kind);

/// <summary>What basket reads in typed words, for the composer while typing: <c>GET /api/list/interpret?text=</c>.</summary>
public sealed record InterpretResponse(string Text, int? Quantity, string? Note, IReadOnlyList<MatchResponse> Matches);

/// <summary>
/// A product a typed line probably is: the List asks "Is this &lt;product&gt;?". <paramref name="Words"/> are the words the matcher read
/// (the line without its amount and count): Yes saves them as a name and No turns that pair down, so the question the matcher asks is the one answered.
/// </summary>
public sealed record Suggestion(Guid ProductId, string Name, string Words);

/// <summary>Reads typed list words with the household's enabled language packs against the Shelf and its confirmed names.</summary>
public static class ListWords
{
    public static void MapInterpretEndpoint(this RouteGroupBuilder list) => list.MapGet("/interpret", Read);

    public sealed record Reader(IReadOnlyList<LanguagePack> Packs, IReadOnlyList<Candidate> Candidates, IReadOnlySet<(string Key, Guid ProductId)> Rejected)
    {
        public Interpretation Interpret(string? text) =>
            Interpreter.Interpret(text, Packs, Candidates, (key, product) => Rejected.Contains((key, product)));

        /// <summary>The product a typed line probably is, when one fits clearly: what the List asks "Is this …?" about.</summary>
        public Suggestion? SuggestionFor(string text)
        {
            var read = Interpret(text);
            return read.Matches is [{ Kind: not MatchKind.Possible } first, ..] ? new Suggestion(first.ProductId, first.Name, read.Keyed) : null;
        }
    }

    public static async Task<Reader> LoadAsync(AppDbContext db, CancellationToken ct)
    {
        var packs = await HouseholdSettings.EnabledPacksAsync(db, ct);
        var aliases = (await db.ProductAliases.AsNoTracking().Select(a => new { a.ProductId, a.Text }).ToListAsync(ct)).ToLookup(a => a.ProductId, a => a.Text);
        var products = await db.Products.AsNoTracking().Select(p => new { p.Id, p.Name }).ToListAsync(ct);
        var rejected = (await db.AliasRejections.AsNoTracking().Select(r => new { r.NormalizedText, r.ProductId }).ToListAsync(ct))
            .Select(r => (ProductAliases.Stored(r.NormalizedText), r.ProductId))
            .ToHashSet();
        var candidates = products.Select(p => new Candidate(p.Id, p.Name, aliases[p.Id].ToList())).ToList();
        return new Reader(packs, candidates, rejected);
    }

    /// <summary>The open typed lines that probably are a Shelf product, keyed by line: what the List asks about.</summary>
    public static async Task<Dictionary<Guid, Suggestion>> SuggestAsync(AppDbContext db, IEnumerable<ListItemResponse> items, CancellationToken ct)
    {
        var typed = items.Where(i => !i.Checked && i.ProductId is null).ToList();
        var result = new Dictionary<Guid, Suggestion>();
        if (typed.Count == 0)
        {
            return result;
        }

        var reader = await LoadAsync(db, ct);
        foreach (var item in typed)
        {
            if (reader.SuggestionFor(item.Text) is { } suggestion)
            {
                result[item.Id] = suggestion;
            }
        }

        return result;
    }

    private static async Task<IResult> Read(string? text, AppDbContext db, CancellationToken ct)
    {
        var cleaned = UserNames.Clean(text, ListItem.MaxTextLength);
        var read = (await LoadAsync(db, ct)).Interpret(cleaned);
        return Results.Ok(new InterpretResponse(
            read.Text,
            read.Quantity,
            read.Note,
            read.Matches.Select(m => new MatchResponse(m.ProductId, m.Name, m.Kind.ToString().ToLowerInvariant())).ToList()));
    }
}
