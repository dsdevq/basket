using System.Text.RegularExpressions;

namespace Basket.Api.Receipts;

/// <summary>
/// What never reaches the screen or the database from a receipt: a card or account number, and the words of a line that is about a
/// person or a payment, not a product. The prompt tells the model to leave them out; this is the check that does not depend on it.
/// </summary>
public static partial class ReceiptScrub
{
    /// <summary>Eight or more digits in a row, even when spaced or dashed in groups (a card number, a phone number, an account). A barcode printed under a name goes with it.</summary>
    [GeneratedRegex(@"(?:\d[ \-]?){8,}")]
    private static partial Regex LongNumber();

    /// <summary>A masked card number, as tills print them: stars or x's before the last digits.</summary>
    [GeneratedRegex(@"[*xX•]{3,}[ \-]?\d{2,}")]
    private static partial Regex MaskedNumber();

    /// <summary>Lines that say who paid or served, how it was paid or what the loyalty scheme gave; none is a product.</summary>
    [GeneratedRegex(@"\b(?:card|clubcard|visa|mastercard|maestro|amex|contactless|customer|cashier|served by|loyalty|points|subtotal|vat)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotAProduct();

    /// <summary>What a reader gave for a line: null when the line is about a person or a payment, else its name without any long number.</summary>
    public static string? ReadName(string? raw) =>
        string.IsNullOrWhiteSpace(raw) || NotAProduct().IsMatch(raw) ? null : Numbers(raw);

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
