namespace Basket.Api.Receipts;

/// <summary>One line a reader found on a receipt. <see cref="Quantity"/> is a count, or kilograms for a weighed line; <see cref="Price"/> is what the whole line came to.</summary>
public sealed record ReceiptLineRead(string Name, decimal Quantity, decimal Price);

/// <param name="Total">What the receipt says it came to; null when the reader could not find it.</param>
/// <param name="Date">The receipt's own date; null when the reader could not find it.</param>
/// <param name="Usage">What the read cost, for a reader that reaches a model; null for one that does not.</param>
public sealed record ReceiptReading(IReadOnlyList<ReceiptLineRead> Lines, decimal? Total, DateOnly? Date, ReceiptUsage? Usage);

public sealed record ReceiptUsage(string Model, int InputTokens, int OutputTokens);

/// <summary>The photo as it was sent: held in memory for the read and then dropped; nothing keeps it.</summary>
public sealed record ReceiptImage(byte[] Bytes, string MediaType);

/// <summary>The reader could not read the receipt: the service failed, refused it or answered nothing usable.</summary>
public sealed class ReceiptReadException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// A reader plugin: turns a photo of a receipt into lines and a total. A reader that reaches a model returns its
/// <see cref="ReceiptUsage"/>, which counts against the day's cap; one that works inside the image would return none.
/// Registered readers are the ones the app offers: an install without a key registers no model reader.
/// </summary>
public interface IReceiptReader
{
    string Id { get; }

    string Name { get; }

    Task<ReceiptReading> ReadAsync(ReceiptImage image, CancellationToken ct);
}
