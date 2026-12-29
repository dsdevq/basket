using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Basket.Api.Data;
using Basket.Api.Guess;
using Basket.Api.Prices;
using Basket.Tests.Support;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Basket.Tests;

/// <summary>
/// The Guess button: <c>POST /api/list/items/{id}/guess</c> against Postgres, with the model replayed from a recorded run
/// (Fixtures/guess-zorbel.json). The words and products are invented. Source: the captain's ask for a Guess button on unmatched
/// list lines (BASK-52, part guess).
/// </summary>
public sealed class GuessTests : IClassFixture<GuessFactory>
{
    private static readonly Guid LidlJuice = Guid.Parse("11111111-0000-4000-8000-000000000001");
    private static readonly Guid LidlNectar = Guid.Parse("11111111-0000-4000-8000-000000000002");
    private static readonly Guid AldiJuice = Guid.Parse("11111111-0000-4000-8000-000000000003");

    private readonly GuessFactory _factory;

    public GuessTests(GuessFactory factory) => _factory = factory;

    /// <summary>An empty list, call log and cache, and a catalogue of three invented products in two shops.</summary>
    private async Task<HttpClient> SeedAsync()
    {
        var (owner, _) = await _factory.OwnerAsync();
        _factory.Model.Fail = false;
        _factory.Model.Requests.Clear();
        await _factory.WithDb(async db =>
        {
            await db.ListItems.ExecuteDeleteAsync();
            await db.GuessCalls.ExecuteDeleteAsync();
            await db.GuessCache.ExecuteDeleteAsync();
            await db.StoreListings.ExecuteDeleteAsync();
            await db.Products.ExecuteDeleteAsync();
            await db.StoreProducts.ExecuteDeleteAsync();
            var seen = DateTimeOffset.Parse("2026-11-14T03:00:00Z");
            db.StoreProducts.AddRange(
                Row(LidlJuice, Store.Lidl, "Zorbel Juice 1L", "Zorbel", seen),
                Row(LidlNectar, Store.Lidl, "Zorbel Nectar 1L", "Zorbel", seen),
                Row(AldiJuice, Store.Aldi, "Zorbel Juice Drink 1L", "Zorbel", seen));
            await db.SaveChangesAsync();
            return 0;
        });
        return owner;
    }

    private static StoreProduct Row(Guid id, Store store, string name, string brand, DateTimeOffset seen) => new()
    {
        Id = id,
        Store = store,
        ExternalId = id.ToString("N")[^12..],
        Url = $"https://{store.Host()}/p/{id:N}",
        Name = name,
        Brand = brand,
        SizeText = "1 l",
        FirstSeenAt = seen.AddDays(-30),
        LastSeenAt = seen,
    };

    private static async Task<Guid> AddLineAsync(HttpClient owner, string text)
    {
        var response = await owner.PostAsJsonAsync("/api/list/items", new { text });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task A_guess_answers_the_best_product_and_the_others_from_the_catalogue_and_drops_an_invented_id()
    {
        var owner = await SeedAsync();
        var line = await AddLineAsync(owner, "zorbel juice");

        var response = await owner.PostAsync($"/api/list/items/{line}/guess", null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("cached").GetBoolean().Should().BeFalse();
        body.GetProperty("best").GetProperty("name").GetString().Should().Be("Zorbel Juice 1L");
        body.GetProperty("best").GetProperty("catalog").GetProperty("store").GetString().Should().Be("lidl");
        body.GetProperty("best").GetProperty("productId").ValueKind.Should().Be(JsonValueKind.Null);
        // The recorded answer also names an id no search showed: it is dropped, and the Aldi row stays.
        body.GetProperty("others").EnumerateArray().Select(o => o.GetProperty("catalog").GetProperty("id").GetGuid()).Should().Equal(AldiJuice);
    }

    [Fact]
    public async Task A_catalogue_product_already_on_the_Shelf_comes_back_as_that_product()
    {
        var owner = await SeedAsync();
        var shelf = await _factory.WithDb(async db =>
        {
            var by = await db.Users.Select(u => u.Id).FirstAsync();
            var product = new Product { Id = Guid.NewGuid(), Name = "Zorbel Juice 1L", AddedAt = DateTimeOffset.UtcNow, AddedByUserId = by };
            db.Products.Add(product);
            db.StoreListings.Add(new StoreListing { Id = Guid.NewGuid(), ProductId = product.Id, Store = Store.Lidl, Url = $"https://{Store.Lidl.Host()}/p/{LidlJuice:N}", StoreProductId = LidlJuice, AddedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            return product.Id;
        });
        var line = await AddLineAsync(owner, "zorbel juice");

        var body = await (await owner.PostAsync($"/api/list/items/{line}/guess", null)).Content.ReadFromJsonAsync<JsonElement>();

        body.GetProperty("best").GetProperty("productId").GetGuid().Should().Be(shelf);
    }

    [Fact]
    public async Task Only_the_words_and_catalogue_names_reach_the_model_never_who_wrote_them()
    {
        var owner = await SeedAsync();
        var line = await AddLineAsync(owner, "zorbel juice");

        await owner.PostAsync($"/api/list/items/{line}/guess", null);

        var author = await _factory.WithDb(db => db.Users.Select(u => u.DisplayName).FirstAsync());
        var sent = _factory.Model.Requests.SelectMany(r => r.Messages).ToList();
        sent.OfType<UserWords>().Select(w => w.Text).Distinct().Should().Equal("zorbel juice");
        JsonSerializer.Serialize(sent.OfType<ToolResults>()).Should().Contain("Zorbel Juice 1L").And.NotContain(author);
        _factory.Model.Requests[0].System.Should().Contain("catalogue");
    }

    [Fact]
    public async Task Search_results_list_the_main_shop_first_then_the_others()
    {
        var owner = await SeedAsync();
        var line = await AddLineAsync(owner, "zorbel juice");

        await owner.PostAsync($"/api/list/items/{line}/guess", null);

        var first = _factory.Model.Requests[1].Messages.OfType<ToolResults>().Single().Results.Single().Content;
        var shops = JsonDocument.Parse(first).RootElement.EnumerateArray().Select(h => h.GetProperty("shop").GetString()).ToArray();
        shops.Should().Equal(RegionRegistry.Active.Shops.Select(s => s.Store.Slug()).Where(s => shops.Contains(s)));
        shops[0].Should().Be(RegionRegistry.Active.MainShop.Slug());
    }

    [Fact]
    public async Task The_tokens_a_guess_used_are_logged_and_counted()
    {
        var owner = await SeedAsync();
        var line = await AddLineAsync(owner, "zorbel juice");

        await owner.PostAsync($"/api/list/items/{line}/guess", null);

        var call = await _factory.WithDb(db => db.GuessCalls.SingleAsync());
        (call.InputTokens, call.OutputTokens, call.Model).Should().Be((812 + 1103 + 1290, 64 + 41 + 58, "recorded-model"));
        _factory.Usage.Lines.Should().Contain("Guess used 3205 input and 163 output tokens on recorded-model");
    }

    [Fact]
    public async Task The_same_words_in_other_case_and_spacing_are_answered_from_the_cache_without_a_model_call()
    {
        var owner = await SeedAsync();
        var first = await AddLineAsync(owner, "zorbel juice");
        await owner.PostAsync($"/api/list/items/{first}/guess", null);
        var again = await AddLineAsync(owner, "  ZORBEL   Juice ");

        var body = await (await owner.PostAsync($"/api/list/items/{again}/guess", null)).Content.ReadFromJsonAsync<JsonElement>();

        body.GetProperty("cached").GetBoolean().Should().BeTrue();
        body.GetProperty("best").GetProperty("name").GetString().Should().Be("Zorbel Juice 1L");
        (await _factory.WithDb(db => db.GuessCalls.CountAsync())).Should().Be(1);
    }

    [Fact]
    public async Task A_cached_answer_older_than_thirty_days_is_asked_again()
    {
        var owner = await SeedAsync();
        var line = await AddLineAsync(owner, "zorbel juice");
        await owner.PostAsync($"/api/list/items/{line}/guess", null);
        await _factory.WithDb(db => db.GuessCache.ExecuteUpdateAsync(s => s.SetProperty(e => e.CreatedAt, _factory.Clock.GetUtcNow().AddDays(-31))));

        var body = await (await owner.PostAsync($"/api/list/items/{line}/guess", null)).Content.ReadFromJsonAsync<JsonElement>();

        body.GetProperty("cached").GetBoolean().Should().BeFalse();
        (await _factory.WithDb(db => db.GuessCalls.CountAsync())).Should().Be(2);
    }

    [Fact]
    public async Task A_failed_model_call_answers_502_and_is_neither_cached_nor_counted()
    {
        var owner = await SeedAsync();
        var line = await AddLineAsync(owner, "zorbel juice");
        _factory.Model.Fail = true;

        var response = await owner.PostAsync($"/api/list/items/{line}/guess", null);

        response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString().Should().Be("guess_failed");
        (await _factory.WithDb(db => db.GuessCache.CountAsync())).Should().Be(0);
        (await _factory.WithDb(db => db.GuessCalls.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task A_line_already_linked_is_not_guessed()
    {
        var owner = await SeedAsync();
        var product = await _factory.WithDb(async db =>
        {
            var by = await db.Users.Select(u => u.Id).FirstAsync();
            var p = new Product { Id = Guid.NewGuid(), Name = "Zorbel Juice 1L", AddedAt = DateTimeOffset.UtcNow, AddedByUserId = by };
            db.Products.Add(p);
            await db.SaveChangesAsync();
            return p.Id;
        });
        var picked = await owner.PostAsJsonAsync("/api/list/items", new { productId = product });
        var line = (await picked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var response = await owner.PostAsync($"/api/list/items/{line}/guess", null);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task With_no_key_there_is_no_provider_and_no_button()
    {
        using var plain = new BasketFactory();
        var (owner, _) = await plain.OwnerAsync();
        var line = await AddLineAsync(owner, "zorbel juice");

        var status = await owner.GetFromJsonAsync<JsonElement>("/api/list/guess");
        var response = await owner.PostAsync($"/api/list/items/{line}/guess", null);

        status.GetProperty("available").GetBoolean().Should().BeFalse();
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task With_a_key_the_status_says_guess_is_available()
    {
        var owner = await SeedAsync();

        (await owner.GetFromJsonAsync<JsonElement>("/api/list/guess")).GetProperty("available").GetBoolean().Should().BeTrue();
    }
}

/// <summary>The daily cap, on a host whose cap is one call a day.</summary>
public sealed class GuessCapTests : IClassFixture<GuessCapTests.OneADay>
{
    public sealed class OneADay : GuessFactoryBase
    {
        public override int DailyCap => 1;
    }

    private readonly OneADay _factory;

    public GuessCapTests(OneADay factory) => _factory = factory;

    [Fact]
    public async Task A_second_model_call_the_same_day_is_refused_but_a_cached_answer_is_still_given()
    {
        var (owner, _) = await _factory.OwnerAsync();
        await _factory.WithDb(async db =>
        {
            await db.ListItems.ExecuteDeleteAsync();
            await db.GuessCalls.ExecuteDeleteAsync();
            await db.GuessCache.ExecuteDeleteAsync();
            await db.StoreProducts.ExecuteDeleteAsync();
            return 0;
        });
        var first = await Add(owner, "zorbel juice");
        var second = await Add(owner, "plinth cheese");
        var again = await Add(owner, "Zorbel juice");

        (await owner.PostAsync($"/api/list/items/{first}/guess", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var capped = await owner.PostAsync($"/api/list/items/{second}/guess", null);
        var cached = await owner.PostAsync($"/api/list/items/{again}/guess", null);

        capped.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await capped.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString().Should().Be("guess_cap");
        cached.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static async Task<Guid> Add(HttpClient owner, string text) =>
        (await (await owner.PostAsJsonAsync("/api/list/items", new { text })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
}
