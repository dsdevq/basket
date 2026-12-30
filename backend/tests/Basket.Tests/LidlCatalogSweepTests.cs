using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Basket.Api.Data;
using Basket.Api.Matching;
using Basket.Api.Prices;
using Basket.Api.Prices.Catalog;
using Basket.Api.Prices.Fetching;
using Basket.Tests.Support;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Basket.Tests;

/// <summary>The nightly Lidl catalog sweep against a real database and recorded (synthetic) shop pages: no network.</summary>
public sealed class LidlCatalogSweepTests : IClassFixture<BasketFactory>
{
    private const string Root = "https://www.lidl.ie/c/food-drink/s90000100";
    private const string FruitVeg = "https://www.lidl.ie/c/fresh-fruit-and-vegetables/s90000101";
    private const string Chilled = "https://www.lidl.ie/c/chilled-meat-and-fish/s90000105";
    private const string Index = "https://www.lidl.ie/static/sitemap.xml";
    private const string PagesSitemap = "https://www.lidl.ie/static/pages_en-IE_ie.xml.gz";
    private const string ButterPage = "https://www.lidl.ie/p/dairyfield-unsalted-butter/p90000001";
    private const string ProductSitemap = "https://www.lidl.ie/p/export/IE/en/product_sitemap.xml.gz";
    private const string FocacciaPage = "https://www.lidl.ie/p/chef-select-focaccia/p11000431";
    private const string BiscuitsPage = "https://www.lidl.ie/p/crumbly-oat-biscuits/p90000002";
    private const string TeaPage = "https://www.lidl.ie/p/teahouse-tea-bags/p90000003";
    private const string LentilsPage = "https://www.lidl.ie/p/red-lentils/p90000004";

    private readonly BasketFactory _factory;
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.Parse("2026-11-14T03:30:00Z"));

    public LidlCatalogSweepTests(BasketFactory factory) => _factory = factory;

    private static FakeFetcher Shop(bool withBarcodes = true)
    {
        var fetcher = new FakeFetcher()
            .Serve(Index, Fixtures.Read("lidl-sitemap-index.xml"))
            .Serve(PagesSitemap, Fixtures.Read("lidl-pages-sitemap.xml"))
            .Serve(ProductSitemap, Fixtures.Read("lidl-product-sitemap.xml"))
            .Serve(Root, Fixtures.Read("lidl-catalog-page-1.html"))
            .Serve(Root + "?offset=12", Fixtures.Read("lidl-catalog-page-2.html"))
            .Serve(Root + "?offset=24", Fixtures.Read("lidl-catalog-page-empty.html"))
            .Serve(FruitVeg, Fixtures.Read("lidl-catalog-page-2.html"))
            .Serve(FruitVeg + "?offset=12", Fixtures.Read("lidl-catalog-page-empty.html"))
            .Serve(Chilled, Fixtures.Read("lidl-catalog-page-2.html"))
            .Serve(Chilled + "?offset=12", Fixtures.Read("lidl-catalog-page-empty.html"));
        fetcher.Serve(FocacciaPage, Fixtures.Read("lidl-product-page-full.html"));
        if (withBarcodes)
        {
            fetcher.Serve(ButterPage, Fixtures.Read("lidl-product-page-gtin.html"))
                .Serve(BiscuitsPage, Fixtures.Read("lidl-product-page-bad-gtin.html"))
                .Serve(TeaPage, Fixtures.Read("lidl-product-page-gtin.html"))
                .Serve(LentilsPage, Fixtures.Read("lidl-product-page-gtin.html"));
        }

        return fetcher;
    }

    private static string SitemapOf(params string[] pages) =>
        "<urlset>" + string.Concat(pages.Select(p => $"<url><loc>{p}</loc></url>")) + "</urlset>";

    private Task SweepAsync(FakeFetcher fetcher, int barcodeCap = 200, bool matching = false) =>
        _factory.WithDb(async db =>
        {
            var recorder = new CatalogRecorder(db, new PriceRecorder(db));
            var options = Options.Create(new PricesOptions
            {
                LidlBarcodePagesPerNight = barcodeCap,
            });
            var candidates = matching
                ? new ServerCandidates(db, _clock, NullLogger<ServerCandidates>.Instance)
                : null;
            var sweep = new LidlCatalogSweep(
                fetcher, db, recorder, new CatalogIngest(db, _clock, candidates), options, _clock, NullLogger<LidlCatalogSweep>.Instance);
            await sweep.RunAsync(CancellationToken.None);
            return 0;
        });

    private Task CleanAsync() =>
        _factory.WithDb(async db =>
        {
            await db.StoreListings.ExecuteDeleteAsync();
            await db.StoreProducts.ExecuteDeleteAsync();
            await db.PricePullRuns.ExecuteDeleteAsync();
            return 0;
        });

    private Task<List<StoreProduct>> ProductsAsync() =>
        _factory.WithDb(db => db.StoreProducts.Where(p => p.Store == Store.Lidl).OrderBy(p => p.ExternalId).ToListAsync());

    [Fact]
    public async Task The_sweep_stores_every_listed_product_and_a_product_without_a_price_is_not_an_error()
    {
        await CleanAsync();

        await SweepAsync(Shop());

        var products = await ProductsAsync();
        products.Select(p => p.ExternalId).Where(id => id.StartsWith("9")).Should().Equal("90000001", "90000002", "90000003", "90000004");
        var butter = products.Single(p => p.ExternalId == "90000001");
        butter.Name.Should().Be("DAIRYFIELD Unsalted Butter 250g");
        butter.Brand.Should().Be("DAIRYFIELD");
        butter.Category.Should().Be("Food and near food > Dairy > Butter");
        butter.SizeAmount.Should().Be(250);
        butter.SizeUnit.Should().Be("g");
        butter.DiscontinuedAt.Should().BeNull();

        await _factory.WithDb(async db =>
        {
            var prices = await db.StoreProductPrices.Join(db.StoreProducts, x => x.StoreProductId, p => p.Id, (x, p) => new { p.ExternalId, x }).ToListAsync();
            prices.Select(p => p.ExternalId).Should().BeEquivalentTo(["90000001", "90000002", "90000004"], "the tea has no price and gets no row, nor has a product only the sitemap lists");
            prices.Single(p => p.ExternalId == "90000001").x.Price.Should().Be(2.49m);
            prices.Single(p => p.ExternalId == "90000002").x.LoyaltyPrice.Should().Be(1.19m);
            return 0;
        });
    }

    [Fact]
    public async Task A_linked_lidl_page_takes_its_price_from_the_sweep_and_its_own_page_is_never_opened_for_it()
    {
        await CleanAsync();
        var listingId = Guid.NewGuid();
        var (_, _) = await _factory.OwnerAsync();
        await _factory.WithDb(async db =>
        {
            var owner = await db.Users.Select(u => u.Id).FirstAsync();
            var product = new Product { Id = Guid.NewGuid(), Name = "Butter", AddedAt = _clock.GetUtcNow(), AddedByUserId = owner };
            db.Products.Add(product);
            db.StoreListings.Add(new StoreListing { Id = listingId, ProductId = product.Id, Store = Store.Lidl, Url = ButterPage, AddedAt = _clock.GetUtcNow() });
            await db.SaveChangesAsync();
            return 0;
        });
        var fetcher = Shop(withBarcodes: false);

        await SweepAsync(fetcher, barcodeCap: 0);

        fetcher.Requested.Should().NotContain(ButterPage, "the sweep's listing tile already carries the price");
        await _factory.WithDb(async db =>
        {
            (await db.StoreListings.SingleAsync(l => l.Id == listingId)).StoreProductId.Should().NotBeNull();
            (await db.PriceObservations.SingleAsync(o => o.ListingId == listingId)).Price.Should().Be(2.49m);
            return 0;
        });
    }

    [Fact]
    public async Task Listing_pages_are_walked_by_offset_until_nothing_new_and_the_sitemap_adds_the_food_categories()
    {
        await CleanAsync();
        var fetcher = Shop();

        await SweepAsync(fetcher);

        fetcher.Requested.Should().Equal(
            Index, PagesSitemap,
            Root, Root + "?offset=12", Root + "?offset=24",
            FruitVeg, FruitVeg + "?offset=12", // the second page is empty: past the last page
            Chilled, Chilled + "?offset=12",
            ProductSitemap,
            ButterPage, BiscuitsPage, TeaPage, LentilsPage);
        fetcher.Requested.Should().NotContain(u => u.Contains("/q/api/search"));
        fetcher.Requested.Should().NotContain(u => u.Contains("garden") || u.Contains("power-tools") || u.Contains("example.com"));
    }

    [Fact]
    public async Task The_sweep_closes_with_a_run_row_through_the_shared_completion()
    {
        await CleanAsync();

        await SweepAsync(Shop());

        await _factory.WithDb(async db =>
        {
            var run = await db.PricePullRuns.SingleAsync(r => r.Store == Store.Lidl);
            run.Outcome.Should().Be(PullOutcome.Ok);
            run.Kind.Should().Be(RunKind.Sweep);
            run.Read.Should().Be(16);
            run.Listings.Should().Be(16);
            return 0;
        });
    }

    [Fact]
    public async Task Only_products_without_a_barcode_have_their_page_opened_and_a_valid_gtin_is_stored()
    {
        await CleanAsync();
        await SweepAsync(Shop());
        var products = await ProductsAsync();
        products.Where(p => p.ExternalId.StartsWith("9")).Select(p => p.Barcode).Should().Equal("04000000000013", null, "04000000000013", "04000000000013");

        _clock.Advance(TimeSpan.FromDays(1));
        var second = Shop();
        await SweepAsync(second);

        second.Requested.Should().Contain(BiscuitsPage, "its page had no valid barcode, so it is tried again");
        second.Requested.Should().NotContain([ButterPage, TeaPage, LentilsPage], "they already have a barcode");
    }

    [Fact]
    public async Task At_most_the_nightly_cap_of_product_pages_is_opened()
    {
        await CleanAsync();
        var fetcher = Shop();

        await SweepAsync(fetcher, barcodeCap: 2);

        fetcher.Requested.Count(u => u.Contains("/p/") && !u.Contains("/p/export/")).Should().Be(2);
        (await ProductsAsync()).Count(p => p.Barcode != null).Should().BeInRange(1, 2);
    }

    [Fact]
    public async Task A_page_that_never_gives_a_barcode_cannot_hold_the_cap_every_night()
    {
        await CleanAsync();

        for (var night = 0; night < 6; night++)
        {
            await SweepAsync(Shop(), barcodeCap: 1);
            _clock.Advance(TimeSpan.FromDays(1));
        }

        (await ProductsAsync()).Where(p => p.ExternalId.StartsWith("9") && p.ExternalId != "90000002").Should().OnlyContain(p => p.Barcode != null, "the bad page took one night in a few, not every night");
    }

    [Fact]
    public async Task A_repeat_sweep_writes_no_new_price_rows_and_keeps_the_barcodes()
    {
        await CleanAsync();
        await SweepAsync(Shop());
        var before = await _factory.WithDb(db => db.StoreProductPrices.CountAsync());

        _clock.Advance(TimeSpan.FromDays(1));
        await SweepAsync(Shop(withBarcodes: false));

        (await _factory.WithDb(db => db.StoreProductPrices.CountAsync())).Should().Be(before);
        (await ProductsAsync()).Where(p => p.ExternalId.StartsWith("9")).Select(p => p.Barcode).Should().Equal("04000000000013", null, "04000000000013", "04000000000013");
    }

    [Fact]
    public async Task A_refusal_ends_the_sweep_marks_nothing_discontinued_and_is_recorded()
    {
        await CleanAsync();
        await SweepAsync(Shop());
        _clock.Advance(TimeSpan.FromDays(1));
        var refused = Shop().Serve(Root + "?offset=12", new FetchResult(FetchStatus.Blocked, null, "www.lidl.ie answered HTTP 429"));

        await SweepAsync(refused);

        refused.Requested.Should().NotContain(FruitVeg, "nothing is asked for after a refusal");
        refused.Requested.Where(u => u.Contains("/p/") && !u.Contains("/p/export/")).Should().BeEmpty();
        await _factory.WithDb(async db =>
        {
            var run = await db.PricePullRuns.Where(r => r.Store == Store.Lidl).OrderByDescending(r => r.StartedAt).FirstAsync();
            run.Outcome.Should().Be(PullOutcome.Blocked);
            run.Kind.Should().Be(RunKind.Sweep);
            run.Message.Should().Contain("429").And.Contain("does not try to get around");
            (await db.StoreProducts.CountAsync(p => p.DiscontinuedAt != null)).Should().Be(0);
            return 0;
        });
    }

    [Fact]
    public async Task A_refused_sitemap_ends_the_sweep_before_any_listing_page()
    {
        await CleanAsync();
        var fetcher = Shop().Serve(Index, new FetchResult(FetchStatus.Blocked, null, "www.lidl.ie answered HTTP 403"));

        await SweepAsync(fetcher);

        fetcher.Requested.Should().Equal(Index);
        (await ProductsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task An_unreadable_sitemap_walks_nothing_and_the_run_says_failed()
    {
        await CleanAsync();
        var fetcher = Shop().Serve(Index, new FetchResult(FetchStatus.Failed, null, "down"));

        await SweepAsync(fetcher);

        fetcher.Requested.Should().Equal(Index);
        await _factory.WithDb(async db =>
        {
            var run = await db.PricePullRuns.SingleAsync(r => r.Store == Store.Lidl);
            run.Outcome.Should().Be(PullOutcome.Failed);
            run.Message.Should().Contain("sitemap index was not read");
            return 0;
        });
    }

    private async Task AssertIncompleteSweepDelistsNothingAsync(FakeFetcher incomplete, string reason)
    {
        await CleanAsync();
        await SweepAsync(Shop());
        _clock.Advance(TimeSpan.FromDays(1));

        await SweepAsync(incomplete);

        await _factory.WithDb(async db =>
        {
            (await db.StoreProducts.CountAsync(p => p.DiscontinuedAt != null)).Should().Be(0, "a sweep that missed a page must not delist, however small the gap");
            var run = await db.PricePullRuns.Where(r => r.Store == Store.Lidl).OrderByDescending(r => r.StartedAt).FirstAsync();
            run.Outcome.Should().Be(PullOutcome.Partial);
            run.Message.Should().Contain(reason).And.Contain("Nothing was marked discontinued");
            return 0;
        });
    }

    [Fact]
    public Task A_listing_page_that_is_down_delists_nothing() =>
        AssertIncompleteSweepDelistsNothingAsync(
            Shop().Serve(Root + "?offset=12", new FetchResult(FetchStatus.Failed, null, "HTTP 500")), "was not read");

    [Fact]
    public async Task A_first_page_with_no_products_is_an_empty_category_and_the_sweep_goes_on()
    {
        await CleanAsync();
        await SweepAsync(Shop());
        _clock.Advance(TimeSpan.FromDays(1));

        var fetcher = Shop().Serve(FruitVeg, Fixtures.Read("lidl-catalog-page-empty.html"));
        await SweepAsync(fetcher);

        fetcher.Requested.Should().Contain(Chilled, "the category after the empty one is still walked");
        await _factory.WithDb(async db =>
        {
            (await db.StoreProducts.CountAsync(p => p.DiscontinuedAt != null)).Should().Be(0);
            var run = await db.PricePullRuns.Where(r => r.Store == Store.Lidl).OrderByDescending(r => r.StartedAt).FirstAsync();
            run.Outcome.Should().Be(PullOutcome.Ok);
            return 0;
        });
    }

    [Fact]
    public async Task A_listing_page_that_answers_404_is_gone_and_the_night_still_closes_whole()
    {
        await CleanAsync();
        await SweepAsync(Shop());
        _clock.Advance(TimeSpan.FromDays(1));

        var fetcher = Shop().Serve(FruitVeg, new FetchResult(FetchStatus.NotFound, null, "www.lidl.ie answered HTTP 404"));
        await SweepAsync(fetcher);

        fetcher.Requested.Should().Contain(Chilled, "the category after the gone one is still walked");
        await _factory.WithDb(async db =>
        {
            var run = await db.PricePullRuns.Where(r => r.Store == Store.Lidl).OrderByDescending(r => r.StartedAt).FirstAsync();
            run.Outcome.Should().Be(PullOutcome.Ok, "a gone page is not an unread one");
            run.Message.Should().NotContain("404");
            return 0;
        });
    }

    [Fact]
    public async Task A_night_that_sees_under_nine_tenths_of_the_known_products_says_both_counts_plainly()
    {
        await CleanAsync();
        await SweepAsync(Shop());
        _clock.Advance(TimeSpan.FromDays(1));

        // Only the first category is listed and the product sitemap names only the butter, so 3 of the 16 known products are seen.
        var fetcher = Shop()
            .Serve(ProductSitemap, SitemapOf(ButterPage))
            .Serve(FruitVeg, new FetchResult(FetchStatus.NotFound, null, "404"))
            .Serve(Chilled, new FetchResult(FetchStatus.NotFound, null, "404"))
            .Serve(Root + "?offset=12", Fixtures.Read("lidl-catalog-page-empty.html"));
        await SweepAsync(fetcher);

        await _factory.WithDb(async db =>
        {
            var run = await db.PricePullRuns.Where(r => r.Store == Store.Lidl).OrderByDescending(r => r.StartedAt).FirstAsync();
            run.Outcome.Should().Be(PullOutcome.Partial);
            run.Message.Should().Contain("listed 3 of the 16 known products").And.Contain("90 percent").And.Contain("nothing was marked discontinued");
            run.Message.Should().NotContain("404").And.NotContain("empty");
            (await db.StoreProducts.CountAsync(p => p.DiscontinuedAt != null)).Should().Be(0);
            return 0;
        });
    }

    [Fact]
    public async Task A_page_of_tiles_that_are_all_unusable_is_an_empty_category_and_the_sweep_goes_on()
    {
        await CleanAsync();
        await SweepAsync(Shop());
        _clock.Advance(TimeSpan.FromDays(1));
        var unusable = Fixtures.Read("lidl-catalog-page-2.html")
            .Replace("erpNumber&quot;: &quot;90000003&quot;", "erpNumber&quot;: &quot;&quot;")
            .Replace("erpNumber&quot;: &quot;90000004&quot;", "erpNumber&quot;: &quot;&quot;");

        var fetcher = Shop().Serve(FruitVeg, unusable);
        await SweepAsync(fetcher);

        fetcher.Requested.Should().Contain(Chilled, "the category after the empty one is still walked");
        await _factory.WithDb(async db =>
        {
            (await db.StoreProducts.CountAsync(p => p.DiscontinuedAt != null)).Should().Be(0);
            var run = await db.PricePullRuns.Where(r => r.Store == Store.Lidl).OrderByDescending(r => r.StartedAt).FirstAsync();
            run.Outcome.Should().Be(PullOutcome.Ok);
            return 0;
        });
    }

    [Fact]
    public Task A_page_of_unusable_tiles_after_the_first_page_delists_nothing() =>
        AssertIncompleteSweepDelistsNothingAsync(
            Shop().Serve(
                Root + "?offset=12",
                Fixtures.Read("lidl-catalog-page-2.html").Replace("erpNumber&quot;: &quot;90000003&quot;", "erpNumber&quot;: &quot;&quot;")
                    .Replace("erpNumber&quot;: &quot;90000004&quot;", "erpNumber&quot;: &quot;&quot;")),
            "no usable products");

    [Fact]
    public Task A_night_with_an_empty_listing_page_matches_and_marks_nothing_discontinued() =>
        AssertNightMatchesAndMarksNothingDiscontinuedAsync(
            Shop().Serve(Chilled, Fixtures.Read("lidl-catalog-page-empty.html")), PullOutcome.Ok);

    [Fact]
    public Task A_partial_night_still_matches_and_marks_nothing_discontinued() =>
        AssertNightMatchesAndMarksNothingDiscontinuedAsync(
            Shop().Serve(Root + "?offset=12", new FetchResult(FetchStatus.Failed, null, "HTTP 500")), PullOutcome.Partial);

    private async Task AssertNightMatchesAndMarksNothingDiscontinuedAsync(FakeFetcher night, PullOutcome expected)
    {
        await CleanAsync();
        var (owner, _) = await _factory.OwnerAsync();
        await _factory.WithDb(async db =>
        {
            await db.ListItems.ExecuteDeleteAsync();
            await db.Products.ExecuteDeleteAsync();
            return 0;
        });
        var response = await owner.PostAsJsonAsync("/api/products", new { name = "Dairyfield unsalted butter 250g" });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var product = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await SweepAsync(Shop(), matching: true);
        await _factory.WithDb(async db =>
        {
            await db.MatchCandidates.ExecuteDeleteAsync();
            return 0;
        });
        _clock.Advance(TimeSpan.FromDays(1));

        await SweepAsync(night, matching: true);

        await _factory.WithDb(async db =>
        {
            var run = await db.PricePullRuns.Where(r => r.Store == Store.Lidl).OrderByDescending(r => r.StartedAt).FirstAsync();
            run.Outcome.Should().Be(expected);
            (await db.StoreProducts.CountAsync(p => p.DiscontinuedAt != null)).Should().Be(0);
            (await db.MatchCandidates.CountAsync(c => c.ProductId == product && c.Store == Store.Lidl))
                .Should().BeGreaterThan(0, "matching ran");
            return 0;
        });
    }

    [Fact]
    public async Task A_category_whose_first_page_only_repeats_another_category_is_still_walked_to_its_end()
    {
        await CleanAsync();
        var fetcher = Shop().Serve(
            Chilled + "?offset=12",
            Fixtures.Read("lidl-catalog-page-2.html").Replace("90000003", "90000005").Replace("90000004", "90000006"))
            .Serve(Chilled + "?offset=24", Fixtures.Read("lidl-catalog-page-empty.html"));

        await SweepAsync(fetcher);

        (await ProductsAsync()).Select(p => p.ExternalId).Should().Contain(["90000005", "90000006"]);
        fetcher.Requested.Should().Contain(Chilled + "?offset=24");
    }

    [Fact]
    public async Task A_tile_that_fails_validation_but_names_its_product_keeps_that_product_listed()
    {
        await CleanAsync();
        await SweepAsync(Shop());
        _clock.Advance(TimeSpan.FromDays(1));
        var page = Fixtures.Read("lidl-catalog-page-1.html")
            .Replace("&quot;fullTitle&quot;: &quot;DAIRYFIELD Unsalted Butter 250g&quot;", "&quot;fullTitle&quot;: &quot;&quot;")
            .Replace("&quot;title&quot;: &quot;Unsalted Butter 250g&quot;", "&quot;title&quot;: &quot;&quot;");
        page.Should().NotContain("Unsalted Butter", "the butter tile must really have no name left");

        await SweepAsync(Shop().Serve(Root, page));

        await _factory.WithDb(async db =>
        {
            var butter = await db.StoreProducts.SingleAsync(p => p.Store == Store.Lidl && p.ExternalId == "90000001");
            butter.DiscontinuedAt.Should().BeNull();
            butter.LastSeenAt.Should().BeOnOrAfter(_clock.GetUtcNow(), "it is still listed, only this night's tile was unusable");
            butter.Name.Should().Be("DAIRYFIELD Unsalted Butter 250g", "an unusable tile writes no field");
            var run = await db.PricePullRuns.Where(r => r.Store == Store.Lidl).OrderByDescending(r => r.StartedAt).FirstAsync();
            run.Outcome.Should().Be(PullOutcome.Ok);
            run.Read.Should().Be(16);
            return 0;
        });
    }

    [Fact]
    public async Task A_category_that_never_ends_is_cut_at_the_ceiling_and_delists_nothing()
    {
        await CleanAsync();
        await SweepAsync(Shop());
        _clock.Advance(TimeSpan.FromDays(1));
        var endless = Shop();
        for (var page = 2; page < 130; page++)
        {
            var listing = Fixtures.Read("lidl-catalog-page-2.html")
                .Replace("90000003", (91000000 + page * 2).ToString()).Replace("90000004", (91000001 + page * 2).ToString());
            endless.Serve($"{Root}?offset={page * LidlCatalogSweep.PageSize}", listing);
        }

        await SweepAsync(endless);

        endless.Requested.Count(u => u.StartsWith(Root)).Should().BeLessThanOrEqualTo(120);
        (await _factory.WithDb(db => db.StoreProducts.CountAsync(p => p.DiscontinuedAt != null))).Should().Be(0);
    }

    [Fact]
    public async Task Every_page_of_the_product_sitemap_becomes_a_row_named_from_its_slug_with_no_price_and_a_tile_keeps_its_own_name()
    {
        await CleanAsync();

        await SweepAsync(Shop(), barcodeCap: 0);

        var products = await ProductsAsync();
        products.Should().HaveCount(16, "4 tile products and 12 sitemap-only products");
        var salad = products.Single(p => p.ExternalId == "11001938");
        salad.Name.Should().Be("Milbona Xxl Salad Cheese");
        salad.Url.Should().Be("https://www.lidl.ie/p/milbona-xxl-salad-cheese/p11001938");
        salad.ImageUrl.Should().BeNull();
        products.Single(p => p.ExternalId == "90000001").Name.Should().Be("DAIRYFIELD Unsalted Butter 250g", "the sitemap also lists it, but the tile's name is better than its slug");
        await _factory.WithDb(async db =>
        {
            (await db.StoreProductPrices.AnyAsync(x => x.StoreProductId == salad.Id)).Should().BeFalse();
            return 0;
        });
    }

    [Fact]
    public async Task A_product_that_leaves_the_sitemap_and_the_tiles_is_marked_delisted_and_one_that_stays_is_not()
    {
        await CleanAsync();
        await SweepAsync(Shop(), barcodeCap: 0);
        _clock.Advance(TimeSpan.FromDays(1));
        var night = Fixtures.Read("lidl-product-sitemap.xml").Replace("https://www.lidl.ie/p/cien-men-5-blade-razor/p11000043", "https://www.lidl.ie/c/gone/s1");

        await SweepAsync(Shop().Serve(ProductSitemap, night), barcodeCap: 0);

        var products = await ProductsAsync();
        products.Where(p => p.DiscontinuedAt != null).Select(p => p.ExternalId).Should().Equal("11000043");
    }

    [Fact]
    public async Task A_product_sitemap_that_is_down_leaves_the_night_partial_and_delists_nothing()
    {
        await CleanAsync();
        await SweepAsync(Shop(), barcodeCap: 0);
        _clock.Advance(TimeSpan.FromDays(1));

        await SweepAsync(Shop().Serve(ProductSitemap, new FetchResult(FetchStatus.Failed, null, "HTTP 500")), barcodeCap: 0);

        await _factory.WithDb(async db =>
        {
            (await db.StoreProducts.CountAsync(p => p.DiscontinuedAt != null)).Should().Be(0);
            var run = await db.PricePullRuns.Where(r => r.Store == Store.Lidl).OrderByDescending(r => r.StartedAt).FirstAsync();
            run.Outcome.Should().Be(PullOutcome.Partial);
            run.Message.Should().Contain("product sitemap was not read");
            return 0;
        });
    }

    [Fact]
    public async Task A_refused_product_sitemap_ends_the_night_and_no_product_page_is_opened()
    {
        await CleanAsync();
        var fetcher = Shop().Serve(ProductSitemap, new FetchResult(FetchStatus.Blocked, null, "www.lidl.ie answered HTTP 403"));

        await SweepAsync(fetcher);

        fetcher.Requested.Where(u => u.Contains("/p/") && !u.Contains("/p/export/")).Should().BeEmpty();
        await _factory.WithDb(async db =>
        {
            (await db.PricePullRuns.SingleAsync(r => r.Store == Store.Lidl)).Outcome.Should().Be(PullOutcome.Blocked);
            return 0;
        });
    }

    private async Task<Guid> LinkFocacciaAsync()
    {
        var listingId = Guid.NewGuid();
        await _factory.OwnerAsync();
        await _factory.WithDb(async db =>
        {
            var owner = await db.Users.Select(u => u.Id).FirstAsync();
            var product = new Product { Id = Guid.NewGuid(), Name = "Focaccia", AddedAt = _clock.GetUtcNow(), AddedByUserId = owner };
            db.Products.Add(product);
            db.StoreListings.Add(new StoreListing { Id = listingId, ProductId = product.Id, Store = Store.Lidl, Url = FocacciaPage, AddedAt = _clock.GetUtcNow() });
            await db.SaveChangesAsync();
            return 0;
        });
        return listingId;
    }

    [Fact]
    public async Task A_sitemap_only_product_linked_to_a_shelf_product_has_its_page_read_and_gets_photo_category_barcode_and_price()
    {
        await CleanAsync();
        var listingId = await LinkFocacciaAsync();
        var fetcher = Shop();

        await SweepAsync(fetcher);

        fetcher.Requested.Should().Contain(FocacciaPage);
        fetcher.Requested.Count(u => u == FocacciaPage).Should().Be(1);
        await _factory.WithDb(async db =>
        {
            var focaccia = await db.StoreProducts.SingleAsync(p => p.Store == Store.Lidl && p.ExternalId == "11000431");
            focaccia.Name.Should().Be("CHEF SELECT Focaccia");
            focaccia.Brand.Should().Be("CHEF SELECT");
            focaccia.Barcode.Should().Be("04000000000013");
            focaccia.Category.Should().Be("Food and near food > Bakery > Fresh bread");
            focaccia.ImageUrl.Should().Be("https://www.lidl.ie/assets/gcp3284021da2a04527a3940a1b88a8da88.png");
            (await db.StoreProductPrices.SingleAsync(x => x.StoreProductId == focaccia.Id)).Price.Should().Be(2.99m);
            (await db.StoreListings.SingleAsync(l => l.Id == listingId)).StoreProductId.Should().Be(focaccia.Id);
            (await db.PriceObservations.SingleAsync(o => o.ListingId == listingId)).Price.Should().Be(2.99m);
            return 0;
        });
    }

    [Fact]
    public async Task A_linked_product_takes_the_nightly_cap_before_tile_products_and_the_cap_is_never_exceeded()
    {
        await CleanAsync();
        await LinkFocacciaAsync();
        var fetcher = Shop();

        await SweepAsync(fetcher, barcodeCap: 1);

        fetcher.Requested.Where(u => u.Contains("/p/") && !u.Contains("/p/export/")).Should().Equal(FocacciaPage);
    }

    [Fact]
    public async Task A_page_read_keeps_a_priced_tiles_offer_and_name()
    {
        await CleanAsync();
        await SweepAsync(Shop(), barcodeCap: 0);
        await LinkFocacciaAsync();
        _clock.Advance(TimeSpan.FromDays(1));
        var priced = await _factory.WithDb(async db =>
        {
            var butter = await db.StoreProducts.SingleAsync(p => p.ExternalId == "90000001");
            db.StoreListings.Add(new StoreListing { Id = Guid.NewGuid(), ProductId = (await db.Products.FirstAsync()).Id, Store = Store.Lidl, Url = ButterPage, AddedAt = _clock.GetUtcNow() });
            await db.SaveChangesAsync();
            return butter.Id;
        });
        var before = await _factory.WithDb(db => db.StoreProductPrices.Where(x => x.StoreProductId == priced).OrderByDescending(x => x.ObservedOn).FirstAsync());

        await SweepAsync(Shop());

        await _factory.WithDb(async db =>
        {
            var butter = await db.StoreProducts.SingleAsync(p => p.Id == priced);
            butter.Name.Should().Be("DAIRYFIELD Unsalted Butter 250g");
            var latest = await db.StoreProductPrices.Where(x => x.StoreProductId == priced).OrderByDescending(x => x.ObservedOn).FirstAsync();
            latest.Price.Should().Be(before.Price);
            latest.LoyaltyPrice.Should().Be(before.LoyaltyPrice);
            return 0;
        });
    }
}
