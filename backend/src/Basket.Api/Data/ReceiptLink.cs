namespace Basket.Api.Data;

/// <summary>
/// One pass that made shelf products out of receipt names bought on several trips and linked the earlier plain-text lines to them.
/// It is kept so an undo can find exactly what the pass linked. The first pass ever made (no row yet) reads the whole history; later
/// ones only the names of the receipts pulled that night, so a product the person deleted does not come back until it is bought again.
/// </summary>
public sealed class ReceiptLinkRun
{
    public Guid Id { get; set; }

    public DateTimeOffset RanAt { get; set; }

    public int ProductsCreated { get; set; }

    public int LinesLinked { get; set; }

    /// <summary>When the pass was undone; null while its links stand. An undone pass is still a row, so the whole history is not read again.</summary>
    public DateTimeOffset? UndoneAt { get; set; }
}

/// <summary>A trip line that a <see cref="ReceiptLinkRun"/> linked, with the product it was linked to; the undo sets the line's product back to null.</summary>
public sealed class ReceiptLinkedLine
{
    public Guid TripItemId { get; set; }

    public Guid RunId { get; set; }

    public Guid ProductId { get; set; }
}

/// <summary>A product a <see cref="ReceiptLinkRun"/> made, so the undo can take it off the shelf again.</summary>
public sealed class ReceiptLinkedProduct
{
    public Guid ProductId { get; set; }

    public Guid RunId { get; set; }
}
