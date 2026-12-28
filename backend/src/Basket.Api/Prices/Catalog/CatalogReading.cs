using Basket.Api.Data;
using Basket.Api.Matching;

namespace Basket.Api.Prices.Catalog;

/// <summary>
/// One catalog product as a sweep reads it, whichever shop it came from. Everything is optional on
/// the wire; <see cref="CatalogReading.TryCreate"/> decides what is usable. Prices are euro with at most cents.
/// </summary>
public sealed record CatalogItem(
    string? ExternalId,
    string? Url,
    string? Name,
    string? Brand = null,
    string? SizeText = null,
    decimal? UnitPrice = null,
    string? UnitPriceBasis = null,
    string? Barcode = null,
    string? Category = null,
    string? ImageUrl = null,
    decimal? Price = null,
    decimal? WasPrice = null,
    decimal? LoyaltyPrice = null,
    string? LoyaltyScheme = null,
    string? PromoText = null,
    DateOnly? ValidFrom = null,
    DateOnly? ValidUntil = null,
    bool? InStock = null);

/// <summary>What a product costs on the day it was read: the tuple whose change writes a <see cref="StoreProductPrice"/> row.</summary>
public sealed record CatalogPrice(
    decimal? Price,
    decimal? WasPrice,
    decimal? LoyaltyPrice,
    string? LoyaltyScheme,
    string? PromoText,
    DateOnly? ValidFrom,
    DateOnly? ValidUntil,
    bool InStock)
{
    /// <summary>The shop said nothing about a price and nothing about stock: a catalog entry without one (Lidl's in-store-only lines).</summary>
    public bool IsEmpty => Price is null && WasPrice is null && LoyaltyPrice is null && InStock
        && LoyaltyScheme is null && PromoText is null && ValidFrom is null && ValidUntil is null;
}

/// <summary>
/// A catalog product that passed every check and is in the shapes the tables hold: the one input of <see cref="CatalogRecorder"/>,
/// whether it came from a server-side sweep or a shop's own page.
/// </summary>
public sealed record CatalogReading(
    Store Store,
    string ExternalId,
    string Url,
    string Name,
    string? Brand,
    string? SizeText,
    ProductSize? Size,
    decimal? UnitPrice,
    string? UnitPriceBasis,
    string? Barcode,
    string? Category,
    string? ImageUrl,
    CatalogPrice Price)
{
    public static class Reasons
    {
        public const string ExternalIdInvalid = "external_id_invalid";
        public const string UrlInvalid = "url_invalid";
        public const string NoName = "no_name";
        public const string PriceInvalid = "price_invalid";
        public const string DatesInvalid = "dates_invalid";
    }

    /// <summary>The highest price a reading may carry, in euro.</summary>
    internal const decimal MaxPrice = 9999.99m;

    /// <summary>Absent, or a positive euro amount with at most cents.</summary>
    internal static bool IsMoney(decimal? value) =>
        value is null || (value > 0 && value <= MaxPrice && decimal.Round(value.Value, 2) == value);

    /// <summary>
    /// The reading for <paramref name="item"/>, or the stable reason it is unusable. A product with no price at all is fine
    /// (it is a catalog entry, not a price reading). The optional extras never cost the product: an unreadable size leaves it
    /// without one, a barcode that is not a valid GTIN or a photo address that is not a plain https one is dropped, so a
    /// wrong barcode can never be taken for evidence that two products are the same.
    /// </summary>
    public static bool TryCreate(Store store, CatalogItem item, out CatalogReading? reading, out string? reason)
    {
        reading = null;
        var externalId = UserNames.Clean(item.ExternalId, StoreProduct.MaxExternalIdLength + 1);
        if (externalId is null || externalId.Length > StoreProduct.MaxExternalIdLength)
        {
            reason = Reasons.ExternalIdInvalid;
            return false;
        }

        if (!Stores.TryNormalizeProductUrl(store, item.Url, out var url))
        {
            reason = Reasons.UrlInvalid;
            return false;
        }

        var name = UserNames.Clean(item.Name, StoreProduct.MaxNameLength);
        if (name is null)
        {
            reason = Reasons.NoName;
            return false;
        }

        if (!IsMoney(item.Price) || !IsMoney(item.WasPrice) || !IsMoney(item.LoyaltyPrice)
            || !IsMoney(item.UnitPrice))
        {
            reason = Reasons.PriceInvalid;
            return false;
        }

        if (item.ValidFrom is { } from && item.ValidUntil is { } until && from > until)
        {
            reason = Reasons.DatesInvalid;
            return false;
        }

        var sizeText = UserNames.Clean(item.SizeText, StoreProduct.MaxSizeTextLength);
        var scheme = item.LoyaltyPrice is null
            ? null
            : UserNames.Clean(item.LoyaltyScheme, 32) ?? (store.LoyaltyScheme() is { Length: > 0 } own ? own : null);
        reading = new CatalogReading(
            store,
            externalId,
            url.ToString(),
            name,
            UserNames.Clean(item.Brand, StoreProduct.MaxBrandLength),
            sizeText,
            ParseSize(sizeText) ?? ParseSize(name),
            item.UnitPrice,
            item.UnitPrice is null ? null : UserNames.Clean(item.UnitPriceBasis, StoreProduct.MaxUnitPriceBasisLength),
            Gtin.TryNormalize(item.Barcode, out var gtin) ? gtin : null,
            UserNames.Clean(item.Category, StoreListing.MaxCategoryLength),
            ImageUrls.TryNormalize(item.ImageUrl, out var image) ? image : null,
            new CatalogPrice(
                item.Price,
                item.WasPrice,
                item.LoyaltyPrice,
                scheme,
                UserNames.Clean(item.PromoText, 200),
                item.ValidFrom,
                item.ValidUntil,
                item.InStock ?? true));
        reason = null;
        return true;
    }

    private const decimal MaxSizeAmount = 10_000_000_000m;

    private static ProductSize? ParseSize(string? text)
    {
        try
        {
            return ProductSize.Parse(text) is { Amount: < MaxSizeAmount } size ? size : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }
}
