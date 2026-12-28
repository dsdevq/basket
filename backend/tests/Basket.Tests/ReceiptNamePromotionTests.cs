using System.Net;
using System.Net.Http.Json;
using Basket.Api.Data;
using Basket.Api.LidlPlus;
using Basket.Api.Prices;
using Basket.Tests.Support;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static Basket.Tests.Support.FakeLidlPlusTickets;

namespace Basket.Tests;

/// <summary>
/// Receipt names becoming shelf products: a name is a product once it is on two trips, the earlier plain-text lines of that name are
/// linked to it, and the pass that linked them can be undone. The names are real Lidl receipt lines from the household's trips
/// (Diced Chicken Breast Fillets on 20 trips, Brown Onions 1Kg); Lidl is a script (<see cref="FakeLidlPlusTickets"/>).
/// </summary>
public sealed class ReceiptNamePromotionTests
{
    private const string Token = "A1B2C3D4E5F60718293A4B5C6D7E8F90-1"; // gitleaks:allow
    private const string Chicken = "Diced Chicken Breast Fillets";
    private const string Onions = "Brown Onions 1Kg";

    private static readonly DateTimeOffset Monday = new(2026, 12, 7, 18, 30, 0, TimeSpan.Zero);

    private static async Task ConnectedOwnerAsync(BasketFactory factory)
    {
        var (owner, _) = await factory.OwnerAsync();
        (await owner.PutAsJsonAsync("/api/lidl-plus/connection", new { refreshToken = Token })).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    private static async Task<ReceiptImportResult> PullAsync(BasketFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<LidlReceiptImport>().PullAsync(CancellationToken.None);
    }

    private static async Task<T> InScopeAsync<T>(BasketFactory factory, Func<ReceiptNamePromotion, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ReceiptNamePromotion>());
    }

    /// <summary>Trips already in the history, filed by earlier pulls: one plain-text line per name.</summary>
    private static Task SeedHistoryAsync(BasketFactory factory, DateTimeOffset firstDay, params string[][] trips) =>
        factory.WithDb(async db =>
        {
            for (var t = 0; t < trips.Length; t++)
            {
                var trip = new Trip { Id = Guid.NewGuid(), ClosedAt = firstDay.AddDays(t), Source = TripSources.LidlPlus, ExternalId = $"H-{firstDay:MMdd}-{t}-{trips[t].Length}-{trips[t][0]}" };
                db.Trips.Add(trip);
                db.TripItems.AddRange(trips[t].Select(n => new TripItem { Id = Guid.NewGuid(), TripId = trip.Id, Text = n, CheckedAt = trip.ClosedAt }));
            }

            await db.SaveChangesAsync();
            return 0;
        });

    [Fact]
    public async Task A_name_bought_once_stays_text_and_the_second_trip_makes_it_a_product_and_links_the_first_trips_line()
    {
        await using var factory = new BasketFactory();
        await ConnectedOwnerAsync(factory);
        factory.Receipts.Add(Receipt("R-1", Monday, 4.98m, Line(Chicken, 3.99m), Line(Onions, 0.99m)));

        var first = await PullAsync(factory);

        first.Products.Should().Be(0);
        (await factory.WithDb(db => db.Products.CountAsync())).Should().Be(0);

        factory.Receipts.Add(Receipt("R-2", Monday.AddDays(3), 3.89m, Line(Chicken.ToLowerInvariant(), 3.89m)));
        var second = await PullAsync(factory);

        second.Products.Should().Be(1);
        await factory.WithDb(async db =>
        {
            var product = await db.Products.AsNoTracking().SingleAsync();
            product.Name.Should().BeEquivalentTo(Chicken, "the two spellings are one name");
            var items = await db.TripItems.AsNoTracking().ToListAsync();
            items.Where(i => i.ProductId == product.Id).Should().HaveCount(2, "the line of each trip");
            items.Single(i => i.Text == Onions).ProductId.Should().BeNull("Brown Onions 1Kg is still on one trip");
            items.Where(i => i.ProductId != null).Should().OnlyContain(i => i.Store == Store.Lidl);
            (await db.ReceiptLinkedLines.CountAsync()).Should().Be(2);
            (await db.PaidPrices.AsNoTracking().SingleAsync()).Price.Should().Be(3.89m, "the product starts with the price of its latest trip");
            return 0;
        });
    }

    [Fact]
    public async Task The_same_name_twice_on_one_trip_is_one_trip_and_makes_no_product()
    {
        await using var factory = new BasketFactory();
        await ConnectedOwnerAsync(factory);
        factory.Receipts.Add(Receipt("R-1", Monday, 7.98m, Line(Chicken, 3.99m), Line(Chicken, 3.99m)));

        (await PullAsync(factory)).Products.Should().Be(0);
    }

    [Fact]
    public async Task Names_bought_on_two_trips_before_the_first_pull_are_all_taken_up_and_the_limit_of_600_stops_the_last()
    {
        await using var factory = new BasketFactory();
        await ConnectedOwnerAsync(factory);
        await factory.WithDb(async db =>
        {
            var by = await db.Users.Select(u => u.Id).FirstAsync();
            db.Products.AddRange(Enumerable.Range(0, 598)
                .Select(n => new Product { Id = Guid.NewGuid(), Name = $"Shelf product {n}", AddedAt = DateTimeOffset.UtcNow, AddedByUserId = by }));
            await db.SaveChangesAsync();
            return 0;
        });
        // Chicken is on three trips, onions and rice on two: with room for two, chicken goes first and the tie is broken by name, so rice does and onions do not.
        await SeedHistoryAsync(factory, Monday.AddDays(-30), [Chicken, Onions, "Basmati Rice 1Kg"], [Chicken, Onions, "Basmati Rice 1Kg"], [Chicken]);

        var result = await PullAsync(factory);

        result.Products.Should().Be(2);
        await factory.WithDb(async db =>
        {
            (await db.Products.CountAsync()).Should().Be(600);
            (await db.Products.AsNoTracking().Select(p => p.Name).Where(n => !n.StartsWith("Shelf product")).ToListAsync())
                .Should().BeEquivalentTo(Chicken, "Basmati Rice 1Kg");
            (await db.TripItems.CountAsync(i => i.Text == Onions && i.ProductId == null)).Should().Be(2);
            return 0;
        });
    }

    [Fact]
    public async Task Undo_sets_exactly_the_lines_the_pass_linked_back_to_plain_text_takes_its_products_off_the_shelf_and_a_second_undo_does_nothing()
    {
        await using var factory = new BasketFactory();
        await ConnectedOwnerAsync(factory);
        await SeedHistoryAsync(factory, Monday.AddDays(-30), [Chicken, Onions], [Chicken], [Onions, "Basmati Rice 1Kg"]);
        var owner = await factory.WithDb(db => db.Users.Select(u => u.Id).FirstAsync());
        var run = await InScopeAsync(factory, p => p.PromoteAsync(owner, new Dictionary<string, List<PaidLine>>(), CancellationToken.None));
        run.Should().Be(new ReceiptLinkResult(run.RunId, 2, 4));
        // One of the pass's chicken lines was pointed at another product afterwards: the undo leaves it with that product.
        var repointed = await factory.WithDb(async db =>
        {
            var line = await db.TripItems.FirstAsync(i => i.Text == Chicken);
            var product = new Product { Id = Guid.NewGuid(), Name = "Chicken Thighs", AddedAt = DateTimeOffset.UtcNow, AddedByUserId = owner };
            db.Products.Add(product);
            line.ProductId = product.Id;
            await db.SaveChangesAsync();
            return (line.Id, product.Id);
        });

        var reset = await InScopeAsync(factory, p => p.UndoAsync(run.RunId!.Value, CancellationToken.None));

        reset.Should().Be(new ReceiptUndoResult(3, 2));
        await factory.WithDb(async db =>
        {
            (await db.TripItems.Where(i => i.ProductId != null).Select(i => i.Id).ToListAsync()).Should().Equal(repointed.Item1);
            (await db.TripItems.SingleAsync(i => i.Id == repointed.Item1)).ProductId.Should().Be(repointed.Item2);
            (await db.TripItems.CountAsync(i => i.Store != null)).Should().Be(1, "only the line the undo left alone keeps its shop");
            (await db.Products.Select(p => p.Name).ToListAsync()).Should().Equal(["Chicken Thighs"], "the two products the pass made are gone, the one added afterwards stays");
            (await db.ReceiptLinkedProducts.CountAsync()).Should().Be(0);
            (await db.ReceiptLinkedLines.CountAsync()).Should().Be(0);
            (await db.ReceiptLinkRuns.SingleAsync()).UndoneAt.Should().NotBeNull();
            return 0;
        });
        (await InScopeAsync(factory, p => p.UndoAsync(run.RunId!.Value, CancellationToken.None))).Should().Be(new ReceiptUndoResult(0, 0));
    }

    [Fact]
    public async Task After_the_first_pass_only_the_names_of_the_nights_receipts_are_looked_at_so_a_deleted_product_stays_deleted()
    {
        await using var factory = new BasketFactory();
        await ConnectedOwnerAsync(factory);
        await SeedHistoryAsync(factory, Monday.AddDays(-30), [Chicken], [Chicken]);
        (await PullAsync(factory)).Products.Should().Be(1);
        await factory.WithDb(async db =>
        {
            db.Products.RemoveRange(await db.Products.ToListAsync());
            await db.SaveChangesAsync();
            return 0;
        });

        factory.Receipts.Add(Receipt("R-1", Monday, 0.99m, Line(Onions, 0.99m)));
        (await PullAsync(factory)).Products.Should().Be(0, "the chicken is not on tonight's receipt");
        (await factory.WithDb(db => db.Products.CountAsync())).Should().Be(0);

        factory.Receipts.Add(Receipt("R-2", Monday.AddDays(1), 3.99m, Line(Chicken, 3.99m)));
        (await PullAsync(factory)).Products.Should().Be(1, "bought again, it is a product again");
    }

    [Fact]
    public async Task The_households_own_list_text_folded_into_receipt_trips_does_not_become_a_product()
    {
        await using var factory = new BasketFactory();
        await ConnectedOwnerAsync(factory);
        await factory.WithDb(async db =>
        {
            for (var t = 0; t < 2; t++)
            {
                var trip = new Trip { Id = Guid.NewGuid(), ClosedAt = Monday.AddDays(t), Source = TripSources.LidlPlus, ExternalId = $"F-{t}" };
                db.Trips.Add(trip);
                // A line ticked on the list that day and folded into the receipt's trip: the import sets its shop to Lidl.
                db.TripItems.Add(new TripItem { Id = Guid.NewGuid(), TripId = trip.Id, Text = "bread", CheckedAt = trip.ClosedAt, BoughtStore = Store.Lidl });
            }

            await db.SaveChangesAsync();
            return 0;
        });

        (await PullAsync(factory)).Products.Should().Be(0);
    }

    [Fact]
    public async Task A_name_scanned_twice_on_the_receipt_that_makes_it_a_product_starts_with_the_last_scans_price()
    {
        await using var factory = new BasketFactory();
        await ConnectedOwnerAsync(factory);
        factory.Receipts
            .Add(Receipt("R-1", Monday, 3.99m, Line(Chicken, 3.99m)))
            .Add(Receipt("R-2", Monday.AddHours(2), 8.18m, Line(Chicken, 3.99m), Line(Chicken, 4.19m)));

        await PullAsync(factory);

        (await factory.WithDb(db => db.PaidPrices.AsNoTracking().SingleAsync())).Price.Should().Be(4.19m);
    }

    [Fact]
    public async Task The_undo_command_resets_the_lines_of_the_run_it_is_given_and_says_how_many()
    {
        await using var factory = new BasketFactory();
        await ConnectedOwnerAsync(factory);
        await SeedHistoryAsync(factory, Monday.AddDays(-30), [Chicken], [Chicken]);
        await PullAsync(factory);
        var run = await factory.WithDb(db => db.ReceiptLinkRuns.Select(r => r.Id).SingleAsync());
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("Default"),
        }).Build();
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = await ReceiptNamePromotion.RunUndoAsync([run.ToString()], config, stdout, stderr);
        var bad = await ReceiptNamePromotion.RunUndoAsync(["not-an-id"], config, new StringWriter(), stderr);

        exit.Should().Be(0);
        stdout.ToString().Trim().Should().Be("2 lines reset, 1 products deleted");
        bad.Should().Be(1);
        stderr.ToString().Should().Contain("undo-receipt-links: ArgumentException");
        (await factory.WithDb(db => db.TripItems.CountAsync(i => i.ProductId != null))).Should().Be(0);
    }

    [Fact]
    public async Task A_product_made_from_a_weighed_line_starts_with_a_price_per_kilo()
    {
        await using var factory = new BasketFactory();
        await ConnectedOwnerAsync(factory);
        factory.Receipts
            .Add(Receipt("R-1", Monday, 1.03m, Weighed("Bananas", 0.612m, 1.69m)))
            .Add(Receipt("R-2", Monday.AddHours(2), 1.52m, Weighed("Bananas", 0.9m, 1.69m)));

        await PullAsync(factory);

        var paid = await factory.WithDb(db => db.PaidPrices.AsNoTracking().SingleAsync());
        paid.Price.Should().Be(1.69m);
        paid.IsWeight.Should().BeTrue("a weighed line's price is a kilo's, which the Plan compares per kilo");
    }
}
