namespace Basket.Api.Language;

/// <summary>A product as the interpreter compares it: its name and the household's confirmed other names.</summary>
public sealed record Candidate(Guid ProductId, string Name, IReadOnlyList<string> Aliases);

public enum MatchKind
{
    /// <summary>The words are a confirmed other name of a product, once folded: link without asking.</summary>
    Known,

    /// <summary>One product clearly fits better than the rest: ask "Is this &lt;product&gt;?".</summary>
    Likely,

    /// <summary>Several products fit equally, or one fits poorly: offer them while typing, never ask.</summary>
    Possible,
}

public sealed record ProductMatch(Guid ProductId, string Name, MatchKind Kind);

/// <summary>
/// What basket reads in a typed line. <see cref="Text"/> is the item's words (an amount and a count taken out), <see cref="Quantity"/>
/// the count (2 pcs, 2 шт), <see cref="Note"/> the amount (2 kg) and, once a product fits, the words that name nothing of it.
/// <see cref="Keyed"/> is the line without its amount and count but with those words still in: the words the matcher checked confirmed
/// names and turned-down pairs against, so a Yes or No about them is the answer it asked for.
/// </summary>
public sealed record Interpretation(string Text, int? Quantity, string? Note, IReadOnlyList<ProductMatch> Matches, string Keyed);

/// <summary>
/// The language-free core: it folds words, splits an amount and a count out of them, and matches what is left against product names
/// and confirmed names. Everything a language adds comes in through the enabled <see cref="LanguagePack"/>s.
/// </summary>
public static class Interpreter
{
    private const int MaxMatches = 3;

    public static Interpretation Interpret(
        string? typed,
        IReadOnlyCollection<LanguagePack> packs,
        IReadOnlyCollection<Candidate> candidates,
        Func<string, Guid, bool>? isRejected = null)
    {
        var tokens = TextFold.Tokenize(typed);
        var used = new bool[tokens.Count];
        var amounts = new List<string>();
        int? quantity = null;

        // A number followed by a unit word is an amount; followed by a count word it is the quantity. A bare count word with
        // no number before it ("pack") stays a word of the item.
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            if (!tokens[i].IsNumber || used[i] || tokens[i + 1].IsNumber)
            {
                continue;
            }

            var word = tokens[i + 1].Folded;
            if (packs.Any(p => p.AmountUnit(word) is not null))
            {
                amounts.Add($"{tokens[i].Original} {tokens[i + 1].Original}");
                used[i] = used[i + 1] = true;
            }
            else if (packs.Any(p => p.IsCount(word)) && quantity is null
                && int.TryParse(tokens[i].Folded, out var count) && count is >= 1 and <= Data.ListItem.MaxQuantity)
            {
                quantity = count;
                used[i] = used[i + 1] = true;
            }
        }

        var words = tokens.Where((_, i) => !used[i] && !tokens[i].IsNumber).ToList();
        var numbers = tokens.Where((t, i) => !used[i] && t.IsNumber).ToList();
        var text = string.Join(' ', tokens.Where((_, i) => !used[i]).Select(t => t.Original));
        var endings = packs.SelectMany(p => p.Endings).Distinct().OrderByDescending(e => e.Length).ToList();

        // The line as typed when nothing was taken out, so a name saved from it keeps its punctuation; the key is the same either way.
        var keyed = used.Any(u => u) ? text : typed?.Trim() ?? string.Empty;
        var matches = Match(words, text, packs, endings, candidates, isRejected, out var leftover);
        var moved = false;
        var note = amounts.Count > 0 ? string.Join(", ", amounts) : null;
        if (matches.Count > 0 && matches[0].Kind != MatchKind.Possible && leftover.Count > 0)
        {
            // The words that name nothing of the product ("free range" next to "eggs") move to the note; the line keeps the product's words.
            var kept = words.Where(w => !leftover.Contains(w.Folded)).Select(w => w.Original);
            text = string.Join(' ', numbers.Select(n => n.Original).Concat(kept));
            moved = true;
            note = string.Join(", ", new[] { note, string.Join(' ', leftover.Select(l => words.First(w => w.Folded == l).Original)) }.Where(n => n is not null));
        }

        // Nothing taken out: the line is exactly what was typed, punctuation and all.
        if (!moved && !used.Any(u => u))
        {
            text = typed?.Trim() ?? string.Empty;
        }

        return new Interpretation(text, quantity, note, matches, keyed);
    }

    private static List<ProductMatch> Match(
        List<Token> words,
        string text,
        IReadOnlyCollection<LanguagePack> packs,
        List<string> endings,
        IReadOnlyCollection<Candidate> candidates,
        Func<string, Guid, bool>? isRejected,
        out List<string> leftover)
    {
        leftover = [];
        var wholeKey = TextFold.Key(text);
        if (wholeKey.Length == 0)
        {
            return [];
        }

        // Only a confirmed name is known: a line typed as a product's own name still asks, since the Shelf may hold two products that read alike.
        var known = candidates.FirstOrDefault(c => c.Aliases.Any(a => TextFold.Key(a) == wholeKey));
        if (known is not null)
        {
            return [new ProductMatch(known.ProductId, known.Name, MatchKind.Known)];
        }

        // Each typed word is the English words the packs give it, or itself; both sides are cut to a stem so "egg" meets "eggs".
        var typed = words
            .Select(w => (Word: w.Folded, Keys: Keys(w.Folded, packs)))
            .ToList();

        var scored = new List<(Candidate Candidate, int Hits, int Size, List<string> Misses)>();
        foreach (var candidate in candidates)
        {
            if (isRejected is not null && isRejected(wholeKey, candidate.ProductId))
            {
                continue;
            }

            var best = (Hits: 0, Size: int.MaxValue, Misses: new List<string>());
            foreach (var name in new[] { candidate.Name }.Concat(candidate.Aliases))
            {
                var nameTokens = TextFold.Tokenize(name);
                var nameWords = nameTokens.SelectMany(t => LanguagePack.Stems(t.Folded, endings)).ToHashSet();
                var hits = typed.Where(t => t.Keys.Count > 0 && t.Keys.All(k => LanguagePack.Stems(k, endings).Overlaps(nameWords))).ToList();
                var size = nameTokens.Count;
                if (hits.Count > best.Hits || (hits.Count == best.Hits && hits.Count > 0 && size < best.Size))
                {
                    best = (hits.Count, size, typed.Except(hits).Select(t => t.Word).ToList());
                }
            }

            // At most half of the typed words may name nothing of the product, or the product is not what was meant.
            if (best.Hits > 0 && best.Hits >= best.Misses.Count)
            {
                scored.Add((candidate, best.Hits, best.Size, best.Misses));
            }
        }

        var ranked = scored.OrderByDescending(s => s.Hits).ThenBy(s => s.Size).ThenBy(s => s.Candidate.Name, StringComparer.Ordinal).ToList();
        if (ranked.Count == 0)
        {
            return [];
        }

        var clear = ranked.Count == 1 || ranked[0].Hits > ranked[1].Hits;
        leftover = clear ? ranked[0].Misses : [];
        return ranked.Take(MaxMatches)
            .Select((s, i) => new ProductMatch(s.Candidate.ProductId, s.Candidate.Name, i == 0 && clear ? MatchKind.Likely : MatchKind.Possible))
            .ToList();
    }

    private static List<string> Keys(string folded, IReadOnlyCollection<LanguagePack> packs)
    {
        var english = packs.Select(p => p.Translate(folded)).FirstOrDefault(t => t is not null);
        return english is null ? [folded] : TextFold.Tokenize(english).Select(t => t.Folded).ToList();
    }
}
