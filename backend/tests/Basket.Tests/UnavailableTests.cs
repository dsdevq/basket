using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Basket.Api.Data;
using Basket.Api.Prices;
using Basket.Tests.Support;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Basket.Tests;

/// <summary>
/// The owner's ask: in the shop, a line that is not on the shelf is marked unavailable instead of deleted, so the line stays on the
/// list and the miss is kept. The open trip records it with the shop, and "Done shopping" files it into History.
/// </summary>
public sealed class UnavailableTests
{
    private static async Task<Guid> AddAsync(HttpClient client, string text)
    {
        var response = await client.PostAsJsonAsync("/api/list/items", new { text });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static Task<HttpResponseMessage> MarkAsync(HttpClient client, Guid id, string? store = null) =>
        client.PutAsJsonAsync($"/api/list/items/{id}/unavailable", new { store });

    private static async Task<JsonElement> LineAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/list")).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == id);

    private static Task<UnavailableItem[]> RecordsAsync(BasketFactory factory) =>
        factory.WithDb(db => db.UnavailableItems.AsNoTracking().OrderBy(u => u.MarkedAt).ToArrayAsync());

    /// <summary>Whole milk on the Shelf, priced at Lidl only today, so the plan names Lidl as its shop.</summary>
    private static async Task<Guid> PickMilkAsync(BasketFactory factory, HttpClient client)
    {
        var today = RegionRegistry.Active.DayOf(factory.Clock.GetUtcNow());
        var milk = await factory.WithDb(async db =>
        {
            var by = await db.Users.Select(u => u.Id).FirstAsync();
            var product = new Product { Id = Guid.NewGuid(), Name = "Whole milk 2L", AddedAt = DateTimeOffset.UtcNow, AddedByUserId = by };
            var listing = new StoreListing { Id = Guid.NewGuid(), ProductId = product.Id, Store = Store.Lidl, Url = "https://www.lidl.ie/p/milk/p11000", AddedAt = DateTimeOffset.UtcNow };
            db.Products.Add(product);
            db.StoreListings.Add(listing);
            db.PriceObservations.Add(new PriceObservation { Id = Guid.NewGuid(), ListingId = listing.Id, ObservedOn = today, ObservedAt = factory.Clock.GetUtcNow(), Price = 1.29m, InStock = true });
            await db.SaveChangesAsync();
            return product.Id;
        });
        var response = await client.PostAsJsonAsync("/api/list/items", new { productId = milk, store = (string?)null });
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Marking_a_line_unavailable_keeps_it_on_the_list_and_records_the_miss_at_the_plans_shop()
    {
        await using var factory = new BasketFactory();
        var (owner, _) = await factory.OwnerAsync();
        var line = await PickMilkAsync(factory, owner);
        factory.Clock.Advance(TimeSpan.FromMinutes(5));

        var marked = await MarkAsync(owner, line);

        marked.StatusCode.Should().Be(HttpStatusCode.OK);
        var answer = await marked.Content.ReadFromJsonAsync<JsonElement>();
        answer.GetProperty("unavailable").GetBoolean().Should().BeTrue();
        answer.GetProperty("unavailableStore").GetString().Should().Be("lidl");
        answer.GetProperty("checked").GetBoolean().Should().BeFalse();
        (await LineAsync(owner, line)).GetProperty("unavailable").GetBoolean().Should().BeTrue("the line stays on the list");
        var record = (await RecordsAsync(factory)).Should().ContainSingle().Subject;
        record.Text.Should().Be("Whole milk 2L");
        record.Store.Should().Be(Store.Lidl);
        record.ListItemId.Should().Be(line);
        record.MarkedAt.Should().BeCloseTo(factory.Clock.GetUtcNow(), TimeSpan.FromMilliseconds(1));
        record.MarkedByUserId.Should().NotBeNull();
        var openTrip = await factory.WithDb(db => db.Trips.AsNoTracking().SingleAsync(t => t.ClosedAt == null));
        record.TripId.Should().Be(openTrip.Id, "the first mark of a trip opens it, as a tick does");
    }

    [Fact]
    public async Task The_shop_can_be_chosen_and_a_second_mark_keeps_it()
    {
        await using var factory = new BasketFactory();
        var (owner, _) = await factory.OwnerAsync();
        var (her, _) = await factory.MemberAsync("Her");
        var bread = await AddAsync(owner, "Хліб");

        (await (await MarkAsync(owner, bread)).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("unavailableStore").ValueKind.Should().Be(JsonValueKind.Null, "a typed line has no pick and no plan's shop");
        (await (await MarkAsync(owner, bread, "aldi")).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("unavailableStore").GetString().Should().Be("aldi");
        (await MarkAsync(her, bread)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await RecordsAsync(factory)).Should().ContainSingle().Which.Store.Should().Be(Store.Aldi, "a second phone marking it does not undo the chosen shop");
    }

    [Fact]
    public async Task Marking_needs_a_known_shop_a_line_that_exists_and_one_not_ticked()
    {
        await using var factory = new BasketFactory();
        var (owner, _) = await factory.OwnerAsync();
        var bread = await AddAsync(owner, "Bread");

        (await MarkAsync(owner, bread, "costco")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await MarkAsync(owner, Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.DeleteAsync($"/api/list/items/{Guid.NewGuid()}/unavailable")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await owner.PatchAsJsonAsync($"/api/list/items/{bread}", new { @checked = true });
        var ticked = await MarkAsync(owner, bread);
        ticked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ticked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString().Should().Be("ticked");
        (await RecordsAsync(factory)).Should().BeEmpty();
    }

    [Fact]
    public async Task Ticking_or_putting_back_an_unavailable_line_takes_the_miss_out()
    {
        await using var factory = new BasketFactory();
        var (owner, _) = await factory.OwnerAsync();
        var eggs = await AddAsync(owner, "Eggs");
        var butter = await AddAsync(owner, "Butter");
        await MarkAsync(owner, eggs);
        await MarkAsync(owner, butter);

        var ticked = await owner.PatchAsJsonAsync($"/api/list/items/{eggs}", new { @checked = true });
        var putBack = await owner.DeleteAsync($"/api/list/items/{butter}/unavailable");

        (await ticked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("unavailable").GetBoolean().Should().BeFalse("found after all: it was bought");
        putBack.StatusCode.Should().Be(HttpStatusCode.OK);
        (await putBack.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("unavailable").GetBoolean().Should().BeFalse();
        (await RecordsAsync(factory)).Should().BeEmpty();
    }

    [Fact]
    public async Task Deleting_an_unavailable_line_keeps_the_miss_in_the_trip()
    {
        await using var factory = new BasketFactory();
        var (owner, _) = await factory.OwnerAsync();
        var line = await AddAsync(owner, "Rice");
        await MarkAsync(owner, line, "lidl");

        (await owner.DeleteAsync($"/api/list/items/{line}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var record = (await RecordsAsync(factory)).Should().ContainSingle().Subject;
        record.Text.Should().Be("Rice");
        record.ListItemId.Should().BeNull();
    }

    [Fact]
    public async Task Done_shopping_files_the_miss_into_history_and_the_line_is_to_buy_again()
    {
        await using var factory = new BasketFactory();
        var (owner, _) = await factory.OwnerAsync();
        var milk = await PickMilkAsync(factory, owner);
        var bread = await AddAsync(owner, "Bread");
        await MarkAsync(owner, milk);
        await owner.PatchAsJsonAsync($"/api/list/items/{bread}", new { @checked = true });
        factory.Clock.Advance(TimeSpan.FromMinutes(20));

        var closed = await owner.PostAsync("/api/list/close", null);

        closed.StatusCode.Should().Be(HttpStatusCode.Created);
        var trip = (await owner.GetFromJsonAsync<JsonElement>("/api/trips")).GetProperty("trips").EnumerateArray().Should().ContainSingle().Subject;
        trip.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("text").GetString()).Should().Equal("Bread");
        var missed = trip.GetProperty("unavailable").EnumerateArray().Should().ContainSingle().Subject;
        missed.GetProperty("text").GetString().Should().Be("Whole milk 2L");
        missed.GetProperty("store").GetString().Should().Be("lidl");
        missed.GetProperty("markedBy").GetProperty("name").GetString().Should().Be("Owner");
        var items = (await owner.GetFromJsonAsync<JsonElement>("/api/list")).GetProperty("items").EnumerateArray().ToArray();
        var left = items.Should().ContainSingle("the ticked line left the list and the unavailable one stayed").Subject;
        left.GetProperty("id").GetGuid().Should().Be(milk);
        left.GetProperty("unavailable").GetBoolean().Should().BeFalse("the next trip starts with it to buy");
        left.GetProperty("checked").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task A_trip_that_found_nothing_closes_with_its_misses()
    {
        await using var factory = new BasketFactory();
        var (owner, _) = await factory.OwnerAsync();
        await MarkAsync(owner, await AddAsync(owner, "Oat milk"), "aldi");

        var closed = await owner.PostAsync("/api/list/close", null);

        closed.StatusCode.Should().Be(HttpStatusCode.Created);
        var trip = await closed.Content.ReadFromJsonAsync<JsonElement>();
        trip.GetProperty("items").GetArrayLength().Should().Be(0);
        trip.GetProperty("unavailable").EnumerateArray().Select(u => u.GetProperty("store").GetString()).Should().Equal("aldi");
        (await owner.PostAsync("/api/list/close", null)).StatusCode.Should().Be(HttpStatusCode.Conflict, "nothing is ticked or marked now");
    }
}
