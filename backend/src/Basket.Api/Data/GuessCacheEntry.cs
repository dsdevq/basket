namespace Basket.Api.Data;

/// <summary>
/// The answer to one Guess, kept per normalised words (<c>TextFold.Key</c>) so the same words cost one model call a month, not one a tap.
/// <see cref="Answer"/> is the JSON of the catalogue ids the guess named; an old entry is read as no entry.
/// </summary>
public sealed class GuessCacheEntry
{
    public const int MaxKeyLength = 200;

    public string Key { get; set; } = string.Empty;

    public string Answer { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>One call to the model: what bounds the daily cap and what the token log reports. No words and no person are kept here.</summary>
public sealed class GuessCall
{
    public Guid Id { get; set; }

    public DateTimeOffset At { get; set; }

    public string Model { get; set; } = string.Empty;

    public int InputTokens { get; set; }

    public int OutputTokens { get; set; }
}
