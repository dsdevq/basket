using Basket.Api.Data;
using Basket.Api.Matching;
using Basket.Api.Prices;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Receipts;

/// <summary>
/// Matches a receipt line to a Shelf product with the same deterministic rule that matches a receipt name to a shop's catalogue
/// (<see cref="CandidateMatcher.EvaluateReceipt"/>): every word of the product's name, or of one of its other names, must be a word
/// of the line, the line may add brand and filler. A line takes a product only when one product scores clearly highest and the sizes
/// agree; two products that tie, or a size that differs, leave the line as text. A person is never asked: an unmatched line is a line.
/// </summary>
public static class ReceiptMatcher
{
    /// <summary>The lowest verdict score that counts: below it the sizes were stated and differed (5 to 29).</summary>
    public const int MinimumScore = 30;

    public static async Task<IReadOnlyList<Product>> ShelfAsync(AppDbContext db, CancellationToken ct) =>
        await db.Products.AsNoTracking().OrderBy(p => p.AddedAt).ThenBy(p => p.Id).ToListAsync(ct);

    public static Dictionary<Guid, IReadOnlyList<ProductFacts>> FactsOf(IReadOnlyList<Product> shelf, ILookup<Guid, string> aliases) =>
        shelf.ToDictionary(
            p => p.Id,
            p => ProductAliases.FactsWithAliases(new ProductFacts(p.Name, p.Barcode), aliases[p.Id]));

    public static Guid? Match(string line, Dictionary<Guid, IReadOnlyList<ProductFacts>> shelf)
    {
        var candidate = new CandidateFacts(line, null);
        var scored = new List<(Guid Id, int Score)>();
        foreach (var (id, facts) in shelf)
        {
            var best = facts.Select(f => CandidateMatcher.EvaluateReceipt(f, candidate)).Where(v => v is not null).Select(v => v!.Score).DefaultIfEmpty(0).Max();
            if (best >= MinimumScore)
            {
                scored.Add((id, best));
            }
        }

        var ranked = scored.OrderByDescending(s => s.Score).ThenBy(s => s.Id).ToList();
        return ranked.Count switch
        {
            0 => null,
            1 => ranked[0].Id,
            _ => ranked[0].Score > ranked[1].Score ? ranked[0].Id : null,
        };
    }
}
