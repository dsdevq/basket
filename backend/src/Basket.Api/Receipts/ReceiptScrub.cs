using System.Text.RegularExpressions;
using Basket.Api.Language;

namespace Basket.Api.Receipts;

/// <summary>
/// What never reaches the screen or the database from a receipt: a card or account number, and the words of a line that is about a
/// person or a payment, not a product. The prompt tells the model to leave them out; this is the check that does not depend on it.
/// No word or shop is written here: the phrases that mark such a line come from the language packs the household has on and from the
/// loyalty schemes of the region's shops.
/// </summary>
public static partial class ReceiptScrub
{
    /// <summary>Eight or more digits in a row, even when spaced or dashed in groups (a card number, a phone number, an account). A barcode printed under a name goes with it.</summary>
    [GeneratedRegex(@"(?:\d[ \-]?){8,}")]
    private static partial Regex LongNumber();

    /// <summary>A masked card number, as tills print them: stars or x's before the last digits.</summary>
    [GeneratedRegex(@"[*xX•]{3,}[ \-]?\d{2,}")]
    private static partial Regex MaskedNumber();

    /// <summary>The phrases that mark a line as no product: the enabled packs' receipt noise and each shop's loyalty scheme.</summary>
    public static IReadOnlyList<string> NoisePhrases(IEnumerable<LanguagePack> packs, IEnumerable<ShopDefinition> shops) =>
        packs.SelectMany(p => p.ReceiptNoise)
            .Concat(shops.Select(s => TextFold.Fold(s.LoyaltyScheme)))
            .Where(p => p.Length > 0)
            .Distinct()
            .ToList();

    /// <summary>What a reader gave for a line: null when the line is about a person or a payment, else its name without any long number.</summary>
    public static string? ReadName(string? raw, IReadOnlyList<string> noise)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var folded = TextFold.Fold(raw);
        return noise.Any(phrase => Regex.IsMatch(folded, @"(?<!\p{L})" + Regex.Escape(phrase) + @"(?!\p{L})")) ? null : Numbers(raw);
    }

    /// <summary>
    /// The name with every long number cut out, or null when no letter is left. It is the one rule for text that is stored: it holds
    /// for a name the person typed or changed too, so a card number cannot be saved by hand either.
    /// </summary>
    public static string? Numbers(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var cleaned = MaskedNumber().Replace(LongNumber().Replace(raw, " "), " ");
        cleaned = Regex.Replace(cleaned, @"\s+", " ").Trim();
        return cleaned.Any(char.IsLetter) ? cleaned : null;
    }
}
