namespace Basket.Api.Data;

/// <summary>
/// The household's settings: one row, because there is one household per database. <see cref="Packs"/> are the ids of the language
/// packs that are on (comma separated, in the order they were turned on); basket's core names none of them.
/// </summary>
public sealed class HouseholdSetting
{
    public const int SingleId = 1;

    public int Id { get; set; } = SingleId;

    public string Packs { get; set; } = string.Empty;

    /// <summary>
    /// The slugs of the region's shops this household uses (comma separated). Null until the household chooses: every shop the
    /// region offers is on, including one a later version adds.
    /// </summary>
    public string? Shops { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
