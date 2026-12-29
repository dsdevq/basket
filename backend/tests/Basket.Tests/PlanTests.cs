using System.Net.Http.Json;
using System.Text.Json;
using Basket.Api.Data;
using Basket.Api.Plan;
using Basket.Api.Prices;
using Basket.Api.Prices.Promotions;
using Basket.Tests.Support;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Basket.Tests;

/// <summary>The plan: the best shop per open line, whether one shop covers the list, and the lines flagged instead of guessed.</summary>
public sealed class PlanTests : IClassFixture<BasketFactory>
{
    private static readonly DateOnly Today = new(2026, 11, 10);

    private readonly BasketFactory _factory;

    public PlanTests(BasketFactory factory) => _factory = factory;

    private sealed class Shelf(DateOnly? today = null)
    {
        private readonly List<Product> _products = [];
        private readonly List<StoreListing> _listings = [];
        private readonly Dictionary<Guid, PriceObservation> _latest = [];
        private readonly List<ListItem> _lines = [];
        private readonly Dictionary<(Guid, Store), PaidPrice> _paid = [];

        public Product Product(string name)
        {
            var product = new Product { Id = Guid.NewGuid(), Name = name, AddedAt = DateTimeOffset.UtcNow };
            _products.Add(product);
            return product;
        }

        public void Read(Product product, Store store, Action<PriceObservation> reading, DateOnly? observedOn = null, string? title = null, string? category = null)
        {
            var listing = Link(product, store, title);
            listing.Category = category;
            var observation = new PriceObservation { Id = Guid.NewGuid(), ListingId = listing.Id, ObservedOn = observedOn ?? Today, InStock = true };
            reading(observation);
            _latest[listing.Id] = observation;
        }

        public StoreListing Link(Product product, Store store, string? title = null)
        {
            var listing = new StoreListing { Id = Guid.NewGuid(), ProductId = product.Id, Store = store, Url = "https://example.test/" + Guid.NewGuid(), Title = title };
            _listings.Add(listing);
            return listing;
        }

        public ListItem Line(Product product, Store? picked = null)
        {
            var line = new ListItem { Id = Guid.NewGuid(), Text = product.Name, ProductId = product.Id, Store = picked, AddedAt = DateTimeOffset.UtcNow.AddSeconds(_lines.Count) };
            _lines.Add(line);
            return line;
        }

        public ListItem FreeText(string text)
        {
            var line = new ListItem { Id = Guid.NewGuid(), Text = text, AddedAt = DateTimeOffset.UtcNow.AddSeconds(_lines.Count) };
            _lines.Add(line);
            return line;
        }

        /// <summary>The plan with one open line for the product; the line is added before the plan is built.</summary>
        public PlanItem PlanFor(Product product)
        {
            var line = Line(product);
            return Build().Items.Single(i => i.Id == line.Id);
        }

        public void Paid(Product product, decimal price, DateOnly paidOn, bool perKilo = false) =>
            _paid[(product.Id, Store.Lidl)] = new PaidPrice { Id = Guid.NewGuid(), ProductId = product.Id, Store = Store.Lidl, Price = price, PaidOn = paidOn, IsWeight = perKilo };

        public PlanResponse Build() =>
            PlanBuilder.Build(_lines, _products.ToDictionary(p => p.Id), _listings.ToLookup(l => l.ProductId), _latest, today ?? Today, _paid);
    }

    private static PlanItem Of(PlanResponse plan, ListItem line) => plan.Items.Single(i => i.Id == line.Id);

    private static PlanStorePrice At(PlanItem item, string store) => item.Stores.Single(s => s.Store == store);

    // ---- best store ---------------------------------------------------------------------------------------------

    [Fact]
    public void The_best_store_is_the_cheapest_on_the_unit_price_not_on_the_pack_price()
    {
        var shelf = new Shelf();
        var milk = shelf.Product("Whole milk");
        var line = shelf.Line(milk);
        shelf.Read(milk, Store.Lidl, o => o.Price = 1.20m, title: "Milk 1L"); // 1.20/l
        shelf.Read(milk, Store.Aldi, o => { o.Price = 2.20m; o.LoyaltyPrice = 2.00m; o.LoyaltyScheme = "Clubcard"; }, title: "Milk 2L"); // card 2.00 for 2 L: 1.00/l, a dearer pack with a cheaper litre

        var item = Of(shelf.Build(), line);

        item.Flag.Should().BeNull();
        item.BestStore.Should().Be("aldi");
        item.Stores.Select(s => (s.Store, s.Best)).Should().Equal(("lidl", false), ("aldi", true));
        At(item, "aldi").Offer!.Card.Should().Be("Clubcard");
        At(item, "aldi").Offer!.UnitPrice.Should().Be(1.00m);
    }

    [Fact]
    public void Each_store_carries_its_observed_date_promo_and_was_price()
    {
        var shelf = new Shelf();
        var rice = shelf.Product("Rice 1kg");
        var line = shelf.Line(rice);
        shelf.Read(rice, Store.Lidl, o => { o.Price = 2.00m; o.WasPrice = 2.50m; o.PromoText = "Lidl Plus offer"; }, observedOn: Today.AddDays(-2));

        var lidl = At(Of(shelf.Build(), line), "lidl");

        lidl.State.Should().Be(PlanStoreStates.Priced);
        lidl.ObservedOn.Should().Be(Today.AddDays(-2));
        lidl.Price.Should().Be(2.00m);
        lidl.WasPrice.Should().Be(2.50m);
        lidl.PromoText.Should().Be("Lidl Plus offer");
    }

    [Fact]
    public void A_single_priced_store_is_the_best_even_without_a_pack_size()
    {
        var shelf = new Shelf();
        var skewers = shelf.Product("Chicken skewers");
        var line = shelf.Line(skewers);
        shelf.Read(skewers, Store.Lidl, o => o.Price = 2.19m);

        Of(shelf.Build(), line).BestStore.Should().Be("lidl");
    }

    [Fact]
    public void Shops_that_cannot_be_set_side_by_side_name_no_best_store()
    {
        var shelf = new Shelf();
        var skewers = shelf.Product("Chicken skewers");
        var line = shelf.Line(skewers);
        shelf.Read(skewers, Store.Lidl, o => o.Price = 2.19m); // no size anywhere
        shelf.Read(skewers, Store.Aldi, o => o.Price = 2.50m);

        var item = Of(shelf.Build(), line);

        item.Flag.Should().Be(PlanFlags.NotComparable);
        item.BestStore.Should().BeNull();
        item.Stores.Should().OnlyContain(s => s.State == PlanStoreStates.Priced && !s.Best);
    }

    [Fact]
    public void A_stale_shop_is_shown_but_never_the_best()
    {
        var shelf = new Shelf();
        var rice = shelf.Product("Basmati rice 1kg");
        var line = shelf.Line(rice);
        shelf.Read(rice, Store.Lidl, o => o.Price = 2.00m);
        shelf.Read(rice, Store.Aldi, o => o.Price = 0.50m, observedOn: Today.AddDays(-(PromotionBuilder.StaleAfterDays + 1)));

        var item = Of(shelf.Build(), line);

        item.BestStore.Should().Be("lidl");
        At(item, "aldi").State.Should().Be(PlanStoreStates.Stale);
        At(item, "aldi").ObservedOn.Should().Be(Today.AddDays(-(PromotionBuilder.StaleAfterDays + 1)));
    }

    [Fact]
    public void A_cheaper_out_of_stock_shop_is_shown_but_never_the_best()
    {
        var shelf = new Shelf();
        var rice = shelf.Product("Basmati rice 1kg");
        var line = shelf.Line(rice);
        shelf.Read(rice, Store.Lidl, o => o.Price = 2.00m);
        shelf.Read(rice, Store.Aldi, o => { o.Price = 0.40m; o.InStock = false; });

        var item = Of(shelf.Build(), line);

        item.BestStore.Should().Be("lidl");
        At(item, "aldi").State.Should().Be(PlanStoreStates.OutOfStock);
    }

    // ---- flagged lines ------------------------------------------------------------------------------------------

    [Fact]
    public void A_free_text_line_is_unmatched_and_never_guessed_from_its_words()
    {
        var shelf = new Shelf();
        var milk = shelf.Product("Whole milk");
        shelf.Read(milk, Store.Lidl, o => o.Price = 1.20m, title: "Milk 1L");
        var line = shelf.FreeText("whole milk");

        var item = Of(shelf.Build(), line);

        item.Flag.Should().Be(PlanFlags.Unmatched);
        item.ProductId.Should().BeNull();
        item.BestStore.Should().BeNull();
        item.Stores.Should().BeEmpty();
    }

    [Fact]
    public void A_line_whose_product_is_gone_is_unmatched()
    {
        var shelf = new Shelf();
        var line = shelf.Line(new Product { Id = Guid.NewGuid(), Name = "Deleted", AddedAt = DateTimeOffset.UtcNow });

        Of(shelf.Build(), line).Flag.Should().Be(PlanFlags.Unmatched);
    }

    [Fact]
    public void A_product_with_no_usable_price_anywhere_is_flagged_no_price()
    {
        var shelf = new Shelf();
        var unlinked = shelf.Product("Unlinked");
        var neverRead = shelf.Product("Never read");
        shelf.Link(neverRead, Store.Lidl);
        var notListed = shelf.Product("No price listed");
        shelf.Read(notListed, Store.Aldi, _ => { });
        var upcoming = shelf.Product("Starts later");
        shelf.Read(upcoming, Store.Aldi, o => { o.Price = 1.00m; o.ValidFrom = Today.AddDays(2); });
        var ended = shelf.Product("Ended");
        shelf.Read(ended, Store.Lidl, o => { o.Price = 1.00m; o.ValidUntil = Today.AddDays(-1); });
        var lines = new[] { unlinked, neverRead, notListed, upcoming, ended }.Select(p => shelf.Line(p)).ToList();

        var plan = shelf.Build();

        lines.Should().OnlyContain(l => Of(plan, l).Flag == PlanFlags.NoPrice && Of(plan, l).BestStore == null);
        Of(plan, lines[0]).Stores.Should().BeEmpty();
        At(Of(plan, lines[1]), "lidl").State.Should().Be(PlanStoreStates.NotRead);
        At(Of(plan, lines[2]), "aldi").State.Should().Be(PlanStoreStates.NoPrice);
        At(Of(plan, lines[3]), "aldi").State.Should().Be(PlanStoreStates.Upcoming);
        At(Of(plan, lines[4]), "lidl").State.Should().Be(PlanStoreStates.Ended);
    }

    [Fact]
    public void An_expired_offer_is_not_used_by_the_plan_and_one_ending_today_still_is()
    {
        var shelf = new Shelf();
        var lager = shelf.Product("Lager 620ml");
        var line = shelf.Line(lager);
        shelf.Read(lager, Store.Lidl, o => o.Price = 3.00m);
        shelf.Read(lager, Store.Aldi, o => { o.Price = 1.00m; o.PromoText = "Weekly offer"; o.ValidUntil = Today.AddDays(-1); });

        var expired = Of(shelf.Build(), line);

        expired.BestStore.Should().Be("lidl");
        At(expired, "aldi").State.Should().Be(PlanStoreStates.Ended);

        var other = new Shelf();
        var stout = other.Product("Stout 500ml");
        var stoutLine = other.Line(stout);
        other.Read(stout, Store.Lidl, o => o.Price = 3.00m);
        other.Read(stout, Store.Aldi, o => { o.Price = 1.00m; o.PromoText = "Weekly offer"; o.ValidUntil = Today; });

        Of(other.Build(), stoutLine).BestStore.Should().Be("aldi");
    }

    [Fact]
    public void When_the_newest_price_is_older_than_the_window_the_line_is_stale_with_no_best_store()
    {
        var shelf = new Shelf();
        var rice = shelf.Product("Rice 1kg");
        var line = shelf.Line(rice);
        shelf.Read(rice, Store.Lidl, o => o.Price = 2.00m, observedOn: Today.AddDays(-(PromotionBuilder.StaleAfterDays + 1)));
        shelf.Read(rice, Store.Aldi, o => o.Price = 1.00m, observedOn: Today.AddDays(-9));

        var item = Of(shelf.Build(), line);

        item.Flag.Should().Be(PlanFlags.Stale);
        item.BestStore.Should().BeNull();
        item.Stores.Should().OnlyContain(s => s.State == PlanStoreStates.Stale);
    }

    [Fact]
    public void A_price_exactly_at_the_window_is_still_fresh()
    {
        var shelf = new Shelf();
        var rice = shelf.Product("Rice 1kg");
        var line = shelf.Line(rice);
        shelf.Read(rice, Store.Lidl, o => o.Price = 2.00m, observedOn: Today.AddDays(-PromotionBuilder.StaleAfterDays));

        Of(shelf.Build(), line).BestStore.Should().Be("lidl");
    }

    [Fact]
    public void A_line_priced_only_by_out_of_stock_products_is_flagged_out_of_stock()
    {
        var shelf = new Shelf();
        var rice = shelf.Product("Rice 1kg");
        var line = shelf.Line(rice);
        shelf.Read(rice, Store.Lidl, o => { o.Price = 2.00m; o.InStock = false; });

        var item = Of(shelf.Build(), line);

        item.Flag.Should().Be(PlanFlags.OutOfStock);
        item.BestStore.Should().BeNull();
    }

    // ---- single-store coverage ----------------------------------------------------------------------------------

    [Fact]
    public void One_store_pricing_every_line_is_named_with_the_stores_that_do()
    {
        var shelf = new Shelf();
        var milk = shelf.Product("Milk 1L");
        var bread = shelf.Product("Pan 800g");
        shelf.Line(milk);
        shelf.Line(bread);
        shelf.Read(milk, Store.Lidl, o => o.Price = 1.00m);
        shelf.Read(milk, Store.Aldi, o => o.Price = 1.20m);
        shelf.Read(bread, Store.Lidl, o => o.Price = 1.60m);
        shelf.Read(bread, Store.Aldi, o => o.Price = 1.10m); // cheapest bread

        var coverage = shelf.Build().Coverage;

        coverage.SingleStore.Should().BeTrue();
        coverage.CoveredBy.Should().Equal("lidl", "aldi");
        coverage.Store.Should().Be("lidl", "lidl is best for the milk and aldi for the bread, so the tie goes to the first shop in order");
        coverage.ClosestStore.Should().BeNull();
        coverage.Blockers.Should().BeEmpty();
    }

    [Fact]
    public void Among_the_covering_stores_the_one_that_is_best_for_most_lines_is_named()
    {
        var shelf = new Shelf();
        var milk = shelf.Product("Milk 1L");
        var bread = shelf.Product("Pan 800g");
        shelf.Line(milk);
        shelf.Line(bread);
        shelf.Read(milk, Store.Lidl, o => o.Price = 1.20m);
        shelf.Read(milk, Store.Aldi, o => o.Price = 1.00m);
        shelf.Read(bread, Store.Lidl, o => o.Price = 1.50m);
        shelf.Read(bread, Store.Aldi, o => o.Price = 1.40m);

        shelf.Build().Coverage.Store.Should().Be("aldi");
    }

    [Fact]
    public void When_no_store_prices_everything_the_closest_one_and_the_lines_it_cannot_price_are_named()
    {
        var shelf = new Shelf();
        var candles = shelf.FreeText("birthday candles");
        var milk = shelf.Product("Milk 1L");
        var bread = shelf.Product("Pan 800g");
        var eggs = shelf.Product("Eggs 12 pack");
        var butter = shelf.Product("Butter 250g");
        var salt = shelf.Product("Salt 1kg");
        foreach (var product in new[] { milk, bread, eggs, butter, salt })
        {
            shelf.Line(product);
        }

        shelf.Read(milk, Store.Lidl, o => o.Price = 1.20m);
        shelf.Read(milk, Store.Aldi, o => o.Price = 1.00m);
        shelf.Read(bread, Store.Lidl, o => o.Price = 1.50m);
        shelf.Link(bread, Store.Aldi); // linked but never read
        shelf.Read(eggs, Store.Aldi, o => o.Price = 3.00m);
        shelf.Read(butter, Store.Aldi, o => o.Price = 2.00m);
        shelf.Link(salt, Store.Aldi); // priced nowhere

        var plan = shelf.Build();

        plan.Coverage.SingleStore.Should().BeFalse();
        plan.Coverage.Store.Should().BeNull();
        plan.Coverage.CoveredBy.Should().BeEmpty();
        plan.Coverage.ClosestStore.Should().Be("aldi", "aldi prices milk, eggs and butter; lidl only milk and bread");
        plan.Coverage.Blockers.Select(b => (b.ItemId, b.Reason)).Should().Equal(
            (candles.Id, PlanFlags.Unmatched),
            (plan.Items.Single(i => i.ProductName == "Pan 800g").Id, PlanStoreStates.NotRead),
            (plan.Items.Single(i => i.ProductName == "Salt 1kg").Id, PlanFlags.NoPrice));
    }

    [Fact]
    public void A_line_no_store_can_price_blocks_the_whole_list_whatever_the_stores_say()
    {
        var shelf = new Shelf();
        var milk = shelf.Product("Milk 1L");
        shelf.Line(milk);
        shelf.Read(milk, Store.Lidl, o => o.Price = 1.20m);
        var candles = shelf.FreeText("birthday candles");
        var rice = shelf.Product("Rice 1kg");
        var riceLine = shelf.Line(rice);
        shelf.Read(rice, Store.Lidl, o => o.Price = 2.00m, observedOn: Today.AddDays(-10));

        var coverage = shelf.Build().Coverage;

        coverage.SingleStore.Should().BeFalse();
        coverage.ClosestStore.Should().Be("lidl");
        coverage.Blockers.Select(b => (b.ItemId, b.Reason)).Should().Equal(
            (candles.Id, PlanFlags.Unmatched),
            (riceLine.Id, PlanFlags.Stale));
    }

    [Fact]
    public void Lines_that_are_priced_but_not_comparable_still_count_as_covered()
    {
        var shelf = new Shelf();
        var skewers = shelf.Product("Chicken skewers");
        shelf.Line(skewers);
        shelf.Read(skewers, Store.Lidl, o => o.Price = 2.19m);
        shelf.Read(skewers, Store.Aldi, o => o.Price = 2.50m);

        var plan = shelf.Build();

        plan.Items.Single().Flag.Should().Be(PlanFlags.NotComparable);
        plan.Coverage.SingleStore.Should().BeTrue();
        plan.Coverage.CoveredBy.Should().Equal("lidl", "aldi");
    }

    [Fact]
    public void An_empty_list_has_no_covering_store()
    {
        var plan = new Shelf().Build();

        plan.Items.Should().BeEmpty();
        plan.Coverage.SingleStore.Should().BeFalse();
        plan.Coverage.Store.Should().BeNull();
        plan.Coverage.Blockers.Should().BeEmpty();
    }

    [Fact]
    public void When_nothing_is_priced_anywhere_every_line_blocks_with_its_own_reason()
    {
        var shelf = new Shelf();
        var line = shelf.FreeText("candles");

        var coverage = shelf.Build().Coverage;

        coverage.ClosestStore.Should().BeNull();
        coverage.Blockers.Should().ContainSingle().Which.Should().Be(new PlanBlocker(line.Id, "candles", PlanFlags.Unmatched));
    }

    // ---- the two-shop split -------------------------------------------------------------------------------------

    [Fact]
    public void When_no_one_shop_covers_the_list_the_cheapest_split_of_the_two_shops_is_proposed_with_dated_prices()
    {
        var shelf = new Shelf();
        var milk = shelf.Product("Milk 1L");
        var eggs = shelf.Product("Eggs 12 pack");
        var butter = shelf.Product("Butter 250g");
        foreach (var product in new[] { milk, eggs, butter })
        {
            shelf.Line(product);
        }

        shelf.Read(milk, Store.Lidl, o => o.Price = 1.20m);
        shelf.Read(milk, Store.Aldi, o => { o.Price = 1.30m; o.LoyaltyPrice = 1.00m; o.LoyaltyScheme = "Clubcard"; }, Today.AddDays(-1));
        shelf.Read(eggs, Store.Aldi, o => o.Price = 3.00m, Today.AddDays(-2));
        shelf.Read(butter, Store.Lidl, o => o.Price = 2.30m);

        var split = shelf.Build().Coverage.Split;

        split.Should().NotBeNull();
        split!.Groups.Select(g => g.Store).Should().Equal("lidl", "aldi");
        split.Groups.Single(g => g.Store == "lidl").Lines.Should().ContainSingle()
            .Which.Should().Match<ByShopLine>(l => l.Text == "Butter 250g" && l.Price == 2.30m && l.ObservedOn == Today);
        var aldi = split.Groups.Single(g => g.Store == "aldi");
        aldi.Lines.Should().HaveCount(2);
        aldi.Lines.Should().ContainSingle(l => l.Text == "Milk 1L" && l.Price == 1.00m && l.Card == "Clubcard" && l.ObservedOn == Today.AddDays(-1));
        aldi.Lines.Should().ContainSingle(l => l.Text == "Eggs 12 pack" && l.Price == 3.00m && l.ObservedOn == Today.AddDays(-2));
        aldi.Total.Should().Be(4.00m);
        split.Total.Should().Be(6.30m, "the card price counts: milk at Aldi 1.00, eggs at Aldi 3.00, butter at Lidl 2.30");
        split.OldestSeenOn.Should().Be(Today.AddDays(-2));
    }

    [Fact]
    public void Each_shop_of_the_pair_lists_its_lines_in_the_order_that_shop_is_walked()
    {
        var shelf = new Shelf();
        var cola = shelf.Product("Cola 2L");
        var peas = shelf.Product("Frozen peas");
        var apples = shelf.Product("Apples");
        var bleach = shelf.Product("Bleach");
        foreach (var product in new[] { cola, peas, apples, bleach })
        {
            shelf.Line(product);
        }

        shelf.Read(cola, Store.Lidl, o => o.Price = 1.50m, category: "Drinks > Soft Drinks");
        shelf.Read(peas, Store.Lidl, o => o.Price = 1.00m, category: "Frozen Food > Peas");
        shelf.Read(apples, Store.Lidl, o => o.Price = 1.20m, category: "Fresh Food > Fruit");
        shelf.Read(bleach, Store.Aldi, o => o.Price = 1.10m);

        var split = shelf.Build().Coverage.Split;

        split.Should().NotBeNull();
        split!.Groups.Select(g => g.Store).Should().Equal("lidl", "aldi");
        split.Groups.Single(g => g.Store == "lidl").Lines.Select(l => (l.Text, l.Section))
            .Should().Equal(("Apples", "Fruit & veg"), ("Frozen peas", "Frozen"), ("Cola 2L", "Drinks"));
        split.Groups.Single(g => g.Store == "aldi").Lines.Select(l => l.Section).Should().Equal("Other");
    }

    [Fact]
    public void A_linked_line_names_the_main_shops_walk_section_and_a_typed_line_names_none()
    {
        var shelf = new Shelf();
        var cola = shelf.Product("Cola 2L");
        var apples = shelf.Product("Apples");
        shelf.Line(cola);
        shelf.Line(apples);
        shelf.Read(cola, Store.Lidl, o => o.Price = 1.50m, category: "Drinks > Soft Drinks");
        shelf.Read(apples, Store.Lidl, o => o.Price = 1.20m, category: "Fresh Food > Fruit");

        var items = shelf.Build().Items;

        var appleLine = items.Single(i => i.Text == "Apples");
        var colaLine = items.Single(i => i.Text == "Cola 2L");
        appleLine.Section.Should().Be("Fruit & veg");
        colaLine.Section.Should().Be("Drinks");
        appleLine.SectionRank.Should().BeLessThan(colaLine.SectionRank);
    }

    [Fact]
    public void The_pair_is_chosen_by_the_lowest_total_not_by_the_shops_with_most_lines()
    {
        var shelf = new Shelf();
        var milk = shelf.Product("Milk 1L");
        var eggs = shelf.Product("Eggs 12 pack");
        shelf.Line(milk);
        shelf.Line(eggs);
        shelf.Read(milk, Store.Lidl, o => o.Price = 1.00m);
        shelf.Read(milk, Store.Aldi, o => o.Price = 1.50m);
        shelf.Read(eggs, Store.Lidl, o => o.Price = 2.50m);

        var plan = shelf.Build();

        // Lidl alone covers the list at 3.50, so no split is proposed.
        plan.Coverage.SingleStore.Should().BeTrue();
        plan.Coverage.Split.Should().BeNull();

        var butter = shelf.Product("Butter 250g");
        shelf.Line(butter);
        shelf.Read(butter, Store.Aldi, o => o.Price = 2.00m);

        // No one shop prices all three lines now. Lidl's two lines (3.50) and Aldi's butter (2.00) beat
        // Aldi's two lines plus Lidl's eggs (3.50 + 2.50 = 6.00).
        var split = shelf.Build().Coverage.Split;

        split.Should().NotBeNull();
        split!.Groups.Select(g => (g.Store, g.Total)).Should().Equal(("lidl", 3.50m), ("aldi", 2.00m));
        split.Total.Should().Be(5.50m);
    }

    [Fact]
    public void A_tie_goes_to_the_first_shop_in_the_fixed_order()
    {
        var shelf = new Shelf();
        var milk = shelf.Product("Milk 1L");
        var eggs = shelf.Product("Eggs 12 pack");
        var butter = shelf.Product("Butter 250g");
        shelf.Line(milk);
        shelf.Line(eggs);
        shelf.Line(butter);
        shelf.Read(milk, Store.Lidl, o => o.Price = 1.00m);
        shelf.Read(milk, Store.Aldi, o => o.Price = 1.00m);
        shelf.Read(eggs, Store.Aldi, o => o.Price = 2.00m);
        shelf.Read(butter, Store.Lidl, o => o.Price = 2.00m);

        var split = shelf.Build().Coverage.Split;

        split!.Groups.Select(g => g.Store).Should().Equal("lidl", "aldi");
        split.Groups.Single(g => g.Store == "lidl").Lines.Select(l => l.Text).Should().BeEquivalentTo(new[] { "Milk 1L", "Butter 250g" });
    }

    [Fact]
    public void Within_the_pair_a_line_goes_to_the_shop_with_the_lower_unit_price_even_when_its_pack_costs_more()
    {
        var shelf = new Shelf();
        var milk = shelf.Product("Milk");
        var eggs = shelf.Product("Eggs 12 pack");
        var butter = shelf.Product("Butter 250g");
        shelf.Line(milk);
        shelf.Line(eggs);
        shelf.Line(butter);
        shelf.Read(milk, Store.Lidl, o => o.Price = 1.20m, title: "Milk 1L"); // 1.20/l
        shelf.Read(milk, Store.Aldi, o => o.Price = 2.20m, title: "Milk 2L"); // 1.10/l: dearer pack, cheaper litre
        shelf.Read(eggs, Store.Lidl, o => o.Price = 3.00m);
        shelf.Read(butter, Store.Aldi, o => o.Price = 2.00m);

        var split = shelf.Build().Coverage.Split;

        split!.Groups.Select(g => g.Store).Should().Equal("lidl", "aldi");
        split.Groups.Single(g => g.Store == "aldi").Lines.Select(l => (l.Text, l.Price)).Should().Equal(("Milk", 2.20m), ("Butter 250g", 2.00m));
        split.Total.Should().Be(7.20m, "the Aldi litre is cheaper, so the milk is bought there at its 2.20 pack: 2.20 + eggs 3.00 + butter 2.00");
    }

    [Fact]
    public void A_pair_whose_shops_both_price_a_line_that_cannot_be_compared_is_not_a_candidate()
    {
        var shelf = new Shelf();
        var skewers = shelf.Product("Chicken skewers");
        var eggs = shelf.Product("Eggs 12 pack");
        var butter = shelf.Product("Butter 250g");
        shelf.Line(skewers);
        shelf.Line(eggs);
        shelf.Line(butter);
        shelf.Read(skewers, Store.Lidl, o => o.Price = 2.19m); // no size anywhere
        shelf.Read(skewers, Store.Aldi, o => o.Price = 2.50m);
        shelf.Read(eggs, Store.Lidl, o => o.Price = 3.00m);
        shelf.Read(butter, Store.Aldi, o => o.Price = 2.00m);

        shelf.Build().Coverage.Split.Should().BeNull("choosing between the two skewers would be a guess");

        var other = new Shelf();
        var skewersOnly = other.Product("Chicken skewers");
        var eggsOther = other.Product("Eggs 12 pack");
        var butterOther = other.Product("Butter 250g");
        other.Line(skewersOnly);
        other.Line(eggsOther);
        other.Line(butterOther);
        other.Read(skewersOnly, Store.Lidl, o => o.Price = 2.19m); // no size anywhere, and only Lidl prices it
        other.Read(eggsOther, Store.Lidl, o => o.Price = 3.00m);
        other.Read(eggsOther, Store.Aldi, o => o.Price = 3.10m);
        other.Read(butterOther, Store.Aldi, o => o.Price = 2.00m);

        var split = other.Build().Coverage.Split;

        split!.Groups.Select(g => g.Store).Should().Equal("lidl", "aldi");
        split.Total.Should().Be(7.19m, "skewers 2.19 and eggs 3.00 at Lidl, butter 2.00 at Aldi: nothing is ranked against the skewers");
    }

    [Fact]
    public void No_split_is_proposed_when_a_line_has_no_price_anywhere_or_the_list_is_empty()
    {
        var shelf = new Shelf();
        var milk = shelf.Product("Milk 1L");
        var eggs = shelf.Product("Eggs 12 pack");
        shelf.Line(milk);
        shelf.Line(eggs);
        shelf.Read(milk, Store.Lidl, o => o.Price = 1.20m);
        shelf.Read(eggs, Store.Aldi, o => o.Price = 3.00m);
        shelf.FreeText("birthday candles");

        shelf.Build().Coverage.Split.Should().BeNull("a split that leaves the candles out would not cover the list");
        new Shelf().Build().Coverage.Split.Should().BeNull();
    }

    [Fact]
    public void Old_and_out_of_stock_prices_never_count_towards_a_split()
    {
        var shelf = new Shelf();
        var milk = shelf.Product("Milk 1L");
        var eggs = shelf.Product("Eggs 12 pack");
        shelf.Line(milk);
        shelf.Line(eggs);
        shelf.Read(milk, Store.Lidl, o => o.Price = 1.20m);
        shelf.Read(eggs, Store.Aldi, o => o.Price = 3.00m, Today.AddDays(-10));
        shelf.Read(eggs, Store.Aldi, o => { o.Price = 2.00m; o.InStock = false; });

        shelf.Build().Coverage.Split.Should().BeNull();
    }

    // ---- the endpoint -------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_endpoint_plans_only_the_open_lines_for_a_signed_in_person()
    {
        var (owner, _) = await _factory.OwnerAsync();
        var today = RegionRegistry.Active.DayOf(_factory.Clock.GetUtcNow());
        var (open, ticked) = await _factory.WithDb(async db =>
        {
            await db.ListItems.ExecuteDeleteAsync();
            await db.Products.ExecuteDeleteAsync();
            var user = await db.Users.Select(u => u.Id).FirstAsync();
            var milk = new Product { Id = Guid.NewGuid(), Name = "Milk 1L", AddedAt = DateTimeOffset.UtcNow, AddedByUserId = user };
            var listing = new StoreListing { Id = Guid.NewGuid(), ProductId = milk.Id, Store = Store.Lidl, Url = "https://www.lidl.ie/p/milk/p11000", AddedAt = DateTimeOffset.UtcNow };
            var openLine = new ListItem { Id = Guid.NewGuid(), Text = milk.Name, ProductId = milk.Id, AddedAt = DateTimeOffset.UtcNow, AddedByUserId = user };
            var tickedLine = new ListItem { Id = Guid.NewGuid(), Text = "old", IsChecked = true, AddedAt = DateTimeOffset.UtcNow, AddedByUserId = user };
            var freeText = new ListItem { Id = Guid.NewGuid(), Text = "candles", AddedAt = DateTimeOffset.UtcNow.AddSeconds(1), AddedByUserId = user };
            db.Products.Add(milk);
            db.StoreListings.Add(listing);
            db.ListItems.AddRange(openLine, tickedLine, freeText);
            db.PriceObservations.AddRange(
                new PriceObservation { Id = Guid.NewGuid(), ListingId = listing.Id, ObservedOn = today.AddDays(-1), ObservedAt = _factory.Clock.GetUtcNow(), Price = 1.99m, InStock = true },
                new PriceObservation { Id = Guid.NewGuid(), ListingId = listing.Id, ObservedOn = today, ObservedAt = _factory.Clock.GetUtcNow(), Price = 1.29m, WasPrice = 1.49m, InStock = true });
            await db.SaveChangesAsync();
            return (openLine.Id, tickedLine.Id);
        });

        var plan = await owner.GetFromJsonAsync<JsonElement>("/api/plan");

        plan.GetProperty("staleAfterDays").GetInt32().Should().Be(PromotionBuilder.StaleAfterDays);
        var items = plan.GetProperty("items").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("id").GetGuid()).Should().NotContain(ticked).And.Contain(open);
        var milkItem = items.Single(i => i.GetProperty("id").GetGuid() == open);
        milkItem.GetProperty("bestStore").GetString().Should().Be("lidl");
        milkItem.GetProperty("flag").ValueKind.Should().Be(JsonValueKind.Null);
        var lidl = milkItem.GetProperty("stores").EnumerateArray().Single();
        lidl.GetProperty("price").GetDecimal().Should().Be(1.29m, "the newest reading is the one used");
        lidl.GetProperty("wasPrice").GetDecimal().Should().Be(1.49m);
        items.Single(i => i.GetProperty("text").GetString() == "candles").GetProperty("flag").GetString().Should().Be("unmatched");
        var coverage = plan.GetProperty("coverage");
        coverage.GetProperty("singleStore").GetBoolean().Should().BeFalse();
        coverage.GetProperty("closestStore").GetString().Should().Be("lidl");
        coverage.GetProperty("blockers").EnumerateArray().Single().GetProperty("reason").GetString().Should().Be("unmatched");
    }

    [Fact]
    public async Task The_endpoint_proposes_the_cheapest_two_shop_split_when_no_one_shop_covers_the_list()
    {
        var (owner, _) = await _factory.OwnerAsync();
        var today = RegionRegistry.Active.DayOf(_factory.Clock.GetUtcNow());
        await _factory.WithDb(async db =>
        {
            await db.ListItems.ExecuteDeleteAsync();
            await db.Products.ExecuteDeleteAsync();
            var user = await db.Users.Select(u => u.Id).FirstAsync();
            var at = DateTimeOffset.UtcNow;
            async Task Line(string name, params (Store Store, decimal Price, decimal? Card)[] reads)
            {
                var product = new Product { Id = Guid.NewGuid(), Name = name, AddedAt = at, AddedByUserId = user };
                db.Products.Add(product);
                db.ListItems.Add(new ListItem { Id = Guid.NewGuid(), Text = name, ProductId = product.Id, AddedAt = at, AddedByUserId = user });
                foreach (var (store, price, card) in reads)
                {
                    var listing = new StoreListing { Id = Guid.NewGuid(), ProductId = product.Id, Store = store, Url = "https://example.test/" + Guid.NewGuid(), AddedAt = at };
                    db.StoreListings.Add(listing);
                    db.PriceObservations.Add(new PriceObservation
                    {
                        Id = Guid.NewGuid(), ListingId = listing.Id, ObservedOn = today, ObservedAt = _factory.Clock.GetUtcNow(),
                        Price = price, LoyaltyPrice = card, LoyaltyScheme = card is null ? null : "Clubcard", InStock = true,
                    });
                }

                await db.SaveChangesAsync();
            }

            await Line("Milk 1L", (Store.Lidl, 1.30m, 1.00m));
            await Line("Eggs 12 pack", (Store.Aldi, 3.00m, null));
            await Line("Butter 250g", (Store.Aldi, 2.00m, null));
            return 0;
        });

        var plan = await owner.GetFromJsonAsync<JsonElement>("/api/plan");

        var coverage = plan.GetProperty("coverage");
        coverage.GetProperty("singleStore").GetBoolean().Should().BeFalse();
        var split = coverage.GetProperty("split");
        split.GetProperty("total").GetDecimal().Should().Be(6.00m, "milk at Lidl on the Clubcard price 1.00, eggs and butter at Aldi 5.00");
        var groups = split.GetProperty("groups").EnumerateArray().ToList();
        groups.Select(g => g.GetProperty("store").GetString()).Should().Equal("lidl", "aldi");
        groups[0].GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("text").GetString()).Should().Equal("Milk 1L");
        groups[0].GetProperty("total").GetDecimal().Should().Be(1.00m);
        groups[1].GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("text").GetString()).Should().Equal("Eggs 12 pack", "Butter 250g");
    }

    // ---- last paid at Lidl as Lidl's price (VISION M2; decisions: Plan, Lidl last paid price) -------------------------

    private static readonly DateOnly Dec28 = new(2026, 12, 28);

    [Fact]
    public void A_Lidl_price_paid_within_28_days_is_set_against_Aldis_shelf_price_per_pack_when_the_receipt_gives_no_size()
    {
        // Real case: Lidl receipt line "Orange Juice Smooth" paid 1.89 on 21 Dec, Aldi's confirmed page reads 2.75 (no size in either name).
        var shelf = new Shelf(Dec28);
        var juice = shelf.Product("Orange Juice Smooth");
        shelf.Read(juice, Store.Aldi, r => r.Price = 2.75m, Dec28);
        shelf.Paid(juice, 1.89m, new DateOnly(2026, 12, 21));
        var line = shelf.Line(juice);

        var item = Of(shelf.Build(), line);

        item.BestStore.Should().Be("lidl");
        item.Flag.Should().BeNull();
        var lidl = At(item, "lidl");
        lidl.Basis.Should().Be(PlanBases.LastPaid);
        lidl.State.Should().Be(PlanStoreStates.Priced);
        lidl.ObservedOn.Should().Be(new DateOnly(2026, 12, 21));
        lidl.Offer!.EachPrice.Should().Be(1.89m);
        At(item, "aldi").Offer!.Rank.Should().Be(2);
        At(item, "aldi").Basis.Should().Be(PlanBases.Reading);
    }

    [Fact]
    public void Aldi_is_best_when_it_is_below_what_was_last_paid_at_Lidl()
    {
        var shelf = new Shelf(Dec28);
        var juice = shelf.Product("Orange Juice Smooth");
        shelf.Read(juice, Store.Aldi, r => r.Price = 1.59m, Dec28);
        shelf.Paid(juice, 1.89m, new DateOnly(2026, 12, 21));

        var item = shelf.PlanFor(juice);

        item.BestStore.Should().Be("aldi");
        At(item, "lidl").Offer!.Rank.Should().Be(2);
        At(item, "aldi").Offer!.Rank.Should().Be(1);
    }

    [Fact]
    public void A_price_paid_29_days_ago_is_history_and_does_not_count_as_Lidls_price()
    {
        var shelf = new Shelf(Dec28);
        var juice = shelf.Product("Orange Juice Smooth");
        shelf.Read(juice, Store.Aldi, r => r.Price = 2.75m, Dec28);
        shelf.Paid(juice, 1.89m, Dec28.AddDays(-29));

        var item = shelf.PlanFor(juice);

        item.BestStore.Should().Be("aldi");
        item.Stores.Should().NotContain(s => s.Store == "lidl");
        item.LastPaid.Should().ContainSingle().Which.Price.Should().Be(1.89m);
    }

    [Fact]
    public void A_price_paid_28_days_ago_still_counts()
    {
        var shelf = new Shelf(Dec28);
        var juice = shelf.Product("Orange Juice Smooth");
        shelf.Read(juice, Store.Aldi, r => r.Price = 2.75m, Dec28);
        shelf.Paid(juice, 1.89m, Dec28.AddDays(-28));

        shelf.PlanFor(juice).BestStore.Should().Be("lidl");
    }

    [Fact]
    public void A_fresh_Lidl_reading_beats_the_price_last_paid()
    {
        var shelf = new Shelf(Dec28);
        var juice = shelf.Product("Orange Juice Smooth");
        shelf.Read(juice, Store.Lidl, r => r.Price = 2.19m, Dec28, title: "Orange Juice Smooth 1L");
        shelf.Read(juice, Store.Aldi, r => r.Price = 2.05m, Dec28, title: "Orange Juice Smooth 1L");
        shelf.Paid(juice, 1.89m, new DateOnly(2026, 12, 21));

        var item = shelf.PlanFor(juice);

        At(item, "lidl").Basis.Should().Be(PlanBases.Reading);
        At(item, "lidl").Offer!.EachPrice.Should().Be(2.19m);
        item.BestStore.Should().Be("aldi");
    }

    [Fact]
    public void A_stale_Lidl_reading_is_replaced_by_the_price_last_paid()
    {
        var shelf = new Shelf(Dec28);
        var juice = shelf.Product("Orange Juice Smooth");
        shelf.Read(juice, Store.Lidl, r => r.Price = 2.19m, Dec28.AddDays(-10));
        shelf.Read(juice, Store.Aldi, r => r.Price = 2.75m, Dec28);
        shelf.Paid(juice, 1.89m, new DateOnly(2026, 12, 21));

        var lidl = At(shelf.PlanFor(juice), "lidl");

        lidl.Basis.Should().Be(PlanBases.LastPaid);
        lidl.Offer!.EachPrice.Should().Be(1.89m);
    }

    [Fact]
    public void A_size_in_the_receipt_name_sets_the_price_against_Aldis_price_per_litre()
    {
        // Receipt "Whole milk 2L" paid 1.39; Aldi's page is a 1L pack at 0.99. Per litre Lidl is 0.695, Aldi 0.99: Lidl is cheaper
        // though the pack price is higher.
        var shelf = new Shelf(Dec28);
        var milk = shelf.Product("Whole milk 2L");
        shelf.Read(milk, Store.Aldi, r => r.Price = 0.99m, Dec28, title: "Fresh Whole Milk 1L");
        shelf.Paid(milk, 1.39m, new DateOnly(2026, 12, 21));

        var item = shelf.PlanFor(milk);

        item.BestStore.Should().Be("lidl");
        At(item, "lidl").Offer!.UnitPrice.Should().Be(0.70m, "1.39 over 2 l, to the cent");
        At(item, "lidl").Offer!.Unit.Should().Be("l");
    }

    [Fact]
    public void A_sized_receipt_name_against_an_Aldi_page_in_another_kind_of_unit_is_not_comparable()
    {
        var shelf = new Shelf(Dec28);
        var milk = shelf.Product("Whole milk 2L");
        shelf.Read(milk, Store.Aldi, r => r.Price = 0.99m, Dec28, title: "Whole Milk 6 Pack");
        shelf.Paid(milk, 1.39m, new DateOnly(2026, 12, 21));

        var item = shelf.PlanFor(milk);

        item.BestStore.Should().BeNull();
        item.Flag.Should().Be(PlanFlags.NotComparable);
        item.Stores.Select(s => s.State).Should().OnlyContain(s => s == PlanStoreStates.Priced, "both shops still cover the line");
    }

    [Fact]
    public void A_weighed_line_is_a_price_per_kilo_set_against_Aldis_price_per_kilo()
    {
        // Receipt: bananas 0.612 kg at 1.69 a kilo (the price kept is 1.69). Aldi sells them at 0.99 for 1 kg.
        var shelf = new Shelf(Dec28);
        var bananas = shelf.Product("Bananas");
        shelf.Read(bananas, Store.Aldi, r => r.Price = 0.99m, Dec28, title: "Bananas 1kg");
        shelf.Paid(bananas, 1.69m, new DateOnly(2026, 12, 21), perKilo: true);

        var item = shelf.PlanFor(bananas);

        item.BestStore.Should().Be("aldi");
        At(item, "lidl").Offer!.Unit.Should().Be("kg");
        At(item, "lidl").Offer!.UnitPrice.Should().Be(1.69m);
    }

    [Fact]
    public void A_weighed_line_is_not_set_against_a_pack_price_with_no_kilo_price()
    {
        var shelf = new Shelf(Dec28);
        var bananas = shelf.Product("Bananas");
        shelf.Read(bananas, Store.Aldi, r => r.Price = 0.99m, Dec28);
        shelf.Paid(bananas, 1.69m, new DateOnly(2026, 12, 21), perKilo: true);

        var item = shelf.PlanFor(bananas);

        item.BestStore.Should().BeNull();
        item.Flag.Should().Be(PlanFlags.NotComparable);
    }

    [Fact]
    public void A_price_paid_at_Lidl_with_no_other_shop_priced_makes_Lidl_the_best_shop_and_covers_the_line()
    {
        var shelf = new Shelf(Dec28);
        var juice = shelf.Product("Orange Juice Smooth");
        shelf.Paid(juice, 1.89m, new DateOnly(2026, 12, 21));

        shelf.Line(juice);
        var plan = shelf.Build();

        plan.Items.Single().BestStore.Should().Be("lidl");
        plan.Coverage.SingleStore.Should().BeTrue();
        plan.Coverage.Store.Should().Be("lidl");
    }

    [Fact]
    public async Task The_endpoint_refuses_the_anonymous()
    {
        (await _factory.NewBrowser().GetAsync("/api/plan")).StatusCode.Should().Be(System.Net.HttpStatusCode.Unauthorized);
    }
}
