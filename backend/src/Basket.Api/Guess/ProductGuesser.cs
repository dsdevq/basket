namespace Basket.Api.Guess;

/// <summary>What a guess is asked: the words a person typed on the list, nothing else. Never who wrote them.</summary>
public sealed record GuessQuestion(string Words);

/// <summary>What a provider spent on one guess, for the log and the daily cap.</summary>
public sealed record GuessUsage(string Model, int InputTokens, int OutputTokens);

/// <summary>
/// What a provider answers: catalogue products (<c>StoreProduct</c> ids), the best guess first when it is sure, and up to two others.
/// Nothing in <see cref="Best"/> and <see cref="Others"/> means none fits.
/// </summary>
public sealed record GuessAnswer(Guid? Best, IReadOnlyList<Guid> Others, GuessUsage Usage);

/// <summary>
/// The plugin behind the Guess button. A provider finds products for typed words with whatever it likes, but only through
/// <see cref="IGuessCatalogue"/>: basket's own catalogue, never a shop. A household with no provider registered has no Guess button.
/// </summary>
public interface IProductGuesser
{
    Task<GuessAnswer> GuessAsync(GuessQuestion question, IGuessCatalogue catalogue, CancellationToken ct);
}

/// <summary>A provider could not answer: the service failed, refused or ran out of turns. The message is safe to log.</summary>
public sealed class GuessFailedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>One catalogue product as a provider sees it: names and a price, no photo, no address, no barcode.</summary>
public sealed record GuessHit(Guid Id, string Shop, string Name, string? Brand, string? Size, decimal? Price);

public sealed record GuessDetail(Guid Id, string Shop, string Name, string? Brand, string? Size, decimal? Price, decimal? UnitPrice, string? UnitPriceBasis, string? Category);

/// <summary>The only door a provider has to products: search and read, over what the nightly sweeps keep.</summary>
public interface IGuessCatalogue
{
    /// <summary>The region's main shop's matches first, then each other shop's.</summary>
    Task<IReadOnlyList<GuessHit>> SearchAsync(string query, CancellationToken ct);

    Task<GuessDetail?> ReadAsync(Guid id, CancellationToken ct);
}
