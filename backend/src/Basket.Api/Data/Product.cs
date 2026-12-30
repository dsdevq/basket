using Basket.Api.Prices;

namespace Basket.Api.Data;

/// <summary>One thing the household buys, named the way they name it. Shops' own pages hang off it as listings.</summary>
public sealed class Product
{
    public const int MaxNameLength = 120;

    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public DateTimeOffset AddedAt { get; set; }

    public Guid AddedByUserId { get; set; }

    /// <summary>
    /// The product's barcode as a 14-digit GTIN (an EAN-13 gets a leading zero), or null when unknown. Barcodes are the
    /// strongest evidence the matcher has: a candidate carrying the same one is the same product. Unique across products.
    /// </summary>
    public string? Barcode { get; set; }
}

/// <summary>The page of one shop that sells a product: where the nightly job reads its price.</summary>
public sealed class StoreListing
{
    public const int MaxCategoryLength = 200;

    public const string CategorySeparator = " > ";

    public Guid Id { get; set; }

    public Guid ProductId { get; set; }

    public Store Store { get; set; }

    public string Url { get; set; } = string.Empty;

    /// <summary>The shop's own name for it, learned on the first successful read.</summary>
    public string? Title { get; set; }

    /// <summary>
    /// Where the shop shows this product's photo (an https address, never the bytes), kept from the last read that
    /// carried one. A read without a photo leaves it as it was.
    /// </summary>
    public string? ImageUrl { get; set; }

    /// <summary>
    /// Where the shop files it, from the breadcrumb of its page, outermost first and joined with <see cref="CategorySeparator"/>
    /// ("Chilled Food &gt; Milk"). Null until a reader has sent one; a later reading without one keeps it.
    /// </summary>
    public string? Category { get; set; }

    public DateTimeOffset AddedAt { get; set; }

    /// <summary>
    /// The combined-catalog row of this shop that this page is (the shop's product id in <see cref="Url"/>, see <c>CatalogLink</c>);
    /// null until the catalog has that product. Catalog readings of a linked page are mirrored into its <see cref="PriceObservation"/>s.
    /// </summary>
    public Guid? StoreProductId { get; set; }

    public DateTimeOffset? LastCheckedAt { get; set; }

    /// <summary>
    /// When this page was confirmed as the product's equivalent in this shop: a person pasted it or accepted a proposal, or basket's
    /// crew linked it (<see cref="LinkedByBasketAt"/> says which). A listing with a value here is a confirmed match: matching never
    /// replaces it, proposes beside it or lets a machine link a different page over it. Null for a page the fleet linked, which stays
    /// unconfirmed until a person says so (apply never touches a shop that has a page).
    /// </summary>
    public DateTimeOffset? ConfirmedAt { get; set; }

    /// <summary>
    /// When basket's crew linked this page (map-products apply) instead of a person. A crew link also sets <see cref="ConfirmedAt"/>, so
    /// everything that counts a confirmed equivalent counts it; this mark says it is open to Unlink. A person choosing a page clears it.
    /// </summary>
    public DateTimeOffset? LinkedByBasketAt { get; set; }

    /// <summary>The map-products run that made the crew link, for <c>map-products undo</c>; null when not crew-linked.</summary>
    public Guid? LinkRunId { get; set; }

    /// <summary>Why the last read did not produce a price; null when it did.</summary>
    public string? LastError { get; set; }
}

public enum CandidateStatus
{
    /// <summary>Suggested by the matcher; waiting for a person to confirm it.</summary>
    Proposed,

    /// <summary>
    /// A person said this page is not the product's equivalent. The row stays, so the same page is never proposed again
    /// and both users see the decision; it is not an open proposal and counts toward no limit.
    /// </summary>
    Rejected,

    /// <summary>
    /// A crew link took the product's page in this shop, so this proposal is set aside (<see cref="MatchCandidate.SettledByRunId"/>);
    /// Unlink or <c>map-products undo</c> makes it a proposal again. Not an open proposal and never proposed beside a link.
    /// </summary>
    Settled,
}

/// <summary>
/// A shop page the matcher thinks may be the equivalent of a product. Proposals live apart from <see cref="StoreListing"/>:
/// nothing reads prices from them and they change no confirmed match. A person confirming one (the match sheet) writes the
/// listing; rejecting one keeps the row as <see cref="CandidateStatus.Rejected"/>.
/// </summary>
public sealed class MatchCandidate
{
    public Guid Id { get; set; }

    public Guid ProductId { get; set; }

    public Store Store { get; set; }

    public string Url { get; set; } = string.Empty;

    /// <summary>The shop's own name for it, as the store search showed it.</summary>
    public string? Title { get; set; }

    /// <summary>The page's barcode (14-digit GTIN), when the search result carried one.</summary>
    public string? Barcode { get; set; }

    /// <summary>Why it was proposed: <c>barcode</c>, <c>name_size</c> or <c>name</c> (see <c>CandidateMatcher</c>).</summary>
    public string Basis { get; set; } = string.Empty;

    /// <summary>0-100; only an order for the sheet to show the likeliest first, never a probability.</summary>
    public int Score { get; set; }

    public CandidateStatus Status { get; set; }

    public DateTimeOffset ProposedAt { get; set; }

    /// <summary>The map-products run whose link set this proposal aside; null unless <see cref="Status"/> is <see cref="CandidateStatus.Settled"/>.</summary>
    public Guid? SettledByRunId { get; set; }
}

/// <summary>One dated price reading. One row per listing per Dublin day; a second read the same day replaces it.</summary>
public sealed class PriceObservation
{
    public Guid Id { get; set; }

    public Guid ListingId { get; set; }

    public DateOnly ObservedOn { get; set; }

    public DateTimeOffset ObservedAt { get; set; }

    public decimal? Price { get; set; }

    public decimal? WasPrice { get; set; }

    public decimal? LoyaltyPrice { get; set; }

    public string? LoyaltyScheme { get; set; }

    public string? PromoText { get; set; }

    public DateOnly? ValidFrom { get; set; }

    public DateOnly? ValidUntil { get; set; }

    public bool InStock { get; set; }
}

public enum PullOutcome
{
    /// <summary>Every linked product was read.</summary>
    Ok,

    /// <summary>Some were read, some were not.</summary>
    Partial,

    /// <summary>The shop's site refused automated access; basket does not try to get around it.</summary>
    Blocked,

    /// <summary>Nothing was read (site down, pages changed, unexpected error).</summary>
    Failed,
}

/// <summary>What a <see cref="PricePullRun"/> read: the shelf's linked pages, or the shop's whole catalog.</summary>
public enum RunKind
{
    /// <summary>The products on the shelf: the nightly pull of linked pages.</summary>
    Shelf,

    /// <summary>A sweep of the shop's whole range, closed on the server (<c>Listings</c> is the live catalog, <c>Read</c> what it listed).</summary>
    Sweep,
}

/// <summary>How one shop's part of one nightly run went. The page shows the latest one per shop.</summary>
public sealed class PricePullRun
{
    public Guid Id { get; set; }

    public Store Store { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset FinishedAt { get; set; }

    public PullOutcome Outcome { get; set; }

    /// <summary>Null on the rows written before the column existed: their kind is unknown and the catalog health view skips them.</summary>
    public RunKind? Kind { get; set; }

    public int Listings { get; set; }

    public int Read { get; set; }

    /// <summary>Where a sweep that cannot read the whole range in one night starts next (the Aldi sweep); null on other runs.</summary>
    public int? NextOffset { get; set; }

    public string? Message { get; set; }
}

/// <summary>
/// A price the household really paid, with its date. Filled from Lidl Plus receipts once the owner has connected Lidl Plus; one row
/// per product, shop and day.
/// </summary>
public sealed class PaidPrice
{
    public Guid Id { get; set; }

    public Guid ProductId { get; set; }

    public Store Store { get; set; }

    public DateOnly PaidOn { get; set; }

    /// <summary>When the receipt behind this price was printed; of the receipts of one day, the latest keeps its price.</summary>
    public DateTimeOffset? PaidAt { get; set; }

    public decimal Price { get; set; }

    /// <summary>True when <see cref="Price"/> is the price of a kilo (a weighed line); null for rows filed before the receipt's weight was kept, which read as a price per pack.</summary>
    public bool? IsWeight { get; set; }
}
