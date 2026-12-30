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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Basket.Tests;

/// <summary>
/// The crew's mapping of Shelf products (BASK-91, part crew-mapping; docs/decisions.md "The crew links matches"): what a crew link is,
/// what apply skips, that undo returns the database to its starting counts, and that Unlink keeps a pair from coming back. Synthetic
/// products and shop ids; the database is a real Postgres.
/// </summary>
public sealed class CrewLinksTests : IClassFixture<BasketFactory>
{
    private const string Milk = "Whole milk 2L";

    private readonly BasketFactory _factory;

    public CrewLinksTests(BasketFactory factory) => _factory = factory;

    private async Task<HttpClient> CleanAsync()
    {
        var (owner, _) = await _factory.OwnerAsync();
        await _factory.WithDb(async db =>
        {
            await db.ListItems.ExecuteDeleteAsync();
            await db.Products.ExecuteDeleteAsync();
            await db.StoreProducts.ExecuteDeleteAsync();
            return 0;
        });
        return owner;
    }

    private static async Task<Guid> AddAsync(HttpClient owner, string name)
    {
        var response = await owner.PostAsJsonAsync("/api/products", new { name });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<StoreProduct> AldiRowAsync(string number, string name, string size = "2 L")
    {
        var id = number.PadLeft(18, '0');
        var item = new CatalogItem(id, $"https://www.aldi.ie/product/item-{id}", name, null, size, ImageUrl: "https://images.example.test/p.jpg", Price: 1.49m);
        CatalogReading.TryCreate(Store.Aldi, item, out var reading, out var reason).Should().BeTrue(reason);
        return await _factory.WithDb(async db =>
        {
            await new CatalogRecorder(db, new PriceRecorder(db)).RecordAsync(Store.Aldi, [reading!], _factory.Clock.GetUtcNow(), CancellationToken.None);
            await db.SaveChangesAsync();
            return await db.StoreProducts.AsNoTracking().SingleAsync(p => p.Store == Store.Aldi && p.ExternalId == id);
        });
    }

    private Task ProposeAsync(Guid product, StoreProduct row) =>
        _factory.WithDb(async db =>
        {
            db.MatchCandidates.Add(new MatchCandidate { Id = Guid.NewGuid(), ProductId = product, Store = Store.Aldi, Url = row.Url, Title = row.Name, Basis = MatchBasis.NameAndSize, Score = 80, Status = CandidateStatus.Proposed, ProposedAt = _factory.Clock.GetUtcNow() });
            await db.SaveChangesAsync();
            return 0;
        });

    private Task<MapApplied> ApplyAsync(Guid run, params (Guid Product, string Shop, Guid Row, string Confidence)[] decisions) =>
        _factory.WithDb(db => MapProducts.ApplyAsync(db, new MapDecisions(decisions.Select(d => new MapDecision(d.Product, d.Shop, d.Row, d.Confidence)).ToList()), run, _factory.Clock.GetUtcNow(), CancellationToken.None));

    private Task<(int Listings, int Observations, int Proposed, int Settled, int Rejected)> CountsAsync() =>
        _factory.WithDb(async db => (
            await db.StoreListings.CountAsync(),
            await db.PriceObservations.CountAsync(),
            await db.MatchCandidates.CountAsync(c => c.Status == CandidateStatus.Proposed),
            await db.MatchCandidates.CountAsync(c => c.Status == CandidateStatus.Settled),
            await db.MatchCandidates.CountAsync(c => c.Status == CandidateStatus.Rejected)));

    [Fact]
    public async Task Apply_links_the_page_as_a_confirmed_crew_link_and_sets_the_proposals_aside()
    {
        var owner = await CleanAsync();
        var milk = await AddAsync(owner, Milk);
        var row = await AldiRowAsync("1001", "Fresh whole milk");
        await ProposeAsync(milk, row);
        var run = Guid.NewGuid();

        var result = await ApplyAsync(run, (milk, "aldi", row.Id, "unsure"));

        result.Linked.Should().Be(1);
        result.Skipped.Should().BeEmpty();
        await _factory.WithDb(async db =>
        {
            var listing = await db.StoreListings.AsNoTracking().SingleAsync(l => l.ProductId == milk && l.Store == Store.Aldi);
            listing.Url.Should().Be(row.Url);
            listing.ConfirmedAt.Should().NotBeNull("a crew link counts wherever a confirmed equivalent counts");
            listing.LinkedByBasketAt.Should().NotBeNull();
            listing.LinkRunId.Should().Be(run);
            listing.StoreProductId.Should().Be(row.Id);
            (await db.PriceObservations.CountAsync(o => o.ListingId == listing.Id)).Should().Be(1, "the catalogue row's price is the first reading");
            (await db.MatchCandidates.SingleAsync()).Status.Should().Be(CandidateStatus.Settled);
            return 0;
        });

        var shelf = await owner.GetFromJsonAsync<JsonElement>("/api/products");
        var aldi = shelf.GetProperty("products").EnumerateArray().Single().GetProperty("stores").EnumerateArray().Single(s => s.GetProperty("store").GetString() == "aldi");
        aldi.GetProperty("listing").GetProperty("linkedByBasket").GetBoolean().Should().BeTrue();
        aldi.GetProperty("listing").GetProperty("confirmed").GetBoolean().Should().BeTrue();
        aldi.GetProperty("candidates").GetInt32().Should().Be(0, "the settled proposals are not open suggestions");
    }

    [Fact]
    public async Task A_shop_with_a_crew_link_is_skipped_by_the_matcher_like_a_confirmed_one()
    {
        var owner = await CleanAsync();
        var milk = await AddAsync(owner, Milk);
        var linked = await AldiRowAsync("1002", "Fresh whole milk");
        await ApplyAsync(Guid.NewGuid(), (milk, "aldi", linked.Id, "sure"));
        await AldiRowAsync("1003", "Whole milk");

        await _factory.WithDb(async db =>
        {
            await new ServerCandidates(db, _factory.Clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<ServerCandidates>.Instance).RunForProductAsync(milk, CancellationToken.None);
            (await db.MatchCandidates.CountAsync(c => c.ProductId == milk && c.Store == Store.Aldi)).Should().Be(0);
            return 0;
        });
    }

    [Fact]
    public async Task Apply_skips_what_a_person_or_the_matcher_already_linked_what_was_rejected_and_unknown_rows()
    {
        var owner = await CleanAsync();
        var linkedAlready = await AddAsync(owner, "Free range eggs 12");
        var rejectedPair = await AddAsync(owner, Milk);
        var other = await AddAsync(owner, "Butter 250g");
        var personRow = await AldiRowAsync("2001", "Free range eggs");
        var crewRow = await AldiRowAsync("2002", "Whole milk");
        var butter = await AldiRowAsync("2003", "Irish butter", "250 g");
        (await owner.PutAsJsonAsync($"/api/products/{linkedAlready}/stores/aldi", new { url = personRow.Url })).StatusCode.Should().Be(HttpStatusCode.OK);
        await _factory.WithDb(async db =>
        {
            db.MatchCandidates.Add(new MatchCandidate { Id = Guid.NewGuid(), ProductId = rejectedPair, Store = Store.Aldi, Url = crewRow.Url, Basis = MatchBasis.NameOnly, Score = 50, Status = CandidateStatus.Rejected, ProposedAt = _factory.Clock.GetUtcNow() });
            await db.SaveChangesAsync();
            return 0;
        });
        var before = await CountsAsync();

        var result = await ApplyAsync(Guid.NewGuid(),
            (linkedAlready, "aldi", crewRow.Id, "sure"),
            (rejectedPair, "aldi", crewRow.Id, "sure"),
            (other, "aldi", Guid.NewGuid(), "sure"),
            (other, "aldi", butter.Id, "maybe"),
            (Guid.NewGuid(), "aldi", butter.Id, "sure"),
            (other, "tesco", butter.Id, "sure"));

        result.Linked.Should().Be(0);
        result.Skipped.Select(s => s.Reason).Should().Equal("already_linked", "rejected", "unknown_catalogue_row", "confidence_invalid", "unknown_product", "unknown_shop");
        (await CountsAsync()).Should().Be(before);
        (await _factory.WithDb(db => db.StoreListings.AsNoTracking().SingleAsync())).LinkedByBasketAt.Should().BeNull("the person's page is untouched");
    }

    [Fact]
    public async Task Undo_removes_exactly_the_runs_links_and_the_database_is_back_to_its_starting_counts()
    {
        var owner = await CleanAsync();
        var milk = await AddAsync(owner, Milk);
        var eggs = await AddAsync(owner, "Free range eggs 12");
        var milkRow = await AldiRowAsync("3001", "Fresh whole milk");
        var eggRow = await AldiRowAsync("3002", "Free range eggs", "12 each");
        await ProposeAsync(milk, milkRow);
        var start = await CountsAsync();
        var run = Guid.NewGuid();
        var kept = Guid.NewGuid();
        await ApplyAsync(run, (milk, "aldi", milkRow.Id, "sure"));
        await ApplyAsync(kept, (eggs, "aldi", eggRow.Id, "sure"));
        (await CountsAsync()).Should().NotBe(start);

        var removed = await _factory.WithDb(db => CrewLinks.UndoAsync(db, run, CancellationToken.None));

        removed.Should().Be(1);
        var after = await CountsAsync();
        after.Listings.Should().Be(1, "only the other run's link is left");
        (await _factory.WithDb(db => db.StoreListings.AsNoTracking().SingleAsync())).ProductId.Should().Be(eggs);
        after.Proposed.Should().Be(start.Proposed);
        after.Settled.Should().Be(0);
        await _factory.WithDb(db => CrewLinks.UndoAsync(db, kept, CancellationToken.None));
        (await CountsAsync()).Should().Be(start);
    }

    [Fact]
    public async Task Undo_leaves_a_link_a_person_has_taken_over_since()
    {
        var owner = await CleanAsync();
        var milk = await AddAsync(owner, Milk);
        var row = await AldiRowAsync("3101", "Fresh whole milk");
        var run = Guid.NewGuid();
        await ApplyAsync(run, (milk, "aldi", row.Id, "sure"));
        (await owner.PutAsJsonAsync($"/api/products/{milk}/stores/aldi", new { url = row.Url })).StatusCode.Should().Be(HttpStatusCode.OK);

        var removed = await _factory.WithDb(db => CrewLinks.UndoAsync(db, run, CancellationToken.None));

        removed.Should().Be(0);
        var listing = await _factory.WithDb(db => db.StoreListings.AsNoTracking().SingleAsync());
        listing.ConfirmedAt.Should().NotBeNull();
        listing.LinkedByBasketAt.Should().BeNull("a person's link always wins");
        listing.LinkRunId.Should().BeNull();
    }

    [Fact]
    public async Task Unlink_removes_a_crew_link_records_a_rejection_and_reopens_the_proposals_and_apply_never_relinks_it()
    {
        var owner = await CleanAsync();
        var milk = await AddAsync(owner, Milk);
        var row = await AldiRowAsync("4001", "Fresh whole milk");
        var second = await AldiRowAsync("4002", "Whole milk");
        await ProposeAsync(milk, row);
        await ProposeAsync(milk, second);
        await ApplyAsync(Guid.NewGuid(), (milk, "aldi", row.Id, "sure"));

        (await owner.DeleteAsync($"/api/products/{milk}/stores/aldi")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var counts = await CountsAsync();
        counts.Should().Be((0, 0, 1, 0, 1));
        (await _factory.WithDb(db => db.MatchCandidates.AsNoTracking().SingleAsync(c => c.Status == CandidateStatus.Rejected))).Url.Should().Be(row.Url);
        var again = await ApplyAsync(Guid.NewGuid(), (milk, "aldi", row.Id, "sure"));
        again.Skipped.Single().Reason.Should().Be("rejected");
        (await ApplyAsync(Guid.NewGuid(), (milk, "aldi", second.Id, "sure"))).Linked.Should().Be(1, "another page is still open to the crew");
    }

    [Fact]
    public async Task Removing_a_page_a_person_chose_records_a_rejection_so_the_crew_never_links_it_again()
    {
        var owner = await CleanAsync();
        var milk = await AddAsync(owner, Milk);
        var row = await AldiRowAsync("4101", "Fresh whole milk");
        (await owner.PutAsJsonAsync($"/api/products/{milk}/stores/aldi", new { url = row.Url })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await owner.DeleteAsync($"/api/products/{milk}/stores/aldi")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await CountsAsync()).Should().Be((0, 0, 0, 0, 1));
        (await ApplyAsync(Guid.NewGuid(), (milk, "aldi", row.Id, "sure"))).Skipped.Single().Reason.Should().Be("rejected");
    }

    [Fact]
    public async Task A_person_choosing_another_page_replaces_a_crew_link_and_clears_its_mark()
    {
        var owner = await CleanAsync();
        var milk = await AddAsync(owner, Milk);
        var row = await AldiRowAsync("5001", "Fresh whole milk");
        var mine = await AldiRowAsync("5002", "Whole milk");
        await ProposeAsync(milk, row);
        await ApplyAsync(Guid.NewGuid(), (milk, "aldi", row.Id, "sure"));

        var put = await owner.PutAsJsonAsync($"/api/products/{milk}/stores/aldi", new { url = mine.Url });

        put.StatusCode.Should().Be(HttpStatusCode.OK);
        var listing = (await put.Content.ReadFromJsonAsync<JsonElement>());
        listing.GetProperty("linkedByBasket").GetBoolean().Should().BeFalse();
        listing.GetProperty("confirmed").GetBoolean().Should().BeTrue();
        listing.GetProperty("url").GetString().Should().Be(mine.Url);
        (await CountsAsync()).Should().Be((1, 0, 0, 0, 0), "the settled proposals went with the person's choice");
    }

    [Fact]
    public async Task Export_lists_each_shelf_product_with_its_trips_suggestions_and_catalogue_candidates_and_writes_nothing()
    {
        var owner = await CleanAsync();
        var milk = await AddAsync(owner, Milk);
        await AddAsync(owner, "Butter 250g");
        var milkRow = await AldiRowAsync("6001", "Fresh whole milk");
        await AldiRowAsync("6002", "Irish butter", "250 g");
        await ProposeAsync(milk, milkRow);
        for (var trip = 0; trip < 2; trip++)
        {
            var added = await owner.PostAsJsonAsync("/api/list/items", new { productId = milk, store = (string?)null });
            var id = (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            (await owner.PatchAsJsonAsync($"/api/list/items/{id}", new { @checked = true })).StatusCode.Should().Be(HttpStatusCode.OK);
            (await owner.PostAsync("/api/list/close", null)).StatusCode.Should().Be(HttpStatusCode.Created);
            _factory.Clock.Advance(TimeSpan.FromDays(1));
        }

        var before = await CountsAsync();
        var export = await _factory.WithDb(db => MapProducts.ExportAsync(db, _factory.Clock.GetUtcNow(), CancellationToken.None));

        export.Products.Select(p => (p.Name, p.Trips)).Should().Equal([(Milk, 2), ("Butter 250g", 0)], "most bought first");
        var aldi = export.Products[0].Shops.Single(s => s.Shop == "aldi");
        aldi.Suggestions.Should().ContainSingle().Which.Catalogue.Should().Be(milkRow.Id);
        var candidate = aldi.Candidates.Should().ContainSingle(c => c.Catalogue == milkRow.Id).Subject;
        candidate.Photo.Should().BeTrue();
        candidate.Price.Should().Be(1.49m);
        export.Products[1].Shops.Single(s => s.Shop == "aldi").Candidates.Should().ContainSingle(c => c.Name == "Irish butter");
        (await CountsAsync()).Should().Be(before);
    }

    [Fact]
    public async Task Export_leaves_out_a_page_a_person_turned_down_so_the_crew_never_picks_it_again()
    {
        var owner = await CleanAsync();
        var milk = await AddAsync(owner, Milk);
        var turnedDown = await AldiRowAsync("7001", "Fresh whole milk");
        var other = await AldiRowAsync("7002", "Whole milk");
        await ApplyAsync(Guid.NewGuid(), (milk, "aldi", turnedDown.Id, "sure"));
        (await owner.DeleteAsync($"/api/products/{milk}/stores/aldi")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var export = await _factory.WithDb(db => MapProducts.ExportAsync(db, _factory.Clock.GetUtcNow(), CancellationToken.None));

        export.Products.Single().Shops.Single(s => s.Shop == "aldi").Candidates.Select(c => c.Catalogue).Should().Equal(other.Id);
    }

    [Fact]
    public async Task Apply_reads_the_decisions_from_standard_input_when_the_file_is_a_dash_and_prints_the_run()
    {
        var owner = await CleanAsync();
        var milk = await AddAsync(owner, Milk);
        var row = await AldiRowAsync("7101", "Fresh whole milk");
        var connection = await _factory.WithDb(db => Task.FromResult(db.Database.GetConnectionString()!));
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = connection }).Build();
        var stdin = new StringReader($$"""{"decisions":[{"product":"{{milk}}","shop":"aldi","catalogue":"{{row.Id}}","confidence":"sure"}]}""");
        var stdout = new StringWriter();

        var exit = await MapProducts.RunAsync(["apply", "-"], configuration, stdout, new StringWriter(), CancellationToken.None, stdin);

        exit.Should().Be(0);
        var printed = JsonDocument.Parse(stdout.ToString()).RootElement;
        printed.GetProperty("linked").GetInt32().Should().Be(1);
        (await _factory.WithDb(db => db.StoreListings.AsNoTracking().SingleAsync())).LinkRunId.Should().Be(printed.GetProperty("run").GetGuid());
    }
}
