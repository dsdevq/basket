using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Basket.Api.Data;
using Basket.Api.Prices;
using Basket.Tests.Support;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Basket.Tests;

/// <summary>
/// A receipt photo becomes a trip (BASK-91, part receipt-prices): <c>/api/receipts</c> against Postgres, with the model answering at
/// its HTTP boundary from Fixtures/receipt-answer.json, a Messages API answer for an invented till receipt. Its card number and server
/// lines are the personal details the reader must not pass on. Sources: the captain's ask for receipt photos for the shops that have no
/// price source, the plan's rules (the person confirms every line; the photo is not kept; no key hides the model; a daily cap).
/// </summary>
public sealed class ReceiptPhotoTests : IClassFixture<ReceiptFactory>, IClassFixture<CappedReceiptFactory>
{
    private static readonly byte[] Photo = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5, 6, 7, 8];

    private readonly ReceiptFactory _factory;
    private readonly CappedReceiptFactory _capped;

    public ReceiptPhotoTests(ReceiptFactory factory, CappedReceiptFactory capped)
    {
        _factory = factory;
        _capped = capped;
    }

    private static async Task<(Guid Milk, Guid Bananas, Guid Bread)> SeedShelfAsync(BasketFactory factory, params (string Name, Guid Id)[] extra)
    {
        await factory.OwnerAsync();
        return await factory.WithDb(async db =>
        {
            await db.PaidPrices.ExecuteDeleteAsync();
            await db.TripItems.ExecuteDeleteAsync();
            await db.Trips.ExecuteDeleteAsync();
            await db.ReceiptReadCalls.ExecuteDeleteAsync();
            await db.Products.ExecuteDeleteAsync();
            var by = await db.Users.Select(u => u.Id).FirstAsync();
            Product Make(string name, Guid? id = null) => new() { Id = id ?? Guid.NewGuid(), Name = name, AddedAt = DateTimeOffset.UtcNow, AddedByUserId = by };
            var milk = Make("Milk 2L");
            var bananas = Make("Bananas");
            var bread = Make("Bread");
            db.Products.AddRange(milk, bananas, bread);
            db.Products.AddRange(extra.Select(e => Make(e.Name, e.Id)));
            await db.SaveChangesAsync();
            return (milk.Id, bananas.Id, bread.Id);
        });
    }

    private static Task<HttpResponseMessage> ReadAsync(HttpClient client, string shop, byte[]? bytes = null, string mediaType = "image/png", string reader = "model")
    {
        var content = new ByteArrayContent(bytes ?? Photo);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return client.PostAsync($"/api/receipts/read?shop={shop}&reader={reader}", content);
    }

    private static Task ClearCallsAsync(BasketFactory factory) =>
        factory.WithDb(async db =>
        {
            db.ReceiptReadCalls.RemoveRange(db.ReceiptReadCalls);
            await db.SaveChangesAsync();
            return 0;
        });

    [Fact]
    public async Task With_a_key_the_model_reader_is_offered()
    {
        var (owner, _) = await _factory.OwnerAsync();

        var body = await owner.GetFromJsonAsync<JsonElement>("/api/receipts/readers");

        body.GetProperty("readers").EnumerateArray().Select(r => r.GetProperty("id").GetString()).Should().Equal("model");
    }

    [Fact]
    public async Task Without_a_key_no_reader_is_offered_and_a_read_is_refused_without_a_call()
    {
        await using var bare = new BasketFactory();
        var (owner, _) = await bare.OwnerAsync();

        var readers = await owner.GetFromJsonAsync<JsonElement>("/api/receipts/readers");
        var read = await ReadAsync(owner, "tesco");

        readers.GetProperty("readers").GetArrayLength().Should().Be(0);
        read.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task A_read_answers_the_lines_for_the_person_to_check_and_saves_nothing()
    {
        var (owner, _) = await _factory.OwnerAsync();
        await SeedShelfAsync(_factory);
        _factory.Model.Requests.Clear();

        var response = await ReadAsync(owner, "tesco");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("total").GetDecimal().Should().Be(8.65m);
        body.GetProperty("date").GetString().Should().Be("2026-12-12");
        body.GetProperty("lines").EnumerateArray().Select(l => (l.GetProperty("name").GetString(), l.GetProperty("quantity").GetDecimal(), l.GetProperty("price").GetDecimal()))
            .Should().Equal(
                ("TESCO WHOLE MILK 2L", 1m, 2.15m),
                ("BANANAS LOOSE", 0.74m, 1.11m),
                ("HOVIS GRANARY BREAD", 2m, 3.50m),
                ("BRENNANS PAN LOAF", 1m, 1.89m),
                ("BIRTHDAY CARD", 1m, 1.50m));
        (await _factory.WithDb(async db => (await db.Trips.CountAsync(), await db.TripItems.CountAsync(), await db.PaidPrices.CountAsync()))).Should().Be((0, 0, 0));
    }

    [Fact]
    public async Task The_photo_goes_to_the_model_named_and_keyed_and_no_word_of_the_receipt_is_kept_beyond_a_token_count()
    {
        var (owner, _) = await _factory.OwnerAsync();
        await SeedShelfAsync(_factory);
        _factory.Model.Requests.Clear();

        await ReadAsync(owner, "tesco");

        var request = _factory.Model.Requests.Should().ContainSingle().Subject;
        request.Uri!.AbsolutePath.Should().Be("/v1/messages");
        request.ApiKey.Should().Be("sk-test-not-a-real-key");
        request.Body.GetProperty("model").GetString().Should().Be("claude-haiku-5-5");
        request.Body.GetProperty("tool_choice").GetProperty("name").GetString().Should().Be("record_receipt");
        var image = request.Body.GetProperty("messages")[0].GetProperty("content")[0].GetProperty("source");
        image.GetProperty("media_type").GetString().Should().Be("image/png");
        Convert.FromBase64String(image.GetProperty("data").GetString()!).Should().Equal(Photo);

        var call = await _factory.WithDb(db => db.ReceiptReadCalls.AsNoTracking().SingleAsync());
        (call.Model, call.InputTokens, call.OutputTokens).Should().Be(("claude-haiku-5-5", 2310, 412));
    }

    [Fact]
    public async Task Card_numbers_and_lines_about_a_person_a_payment_or_the_shops_loyalty_card_never_reach_the_lines()
    {
        var (owner, _) = await _factory.OwnerAsync();
        await SeedShelfAsync(_factory);

        var body = await (await ReadAsync(owner, "tesco")).Content.ReadAsStringAsync();

        body.Should().NotContain("9012").And.NotContain("4444").And.NotContain("5391234567890").And.NotContain("O'BRIEN").And.NotContain("CLUBCARD");
    }

    [Fact]
    public async Task A_household_with_only_the_Ukrainian_pack_on_still_loses_the_cashier_line_of_an_English_receipt()
    {
        var (owner, _) = await _factory.OwnerAsync();
        await SeedShelfAsync(_factory);
        (await owner.PutAsJsonAsync("/api/household-settings", new { packs = new[] { "uk" } })).EnsureSuccessStatusCode();
        try
        {
            var body = await (await ReadAsync(owner, "tesco")).Content.ReadAsStringAsync();

            body.Should().NotContain("O'BRIEN");
        }
        finally
        {
            (await owner.PutAsJsonAsync("/api/household-settings", new { packs = new[] { "en" } })).EnsureSuccessStatusCode();
        }
    }

    [Fact]
    public async Task Saving_files_a_closed_trip_for_the_shop_and_day_with_matched_lines_last_paid_prices_and_the_rest_as_text()
    {
        var (owner, _) = await _factory.OwnerAsync();
        var (milk, bananas, bread) = await SeedShelfAsync(_factory);

        var response = await owner.PostAsJsonAsync("/api/receipts", new
        {
            shop = "tesco",
            date = "2026-12-12",
            total = 8.65m,
            lines = new object[]
            {
                new { name = "TESCO WHOLE MILK 2L", quantity = 1m, price = 2.15m },
                new { name = "BANANAS LOOSE", quantity = 0.74m, price = 1.11m },
                new { name = "HOVIS GRANARY BREAD", quantity = 2m, price = 3.50m },
                new { name = "BRENNANS PAN LOAF", quantity = 1m, price = 1.89m },
            },
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var trip = await response.Content.ReadFromJsonAsync<JsonElement>();
        trip.GetProperty("source").GetString().Should().Be("receipt_photo");
        trip.GetProperty("total").GetDecimal().Should().Be(8.65m);
        trip.GetProperty("closedAt").GetDateTimeOffset().Date.Should().Be(new DateTime(2026, 12, 12));
        var items = trip.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("text").GetString()!);
        items["TESCO WHOLE MILK 2L"].GetProperty("productId").GetGuid().Should().Be(milk);
        items["BANANAS LOOSE"].GetProperty("productId").GetGuid().Should().Be(bananas);
        items["HOVIS GRANARY BREAD"].GetProperty("productId").GetGuid().Should().Be(bread);
        items["BRENNANS PAN LOAF"].GetProperty("productId").ValueKind.Should().Be(JsonValueKind.Null, "a pan loaf is a bread but the word bread is not in it, so the line stays text");
        items.Values.Select(i => i.GetProperty("store").GetString()).Should().OnlyContain(s => s == "tesco");
        items["HOVIS GRANARY BREAD"].GetProperty("price").GetDecimal().Should().Be(3.50m);

        var paid = await _factory.WithDb(db => db.PaidPrices.AsNoTracking().ToListAsync());
        paid.Select(p => (p.ProductId, p.Store, p.PaidOn, p.Price, p.IsWeight)).Should().BeEquivalentTo(new (Guid, Store, DateOnly, decimal, bool?)[]
        {
            (milk, Store.Tesco, new DateOnly(2026, 12, 12), 2.15m, false),
            (bananas, Store.Tesco, new DateOnly(2026, 12, 12), 1.50m, true),
            (bread, Store.Tesco, new DateOnly(2026, 12, 12), 1.75m, false),
        });
        (await owner.GetFromJsonAsync<JsonElement>("/api/trips")).GetProperty("trips").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task Two_products_that_fit_a_line_equally_leave_it_as_text()
    {
        var (owner, _) = await _factory.OwnerAsync();
        await SeedShelfAsync(_factory, ("Hovis Bread", Guid.NewGuid()), ("Granary Bread", Guid.NewGuid()));

        var trip = await (await owner.PostAsJsonAsync("/api/receipts", new
        {
            shop = "dunnes",
            lines = new[] { new { name = "HOVIS GRANARY BREAD", quantity = 1m, price = 1.99m } },
        })).Content.ReadFromJsonAsync<JsonElement>();

        trip.GetProperty("items")[0].GetProperty("productId").ValueKind.Should().Be(JsonValueKind.Null);
        (await _factory.WithDb(db => db.PaidPrices.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task A_total_left_out_is_the_sum_of_the_lines()
    {
        var (owner, _) = await _factory.OwnerAsync();
        await SeedShelfAsync(_factory);

        var trip = await (await owner.PostAsJsonAsync("/api/receipts", new
        {
            shop = "aldi",
            lines = new[] { new { name = "Milk 2L", quantity = 1m, price = 1.29m }, new { name = "Eggs", quantity = 1m, price = 2.49m } },
        })).Content.ReadFromJsonAsync<JsonElement>();

        trip.GetProperty("total").GetDecimal().Should().Be(3.78m);
    }

    [Fact]
    public async Task A_name_the_person_typed_with_a_card_number_is_stored_without_it()
    {
        var (owner, _) = await _factory.OwnerAsync();
        await SeedShelfAsync(_factory);

        var trip = await (await owner.PostAsJsonAsync("/api/receipts", new
        {
            shop = "centra",
            lines = new[] { new { name = "Birthday card 4444 3333 2222 1111", quantity = 1m, price = 3m } },
        })).Content.ReadFromJsonAsync<JsonElement>();

        trip.GetProperty("items")[0].GetProperty("text").GetString().Should().Be("Birthday card");
        (await _factory.WithDb(db => db.TripItems.Select(i => i.Text).ToListAsync())).Should().OnlyContain(t => !t.Contains("4444"));
    }

    [Fact]
    public async Task A_second_receipt_the_same_day_replaces_the_day_s_last_paid_price_and_a_lidl_one_reaches_the_products_list()
    {
        var (owner, _) = await _factory.OwnerAsync();
        var (milk, _, _) = await SeedShelfAsync(_factory);
        object Receipt(decimal price) => new { shop = "lidl", date = "2026-12-12", lines = new[] { new { name = "Milk 2L", quantity = 1m, price } } };

        await owner.PostAsJsonAsync("/api/receipts", Receipt(1.29m));
        await owner.PostAsJsonAsync("/api/receipts", Receipt(1.35m));

        (await _factory.WithDb(db => db.PaidPrices.AsNoTracking().Where(p => p.ProductId == milk).Select(p => p.Price).ToListAsync())).Should().Equal(1.35m);
        var products = await owner.GetFromJsonAsync<JsonElement>("/api/products");
        var lidl = products.GetProperty("products").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == milk)
            .GetProperty("stores").EnumerateArray().Single(s => s.GetProperty("store").GetString() == "lidl");
        lidl.GetProperty("lastPaid").GetProperty("price").GetDecimal().Should().Be(1.35m);
    }

    [Theory]
    [InlineData("nowhere", "2026-12-12", 1.5, 1, 400)]
    [InlineData("tesco", "2999-01-01", 1.5, 1, 400)]
    [InlineData("tesco", "12/12/2026", 1.5, 1, 400)]
    [InlineData("tesco", "2026-12-12", 0, 1, 400)]
    [InlineData("tesco", "2026-12-12", 1.5, 0, 400)]
    public async Task A_receipt_with_an_unknown_shop_a_future_or_unreadable_date_or_a_line_without_a_price_is_refused(string shop, string date, double price, double quantity, int status)
    {
        var (owner, _) = await _factory.OwnerAsync();
        await SeedShelfAsync(_factory);

        var response = await owner.PostAsJsonAsync("/api/receipts", new { shop, date, lines = new[] { new { name = "Milk", quantity, price } } });

        ((int)response.StatusCode).Should().Be(status);
        (await _factory.WithDb(db => db.Trips.CountAsync())).Should().Be(0);
    }

    [Fact]
    public async Task A_receipt_with_no_lines_is_refused()
    {
        var (owner, _) = await _factory.OwnerAsync();

        var response = await owner.PostAsJsonAsync("/api/receipts", new { shop = "tesco", lines = Array.Empty<object>() });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_shop_turned_off_in_My_shops_takes_no_receipt()
    {
        var (owner, _) = await _factory.OwnerAsync();
        await SeedShelfAsync(_factory);
        await owner.PutAsJsonAsync("/api/household-settings", new { shops = new[] { "lidl", "aldi" } });
        try
        {
            var read = await ReadAsync(owner, "tesco");
            var save = await owner.PostAsJsonAsync("/api/receipts", new { shop = "tesco", lines = new[] { new { name = "Milk", quantity = 1m, price = 1m } } });

            read.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            save.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
        finally
        {
            await owner.PutAsJsonAsync("/api/household-settings", new { shops = Stores.All.Select(s => s.Slug()) });
        }
    }

    [Fact]
    public async Task A_photo_that_is_not_an_image_or_is_too_large_is_refused_before_the_model()
    {
        var (owner, _) = await _factory.OwnerAsync();
        _factory.Model.Requests.Clear();

        var text = await ReadAsync(owner, "tesco", mediaType: "text/plain");
        var large = await ReadAsync(owner, "tesco", new byte[5 * 1024 * 1024 + 1]);
        var empty = await ReadAsync(owner, "tesco", []);

        text.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
        large.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        empty.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _factory.Model.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_model_failure_answers_a_bad_gateway_and_saves_nothing()
    {
        var (owner, _) = await _factory.OwnerAsync();
        await SeedShelfAsync(_factory);
        _factory.Model.Fail = HttpStatusCode.InternalServerError;
        try
        {
            var response = await ReadAsync(owner, "tesco");

            response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
            (await _factory.WithDb(db => db.Trips.CountAsync())).Should().Be(0);
        }
        finally
        {
            _factory.Model.Fail = null;
        }
    }

    [Fact]
    public async Task A_read_the_model_failed_still_counts_toward_the_daily_cap()
    {
        var (owner, _) = await _capped.OwnerAsync();
        await SeedShelfAsync(_capped);
        await ClearCallsAsync(_capped);
        _capped.Model.Fail = HttpStatusCode.InternalServerError;
        try
        {
            var failed = await ReadAsync(owner, "tesco");

            failed.StatusCode.Should().Be(HttpStatusCode.BadGateway);
            (await _capped.WithDb(db => db.ReceiptReadCalls.CountAsync())).Should().Be(1);
        }
        finally
        {
            _capped.Model.Fail = null;
        }
    }

    [Fact]
    public async Task Past_the_daily_cap_a_read_is_refused_without_reaching_the_model()
    {
        var (owner, _) = await _capped.OwnerAsync();
        await SeedShelfAsync(_capped);
        await ClearCallsAsync(_capped);
        _capped.Model.Requests.Clear();

        var first = await ReadAsync(owner, "tesco");
        var second = await ReadAsync(owner, "tesco");
        var third = await ReadAsync(owner, "tesco");

        (first.StatusCode, second.StatusCode, third.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests));
        _capped.Model.Requests.Should().HaveCount(2);
    }
}
