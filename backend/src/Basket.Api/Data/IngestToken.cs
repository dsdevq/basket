namespace Basket.Api.Data;

/// <summary>
/// A credential the owner issued for the PC-side price reader, removed on the Lidl-first vision. Nothing issues or checks
/// one now: the table stays with its rows (a later change drops it).
/// </summary>
public sealed class IngestToken
{
    /// <summary>Lower-case hex SHA-256 of the raw token.</summary>
    public string TokenHash { get; set; } = string.Empty;

    public Guid Id { get; set; }

    /// <summary>What the owner calls the reader this token is for, to tell tokens apart.</summary>
    public string? Label { get; set; }

    public Guid CreatedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
