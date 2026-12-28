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
}

/// <summary>A pack read for use: every word folded, with an index by stem for words in a form the pack does not list.</summary>
public sealed class LanguagePack
{
    public const int MinStem = 3;

    private readonly Dictionary<string, string> _words = [];
    private readonly Dictionary<string, string> _wordsByStem = [];
    private readonly Dictionary<string, string> _amounts = [];
    private readonly HashSet<string> _counts = [];
    private readonly HashSet<string> _amountStems = [];
    private readonly HashSet<string> _countStems = [];

    public LanguagePack(PackFile file)
    {
        Id = file.Id;
        Name = file.Name;
        Endings = file.Endings.Select(TextFold.Fold).Where(e => e.Length > 0).Distinct().OrderByDescending(e => e.Length).ToList();
        foreach (var (word, key) in file.Words)
        {
            var folded = TextFold.Fold(word);
            _words.TryAdd(folded, key);
            _wordsByStem.TryAdd(Stem(folded, Endings), key);
        }

        foreach (var (word, key) in file.Amounts)
        {
            var folded = TextFold.Fold(word);
            _amounts.TryAdd(folded, key);
            _amountStems.Add(folded);
        }

        foreach (var word in file.Counts)
        {
            _counts.Add(TextFold.Fold(word));
        }
    }

    public string Id { get; }

    public string Name { get; }

    public IReadOnlyList<string> Endings { get; }

    /// <summary>The English words a folded word means in this pack, exact first and then by stem; null when the pack does not know it.</summary>
    public string? Translate(string folded) =>
        _words.TryGetValue(folded, out var exact) ? exact
        : _wordsByStem.TryGetValue(Stem(folded, Endings), out var byStem) ? byStem
        : null;

    public string? AmountUnit(string folded) => _amounts.GetValueOrDefault(folded);

    public bool IsCount(string folded) => _counts.Contains(folded);

    /// <summary>The word without its longest listed ending, when at least <see cref="MinStem"/> letters stay.</summary>
    public static string Stem(string folded, IEnumerable<string> endings)
    {
        foreach (var ending in endings)
        {
            if (folded.Length - ending.Length >= MinStem && folded.EndsWith(ending, StringComparison.Ordinal))
            {
                return folded[..^ending.Length];
            }
        }

        return folded;
    }
}

/// <summary>
/// Every pack shipped in the app. A pack is a folder under <c>Language/Packs</c> holding a <c>pack.json</c>; the project file embeds
/// every such file, so adding a language is adding a folder and touches no core code.
/// </summary>
public static class LanguagePacks
{
    public const string English = "en";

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
