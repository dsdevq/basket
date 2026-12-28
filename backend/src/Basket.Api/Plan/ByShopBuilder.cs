using Basket.Api.Data;
using Basket.Api.Prices;
using Basket.Api.Walk;

namespace Basket.Api.Plan;

/// <summary>
/// One line bought at one shop: what the shop's usable offer charges for one pack (a card price or a multi-buy counts, as in the
/// plan), the deal behind it and the day the price was read. <see cref="Section"/> is where the shop keeps it, one of
/// <see cref="SeededSectionOrder.For"/> (the walk-order section its category falls in, "Other" when it has none).
/// <see cref="Price"/> is one pack; the line is <see cref="Quantity"/> of them and costs <see cref="Total"/>.
/// </summary>
public sealed record ByShopLine(
    Guid ItemId,
    string Text,
    decimal Price,
    string Deal,
    bool IsPromo,
    string? Card,
    string? PackSize,
    decimal? UnitPrice,
    string? Unit,
    DateOnly ObservedOn,
    string Section,
    int Quantity = 1)
{
    /// <summary>What the line costs: one pack times how many the list asks for.</summary>
    public decimal Total => Price * Quantity;
}

/// <summary>
/// The whole list priced at one shop. <see cref="Total"/> adds only the <see cref="Priced"/> lines (fresh, in stock, current); a
/// line the shop cannot price is in <see cref="Missing"/> with its reason and adds nothing, so a total is never a guess. It is
/// <see cref="Complete"/> when nothing is missing. <see cref="PacksDiffer"/> counts the priced lines whose pack is not the same at
/// every shop that prices them (or not known), so the total is not like for like on them. <see cref="Cheapest"/> marks the lowest
/// total among the complete shops.
/// </summary>
public sealed record ByShopStore(
    string Store,
    string StoreName,
    int Priced,
    decimal Total,
    bool Complete,
    bool Cheapest,
    DateOnly? OldestSeenOn,
    int PromoLines,
    int PacksDiffer,
    IReadOnlyList<string> Cards,
    IReadOnlyList<PlanBlocker> Missing);

/// <summary>
/// The lines bought at one shop in the split, with what they cost together, in the order that shop is walked: section by section
/// (<see cref="WalkOrders"/>), the order the lines were added within a section.
/// </summary>
public sealed record ByShopGroup(string Store, string StoreName, decimal Total, IReadOnlyList<ByShopLine> Lines);

/// <summary>
/// Every line at the shop the plan names best for it (lowest unit price), shop by shop. A line the plan names no best shop for is
/// <see cref="Unplaced"/> with the plan's flag as the reason, never given to a shop by guess. <see cref="Complete"/> when none is.
/// <see cref="VersusCheapest"/> is the split's total minus the cheapest complete shop's (negative: the split is cheaper), set only
/// when the split is complete and a complete shop exists. The split picks by value, so it can cost more than one shop whose packs
/// are smaller.
/// </summary>
public sealed record ByShopSplit(
    decimal Total,
    bool Complete,
    decimal? VersusCheapest,
    IReadOnlyList<ByShopGroup> Groups,
    IReadOnlyList<PlanBlocker> Unplaced);

public sealed record ByShopResponse(
    DateOnly AsOf,
    int StaleAfterDays,
    int LineCount,
    IReadOnlyList<ByShopStore> Stores,
    ByShopSplit Split);

/// <summary>
/// Sums the plan per shop. Pure and built only on <see cref="PlanResponse"/>: which shops price a line, at what, and which one is
/// best come from the plan's own rule, so nothing is priced twice and the two screens cannot disagree.
/// </summary>
public static class ByShopBuilder
{
    public static ByShopResponse Build(PlanResponse plan, WalkOrders? walk = null)
    {
        walk ??= WalkOrders.Seeded;
        var stores = Stores.Listed.Select(store => Store(store.Slug(), store.DisplayName(), plan.Items)).ToList();

        var cheapest = stores.Where(s => s.Complete).OrderBy(s => s.Total).Select(s => s.Store).FirstOrDefault();
        if (cheapest is not null)
        {
            stores = stores.Select(s => s.Store == cheapest ? s with { Cheapest = true } : s).ToList();
        }

        var split = Split(plan.Items, stores.FirstOrDefault(s => s.Cheapest), walk);
        return new ByShopResponse(plan.AsOf, plan.StaleAfterDays, plan.Items.Count, stores, split);
    }

    private static ByShopStore Store(string slug, string name, IReadOnlyList<PlanItem> items)
    {
        var priced = new List<(PlanItem Item, PlanStorePrice Entry)>();
        var missing = new List<PlanBlocker>();
        foreach (var item in items)
        {
            var entry = item.Stores.FirstOrDefault(s => s.Store == slug);
            if (Priced(item, slug) is { } usable)
            {
                priced.Add((item, usable));
            }
            else
            {
                missing.Add(new PlanBlocker(item.Id, item.Text, MissingReason(item, entry)));
            }
        }

        var seen = priced.Select(p => p.Entry.ObservedOn).OfType<DateOnly>().ToList();
        return new ByShopStore(
            slug,
            name,
            priced.Count,
            priced.Sum(p => p.Entry.Offer!.EachPrice * p.Item.Quantity),
            items.Count > 0 && missing.Count == 0,
            false,
            seen.Count > 0 ? seen.Min() : null,
            priced.Count(p => p.Entry.Offer!.IsPromo),
            priced.Count(p => PackDiffers(p.Item)),
            priced.Select(p => p.Entry.Offer!.Card).OfType<string>().Distinct().Order().ToList(),
            missing);
    }

    /// <summary>
    /// What a shop charges for a line today: its entry when the plan calls it priced there (fresh, in stock, offer current), else
    /// null. The one rule for "this shop prices this line", shared with the two-shop split.
    /// </summary>
    internal static PlanStorePrice? Priced(PlanItem item, string slug) =>
        item.Stores.FirstOrDefault(s => s.Store == slug) is { State: PlanStoreStates.Priced, Offer: not null } entry ? entry : null;

    /// <summary>The line's own reason when it is free text; otherwise what this shop says about it, or that it has no page for it.</summary>
    private static string MissingReason(PlanItem item, PlanStorePrice? entry) =>
        item.Flag == PlanFlags.Unmatched ? PlanFlags.Unmatched : entry?.State ?? PlanStoreStates.NotLinked;

    /// <summary>Several shops price the line and their packs are not all the same known size.</summary>
    private static bool PackDiffers(PlanItem item)
    {
        var packs = item.Stores
            .Where(s => s.State == PlanStoreStates.Priced && s.Offer is not null)
            .Select(s => s.Offer!.PackSize)
            .ToList();
        return packs.Count > 1 && (packs.Any(p => p is null) || packs.Distinct().Count() > 1);
    }

    private static ByShopSplit Split(IReadOnlyList<PlanItem> items, ByShopStore? cheapest, WalkOrders walk)
    {
        var groups = new List<ByShopGroup>();
        var unplaced = new List<PlanBlocker>();
        foreach (var store in Stores.Listed)
        {
            var slug = store.Slug();
            var lines = items
                .Where(i => i.BestStore == slug)
                .Select(i => Line(i, i.Stores.Single(s => s.Store == slug)))
                .ToList();
            if (lines.Count > 0)
            {
                groups.Add(Group(store, lines, walk));
            }
        }

        foreach (var item in items.Where(i => i.BestStore is null))
        {
            unplaced.Add(new PlanBlocker(item.Id, item.Text, item.Flag ?? PlanFlags.NoPrice));
        }

        var total = groups.Sum(g => g.Total);
        var complete = items.Count > 0 && unplaced.Count == 0;
        return new ByShopSplit(total, complete, complete && cheapest is not null ? total - cheapest.Total : null, groups, unplaced);
    }

    /// <summary>
    /// One shop's group with its lines in walk order. The sort is stable, so within a section the lines stay in the order they were
    /// added to the list. The one place the walk is applied, shared with the two-shop split. The order is the shop's learned one
    /// where it has enough trips (<see cref="WalkOrders"/>), the seeded one where not.
    /// </summary>
    internal static ByShopGroup Group(Store store, IEnumerable<ByShopLine> lines, WalkOrders walk)
    {
        var ordered = lines.OrderBy(l => walk.RankOfSection(store, l.Section)).ToList();
        return new ByShopGroup(store.Slug(), store.DisplayName(), ordered.Sum(l => l.Total), ordered);
    }

    internal static ByShopLine Line(PlanItem item, PlanStorePrice entry)
    {
        var offer = entry.Offer!;
        return new ByShopLine(
            item.Id,
            item.Text,
            offer.EachPrice,
            offer.Deal,
            offer.IsPromo,
            offer.Card,
            offer.PackSize,
            offer.UnitPrice,
            offer.Unit,
            offer.ObservedOn,
            SeededSectionOrder.SectionOf(entry.Category),
            item.Quantity);
    }
}
