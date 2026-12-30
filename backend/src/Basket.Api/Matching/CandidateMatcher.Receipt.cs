using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Basket.Api.Matching;

/// <summary>A receipt name read for matching: its normalised words, the size it states or implies, and whether Lidl cut it short.</summary>
public sealed record ReceiptName(IReadOnlyList<string> Words, ProductSize? Size, bool Cut);

public static partial class CandidateMatcher
{
    /// <summary>Lidl prints at most this many characters of a product's name on a receipt; a name this long is cut.</summary>
    public const int ReceiptCutLength = 30;

    /// <summary>
    /// Receipt abbreviations: a word maps to the words it stands for (none, for a word that says nothing). Fixed and short on
    /// purpose: each entry was read off real Lidl receipt lines, so a wrong guess costs a person one "no" on a proposal; a receipt photo's line takes a product without one, so an entry must be one a word of a product never shares.
    /// </summary>
    private static readonly Dictionary<string, string[]> ReceiptWordTable = new(StringComparer.Ordinal)
    {
        ["lse"] = [],
        ["loose"] = [],
        ["hp"] = ["protein"],
        ["funsize"] = ["mini"],
        ["barn"] = ["egg"],
        ["strawb"] = ["strawberry"],
        ["choc"] = ["chocolate"],
        ["yog"] = ["yogurt"],
        ["yoghurt"] = ["yogurt"],
        ["peri"] = ["piri"],
    };

    /// <summary>Words a shop adds to its titles that a receipt leaves out (or the reverse), on top of <see cref="Filler"/>.</summary>
    private static readonly HashSet<string> ReceiptFiller = new(StringComparer.Ordinal) { "fresh", "original", "premium", "classic" };

    /// <summary>
    /// Every spelling a receipt may use for <paramref name="word"/> (a word <see cref="ReceiptWords"/> produced): the word itself and the
    /// table's abbreviations that stand for it ("yogurt" is also "yog" and "yoghurt"). The full-text narrowing needs them, because
    /// Postgres stems "yogurt" and "yoghurt" apart and the table is what makes them one word.
    /// </summary>
    public static IReadOnlyList<string> ReceiptSpellings(string word) =>
        [word, .. ReceiptWordTable.Where(e => e.Value.Length == 1 && e.Value[0] == word).Select(e => e.Key)];

    /// <summary>"18 Medium Eggs": a count in front of a word is the pack size.</summary>
    [GeneratedRegex(@"^\s*(\d{1,2})\s+(?=[A-Za-z])")]
    private static partial Regex LeadingCount();

    /// <summary>Reads a receipt name: the size it states, else a leading count as the size, and the words that identify the product.</summary>
    public static ReceiptName ReadReceiptName(string name, ProductSize? statedSize = null)
    {
        var size = statedSize ?? ProductSize.Parse(name);
        var text = name;
        if (size is null && LeadingCount().Match(text) is { Success: true } lead)
        {
            size = new ProductSize(SizeUnit.Count, int.Parse(lead.Groups[1].Value, CultureInfo.InvariantCulture), 1);
            text = text[lead.Length..];
        }

        return new ReceiptName(ReceiptWords(text), size, name.Trim().Length >= ReceiptCutLength);
    }

    /// <summary>The words of a name with the receipt table applied, each once, in order: lower case, accents folded, the size left out.</summary>
    public static List<string> ReceiptWords(string name)
    {
        var folded = new StringBuilder(name.Length);
        foreach (var ch in ProductSize.StripSize(name).Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                folded.Append(char.ToLowerInvariant(ch));
            }
        }

        var words = new List<string>();
        foreach (var raw in NonWord().Split(folded.ToString()))
        {
            if (raw.Length == 0)
            {
                continue;
            }

            foreach (var spelled in ReceiptWordTable.TryGetValue(raw, out var expansion) ? expansion : [raw])
            {
                var word = Singular(spelled);
                if (word.Length > 1 && !Filler.Contains(word) && !ReceiptFiller.Contains(word) && !words.Contains(word))
                {
                    words.Add(word);
                }
            }
        }

        return words;
    }

    private static string Singular(string word) =>
        word.Length > 4 && word.EndsWith("ies", StringComparison.Ordinal) ? word[..^3] + "y"
        : word.Length > 4 && word.EndsWith("oes", StringComparison.Ordinal) ? word[..^2]
        : word.Length > 3 && word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal) ? word[..^1]
        : word;

    /// <summary>
    /// The receipt-name rule, for a name a Lidl receipt gave (it states no size and abbreviates): every word of the product must be a word of
    /// the candidate's title after <see cref="ReceiptWords"/>, the last one only as the start of a word when the receipt cut the name. The
    /// shop may add words (brand, label, filler), never leave one of ours out. Barcodes still decide first: two different valid ones are
    /// never a match. A count never matches a weight or a volume. Basis <see cref="MatchBasis.Receipt"/>: the score rises with the share of the
    /// title's words that are the product's (30-60 when one side states no size, 31-61 when both state the same one; 5-29 when both state a size of the same
    /// unit and the amounts differ, so another size is proposed below every same-size page).
    /// </summary>
    public static MatchVerdict? EvaluateReceipt(ProductFacts product, CandidateFacts candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate.Title))
        {
            return null;
        }

        if (Gtin.TryNormalize(product.Barcode, out var p) && Gtin.TryNormalize(candidate.Barcode, out var c))
        {
            return p == c ? new MatchVerdict(MatchBasis.Barcode, 100) : null;
        }

        var wanted = ReadReceiptName(product.Name, product.Size);
        if (wanted.Words.Count == 0)
        {
            return null;
        }

        var offered = ReceiptWords(candidate.Title);
        for (var i = 0; i < wanted.Words.Count; i++)
        {
            var word = wanted.Words[i];
            var cut = wanted.Cut && i == wanted.Words.Count - 1;
            if (!(cut ? offered.Any(o => o.StartsWith(word, StringComparison.Ordinal)) : offered.Contains(word)))
            {
                return null;
            }
        }

        var size = candidate.Size ?? ProductSize.Parse(candidate.Title);
        if (wanted.Size is { } a && size is { } b && a.Unit != b.Unit)
        {
            return null;
        }

        var overlap = (double)wanted.Words.Count / offered.Count;
        var statedAndEqual = wanted.Size is not null && wanted.Size == size;
        var comparable = wanted.Size is null || size is null || statedAndEqual;
        return comparable
            ? new MatchVerdict(MatchBasis.Receipt, 30 + (int)Math.Round(30 * overlap, MidpointRounding.AwayFromZero) + (statedAndEqual ? 1 : 0))
            : new MatchVerdict(MatchBasis.Receipt, 5 + (int)Math.Round(24 * overlap, MidpointRounding.AwayFromZero));
    }
}
