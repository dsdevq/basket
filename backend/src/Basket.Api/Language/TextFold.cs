using System.Globalization;
using System.Text;

namespace Basket.Api.Language;

/// <summary>One word of typed text: <see cref="Original"/> as typed and <see cref="Folded"/> for comparison.</summary>
public readonly record struct Token(string Original, string Folded, bool IsNumber);

/// <summary>
/// Folds typed words so the same word in another letter case, accent, apostrophe or Unicode form compares equal, for any script.
/// The core knows no language: it only knows Unicode.
/// </summary>
public static class TextFold
{
    /// <summary>
    /// Lower case, compatibility forms composed, apostrophes dropped, punctuation and symbols as spaces, and accents removed from Latin and Greek
    /// letters. Cyrillic keeps its letters (Ukrainian й and ї are not accented и and і) and loses only the stress mark; the marks of
    /// other scripts (Devanagari vowel signs, say) carry meaning and stay.
    /// </summary>
    public static string Fold(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(text.Length);
        foreach (var rune in text.Normalize(NormalizationForm.FormKC).EnumerateRunes())
        {
            if (IsApostrophe(rune))
            {
                continue;
            }

            var lower = Rune.ToLowerInvariant(rune);
            if (lower.Value == 0x0301 || lower.Value == 0x00AD)
            {
                continue;
            }

            if (HasRemovableAccents(lower))
            {
                foreach (var part in lower.ToString().Normalize(NormalizationForm.FormD).EnumerateRunes())
                {
                    if (Rune.GetUnicodeCategory(part) != UnicodeCategory.NonSpacingMark)
                    {
                        sb.Append(part.ToString());
                    }
                }
            }
            else
            {
                sb.Append(lower.ToString());
            }
        }

        // Anything that is not a letter, digit or mark separates words, so "free-range eggs" and "Сир (твердий)" fold to the same
        // key whether the whole line or its tokens are folded.
        for (var i = 0; i < sb.Length; i++)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(sb[i]);
            if (!char.IsLetterOrDigit(sb[i]) && category is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark) && !char.IsSurrogate(sb[i]))
            {
                sb[i] = ' ';
            }
        }

        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// The one key of a line: its words and numbers, folded and joined by single spaces. A saved name, a turned-down pair and the
    /// interpreter's reading of a line all compare by it, so "7up" or an emoji before "eggs" is the same key everywhere.
    /// </summary>
    public static string Key(string? text) => string.Join(' ', Tokenize(text).Select(t => t.Folded));

    /// <summary>
    /// The words and numbers of a text, in order. A number is digits with one decimal comma or point, and it splits from letters
    /// ("2кг" is "2" and "кг"). Anything else between words is dropped.
    /// </summary>
    public static IReadOnlyList<Token> Tokenize(string? text)
    {
        var tokens = new List<Token>();
        if (string.IsNullOrEmpty(text))
        {
            return tokens;
        }

        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsDigit(c))
            {
                var start = i;
                while (i < text.Length && char.IsDigit(text[i]))
                {
                    i++;
                }

                if (i + 1 < text.Length && (text[i] == '.' || text[i] == ',') && char.IsDigit(text[i + 1]))
                {
                    i++;
                    while (i < text.Length && char.IsDigit(text[i]))
                    {
                        i++;
                    }
                }

                var number = text[start..i];
                tokens.Add(new Token(number, number.Replace(',', '.'), true));
            }
            else if (char.IsLetter(c))
            {
                var start = i;
                while (i < text.Length && (char.IsLetter(text[i]) || IsApostrophe(text[i]) || CharUnicodeInfo.GetUnicodeCategory(text[i]) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark))
                {
                    i++;
                }

                var word = text[start..i];
                var folded = Fold(word);
                if (folded.Length > 0)
                {
                    tokens.Add(new Token(word, folded, false));
                }
            }
            else
            {
                i++;
            }
        }

        return tokens;
    }

    private static bool IsApostrophe(Rune rune) => rune.IsBmp && IsApostrophe((char)rune.Value);

    private static bool IsApostrophe(char c) => c is '\'' or '’' or 'ʼ' or '`' or 'ʹ' or '‘';

    private static bool HasRemovableAccents(Rune rune) =>
        rune.Value is < 0x0250 or (>= 0x0370 and <= 0x03FF) or (>= 0x1E00 and <= 0x1FFF);
}
