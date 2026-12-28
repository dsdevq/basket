namespace Basket.Api.Data;

/// <summary>
/// A row of the retired invite links (one-time passkey registration). Nothing creates or reads invites any more: the org
/// sign-in is the only way in. The table stays until its owner drops it (docs/decisions.md).
/// </summary>
public sealed class Invite
{
    public Guid Id { get; set; }

    /// <summary>Lower-case hex SHA-256 of the raw token.</summary>
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>The role the link granted when it was issued.</summary>
    public string Role { get; set; } = Roles.Member;

    /// <summary>The label the owner gave the link when it was minted. Not the invitee's own name.</summary>
    public string? Label { get; set; }

    /// <summary>Null for a link minted by the first-run bootstrap token.</summary>
    public Guid? CreatedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? ConsumedAt { get; set; }

    public Guid? ConsumedByUserId { get; set; }
}
