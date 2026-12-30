using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Basket.Api.Language;

/// <summary>The file a pack ships as <c>Language/Packs/{id}/pack.json</c>. Public grocery words only, never a household's own list.</summary>
public sealed class PackFile
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>Grocery words of the language to the English words of a product's name: <c>"яйця": "eggs"</c>. A value may be several words.</summary>
    public Dictionary<string, string> Words { get; set; } = [];

    /// <summary>Weight and volume words to a unit key (kg, g, l, ml, lb, oz): "2 кг" is an amount.</summary>
    public Dictionary<string, string> Amounts { get; set; } = [];

    /// <summary>Words that count packs or pieces: "2 шт", "2 пачки" is a quantity of 2.</summary>
    public List<string> Counts { get; set; } = [];

    /// <summary>Inflection endings, so "яйця" and "яйцем" are one word. Only a word with at least <see cref="LanguagePack.MinStem"/> letters left is cut.</summary>
    public List<string> Endings { get; set; } = [];

    /// <summary>Words or phrases that make a receipt line a payment, a person or a tax line and not a product ("card payment", "cashier"). A phrase is matched as whole words, in any letter case.</summary>
    public List<string> ReceiptNoise { get; set; } = [];

    /// <summary>Whether a household that never chose has this pack on. English ships on, since its unit and count words ("2 kg") are what product names use.</summary>
    public bool Default { get; set; }
}

/// <summary>A pack read for use: every word folded, with an index by stem for words in a form the pack does not list.</summary>
public sealed class LanguagePack
{
    public const int MinStem = 3;

    private readonly Dictionary<string, string> _words = [];
    private readonly Dictionary<string, string> _wordsByStem = [];
    private readonly Dictionary<string, string> _amounts = [];
    private readonly HashSet<string> _counts = [];

    public LanguagePack(PackFile file)
    {
        Id = file.Id;
        Name = file.Name;
        Default = file.Default;
        Endings = file.Endings.Select(TextFold.Fold).Where(e => e.Length > 0).Distinct().OrderByDescending(e => e.Length).ToList();
        foreach (var (word, key) in file.Words)
        {
            var folded = TextFold.Fold(word);
            _words.TryAdd(folded, key);
            foreach (var stem in Stems(folded, Endings))
            {
                _wordsByStem.TryAdd(stem, key);
            }
        }

        foreach (var (word, key) in file.Amounts)
        {
            var folded = TextFold.Fold(word);
            _amounts.TryAdd(folded, key);
        }

        foreach (var word in file.Counts)
        {
            _counts.Add(TextFold.Fold(word));
        }

        ReceiptNoise = file.ReceiptNoise.Select(TextFold.Fold).Where(p => p.Length > 0).Distinct().ToList();
    }

    public string Id { get; }

    public string Name { get; }

    public bool Default { get; }

    public IReadOnlyList<string> Endings { get; }

    /// <summary>The pack's receipt noise phrases, folded.</summary>
    public IReadOnlyList<string> ReceiptNoise { get; }

    /// <summary>The English words a folded word means in this pack, exact first and then by stem; null when the pack does not know it.</summary>
    public string? Translate(string folded)
    {
        if (_words.TryGetValue(folded, out var exact))
        {
            return exact;
        }

        return Stems(folded, Endings).Select(stem => _wordsByStem.GetValueOrDefault(stem)).FirstOrDefault(words => words is not null);
    }

    public string? AmountUnit(string folded) => _amounts.GetValueOrDefault(folded);

    public bool IsCount(string folded) => _counts.Contains(folded);

    /// <summary>
    /// The word and the word cut by each listed ending that leaves at least <see cref="MinStem"/> letters, so "apples" meets "apple"
    /// (cut by s) and "apple" meets "apples" whichever ending a language lists.
    /// </summary>
    public static HashSet<string> Stems(string folded, IEnumerable<string> endings)
    {
        var stems = new HashSet<string> { folded };
        foreach (var ending in endings)
        {
            if (folded.Length - ending.Length >= MinStem && folded.EndsWith(ending, StringComparison.Ordinal))
            {
                stems.Add(folded[..^ending.Length]);
            }
        }

        return stems;
    }
}

/// <summary>
/// Every pack shipped in the app. A pack is a folder under <c>Language/Packs</c> holding a <c>pack.json</c>; the project file embeds
/// every such file, so adding a language is adding a folder and touches no core code.
/// </summary>
public static class LanguagePacks
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip };

    private static readonly Lazy<IReadOnlyDictionary<string, LanguagePack>> Loaded = new(Load);

    public static IReadOnlyCollection<LanguagePack> All => Loaded.Value.Values.ToList();

    public static LanguagePack? Find(string id) => Loaded.Value.GetValueOrDefault(id);

    private static IReadOnlyDictionary<string, LanguagePack> Load()
    {
        var assembly = typeof(LanguagePacks).Assembly;
        var packs = new SortedDictionary<string, LanguagePack>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Basket.LanguagePacks.", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            var file = JsonSerializer.Deserialize<PackFile>(stream, Json)
                ?? throw new InvalidOperationException($"Language pack {name} is empty.");
            if (string.IsNullOrWhiteSpace(file.Id))
            {
                throw new InvalidOperationException($"Language pack {name} has no id.");
            }

            packs[file.Id] = new LanguagePack(file);
        }

        return packs;
    }
}
