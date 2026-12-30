using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Basket.Api.Data;
using Basket.Api.Matching;
using Basket.Api.Prices;
using Basket.Tests.Support;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Basket.Tests;

/// <summary>
/// The doors that take a shop from a request refuse a shop with no reader (Tesco, Dunnes, Centra, Polonez), so an old row's shop can be read
/// back but never added, proposed, searched, listed, confirmed or linked. Each door is one test here, and each seeds an old row
/// or listing that only that door's guard keeps out, so the test fails if the guard is removed.
/// </summary>
public sealed class ListedShopDoorsTests : IClassFixture<BasketFactory>
{
    private readonly BasketFactory _factory;

    public ListedShopDoorsTests(BasketFactory factory) => _factory = factory;

    [Theory]
    [InlineData("tesco")]
    [InlineData("dunnes")]
    public async Task Adding_a_list_item_at_a_shop_left_off_the_lists_is_refused(string shop)
    {
        var (owner, _) = await _factory.OwnerAsync();
        var product = await ProductAsync(owner, $"Old {shop} butter");
        await SeedListingAsync(product, Enum.Parse<Store>(shop, ignoreCase: true));

        var response = await owner.PostAsJsonAsync("/api/list/items", new { text = "Whole milk 2L", productId = product, store = shop });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, shop);
    }

    [Theory]
    [InlineData("tesco")]
    [InlineData("dunnes")]
    public async Task Setting_where_a_ticked_item_was_bought_at_a_shop_left_off_the_lists_is_refused(string shop)
    {
        var (owner, _) = await _factory.OwnerAsync();

        var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/list/items/{Guid.NewGuid()}/bought-at")
        {
            Content = JsonContent.Create(new { store = shop }),
        };
        var response = await owner.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, shop);
    }

    [Theory]
    [InlineData("tesco")]
    [InlineData("dunnes")]
    public async Task Proposing_a_match_from_a_shop_left_off_the_lists_is_refused(string shop)
    {
        var (owner, _) = await _factory.OwnerAsync();

        var response = await owner.PostAsJsonAsync($"/api/products/{Guid.NewGuid()}/candidates", new { store = shop, results = new[] { new { url = "https://example.test/p/1", title = "Whole milk 2L" } } });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, shop);
    }

    [Theory]
    [InlineData("tesco")]
    [InlineData("dunnes")]
    public async Task Searching_the_catalog_at_a_shop_left_off_the_lists_is_refused(string shop)
    {
        var (owner, _) = await _factory.OwnerAsync();

        var response = await owner.GetAsync($"/api/catalog/search?q=milk&store={shop}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, shop);
    }

    [Theory]
    [InlineData(Store.Tesco)]
    [InlineData(Store.Dunnes)]
    public async Task Linking_unlinking_and_reading_the_history_of_a_shop_left_off_the_lists_find_no_route(Store store)
    {
        var (owner, _) = await _factory.OwnerAsync();
        var shop = store.Slug();
        var product = await ProductAsync(owner, $"Old {store} milk");
        var listingUrl = await SeedListingAsync(product, store);

        (await owner.PutAsJsonAsync($"/api/products/{product}/stores/{shop}", new { url = "https://example.test/p/1" })).StatusCode.Should().Be(HttpStatusCode.NotFound, shop);
        (await owner.DeleteAsync($"/api/products/{product}/stores/{shop}")).StatusCode.Should().Be(HttpStatusCode.NotFound, shop);
        (await owner.GetAsync($"/api/products/{product}/stores/{shop}/history")).StatusCode.Should().Be(HttpStatusCode.NotFound, shop);

        (await _factory.WithDb(db => db.StoreListings.AsNoTracking().SingleAsync(l => l.ProductId == product && l.Store == store))).Url.Should().Be(listingUrl, shop);
    }

    [Theory]
    [InlineData(Store.Tesco, "https://www.tesco.ie/groceries/en-IE/products/254317390")]
    [InlineData(Store.Dunnes, "https://www.dunnesstoresgrocery.com/product/dunnes-stores-swede-100317581")]
    [InlineData(Store.Centra, "https://www.centra.ie/product/swede-100317581")]
    [InlineData(Store.Polonez, "https://polonez.example/product/swede-100317581")]
    public async Task A_product_page_of_a_shop_with_no_reader_is_not_linked(Store store, string page)
    {
        var (owner, _) = await _factory.OwnerAsync();
        var product = await ProductAsync(owner, $"Linking {store} milk");

        var response = await owner.PutAsJsonAsync($"/api/products/{product}/stores/{store.Slug()}", new { url = page });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, store.ToString());
        (await _factory.WithDb(db => db.StoreListings.AnyAsync(l => l.ProductId == product))).Should().BeFalse(store.ToString());
    }

    [Fact]
    public async Task A_catalog_search_with_no_shop_named_finds_only_the_listed_shops()
    {
        var (owner, _) = await _factory.OwnerAsync();
        await SeedCatalogAsync(Store.Lidl, "Quillfeather Oat Milk");
        await SeedCatalogAsync(Store.Tesco, "Quillfeather Tesco Oat Milk");
        await SeedCatalogAsync(Store.Dunnes, "Quillfeather Dunnes Oat Milk");

        var body = await JsonAsync(await owner.GetAsync("/api/catalog/search?q=quillfeather"));

        body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("store").GetString()).Should().Equal("lidl");
    }

    [Theory]
    [InlineData(Store.Tesco)]
    [InlineData(Store.Dunnes)]
    public async Task Adding_a_product_from_a_catalog_row_at_a_shop_left_off_the_lists_finds_no_row(Store store)
    {
        var (owner, _) = await _factory.OwnerAsync();
        var row = await SeedCatalogAsync(store, $"Quillfeather {store} Rice");

        var response = await owner.PostAsJsonAsync("/api/products", new { catalogId = row });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, store.ToString());
        (await _factory.WithDb(db => db.Products.AnyAsync(p => p.Name.Contains("Quillfeather"), CancellationToken.None))).Should().BeFalse();
    }

    [Theory]
    [InlineData(Store.Tesco)]
    [InlineData(Store.Dunnes)]
    public async Task An_open_proposal_from_a_shop_left_off_the_lists_is_neither_listed_nor_confirmed(Store store)
    {
        var (owner, _) = await _factory.OwnerAsync();
        var product = await ProductAsync(owner, $"Proposed {store} butter");
        var candidate = Guid.NewGuid();
        await _factory.WithDb(async db =>
        {
            db.MatchCandidates.Add(new MatchCandidate
            {
                Id = candidate, ProductId = product, Store = store, Url = "https://example.test/p/butter", Title = "Old butter",
                Basis = MatchBasis.NameAndSize, Score = 70, Status = CandidateStatus.Proposed, ProposedAt = _factory.Clock.GetUtcNow(),
            });
            await db.SaveChangesAsync();
            return 0;
        });

        var listed = await JsonAsync(await owner.GetAsync($"/api/products/{product}/candidates"));
        listed.GetProperty("candidates").EnumerateArray().Should().BeEmpty(store.ToString());
        (await owner.PostAsync($"/api/products/{product}/candidates/{candidate}/confirm", null)).StatusCode.Should().Be(HttpStatusCode.NotFound, store.ToString());
    }

    private async Task<string> SeedListingAsync(Guid product, Store store)
    {
        var url = $"https://example.test/{store.Slug()}/old-listing";
        await _factory.WithDb(async db =>
        {
            db.StoreListings.Add(new StoreListing { Id = Guid.NewGuid(), ProductId = product, Store = store, Url = url, AddedAt = _factory.Clock.GetUtcNow() });
            await db.SaveChangesAsync();
            return 0;
        });
        return url;
    }

    private async Task<Guid> ProductAsync(HttpClient owner, string name)
    {
        var response = await owner.PostAsJsonAsync("/api/products", new { name });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private Task<Guid> SeedCatalogAsync(Store store, string name) => _factory.WithDb(async db =>
    {
        var row = new StoreProduct
        {
            Id = Guid.NewGuid(),
            Store = store,
            ExternalId = Guid.NewGuid().ToString("N")[..12],
            Url = $"https://example.test/{store}/{Guid.NewGuid():N}",
            Name = name,
            FirstSeenAt = _factory.Clock.GetUtcNow().AddDays(-30),
            LastSeenAt = _factory.Clock.GetUtcNow(),
        };
        db.StoreProducts.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    });

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
