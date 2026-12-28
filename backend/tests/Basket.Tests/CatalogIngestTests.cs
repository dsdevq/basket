using Basket.Api.Data;
using Basket.Api.Prices;
using Basket.Api.Prices.Catalog;
using Basket.Tests.Support;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Basket.Tests;

/// <summary>
/// The sweep logic that closes a shop's catalog (<see cref="CatalogIngest"/>): the guard that stops a half-failed sweep delisting
/// a shop, a lying count, a blocked sweep row, a sweep never touching another shop's products, the first-sweep run row, health
/// showing a blocked shop as stale, and the discontinued count. Driven straight through the services with Lidl readings (and one
/// Aldi product for the shop-scope rule); the HTTP doors that once posted these sweeps are gone. Synthetic products only.
/// </summary>
public sealed class CatalogIngestTests : IClassFixture<BasketFactory>
{
    private readonly BasketFactory _factory;

    public CatalogIngestTests(BasketFactory factory) => _factory = factory;

    /// <summary>A Lidl reading numbered <paramref name="n"/>, built the way the nightly Lidl sweep builds one.</summary>
    private static CatalogReading Lidl(int n)
    {
        var id = $"1121{n:D4}";
        CatalogReading.TryCreate(Store.Lidl, new CatalogItem(id, $"https://www.lidl.ie/p/aubergine/p{id}", $"Aubergine {n}", Price: 0.99m), out var reading, out var reason)
            .Should().BeTrue(reason);
        return reading!;
    }

    /// <summary>One Aldi product, the Grated Mozzarella of the Aldi fixtures, for the rule that a Lidl sweep never touches it.</summary>
    private static CatalogReading Aldi()
    {
        CatalogReading.TryCreate(
            Store.Aldi,
            new CatalogItem("000000000000900101", "https://www.aldi.ie/product/greenfield-grated-mozzarella-000000000000900101", "Grated Mozzarella", Price: 1.49m),
            out var reading,
            out var reason).Should().BeTrue(reason);
        return reading!;
    }

    private async Task CleanAsync() =>
        await _factory.WithDb(async db =>
        {
            await db.StoreProducts.ExecuteDeleteAsync();
            await db.PricePullRuns.ExecuteDeleteAsync();
            return 0;
        });

    private async Task<CatalogRecordResult> RecordAsync(Store store, DateTimeOffset at, params CatalogReading[] readings) =>
        await _factory.WithDb(async db =>
        {
            var result = await new CatalogRecorder(db, new PriceRecorder(db)).RecordAsync(store, readings, at, CancellationToken.None);
            await db.SaveChangesAsync();
            return result;
        });

    private Task<CatalogCompleteResponse> CompleteAsync(int seen, DateTimeOffset startedAt) =>
        _factory.WithDb(db => new CatalogIngest(db, _factory.Clock).CompleteAsync(Store.Lidl, seen, startedAt, CancellationToken.None));

    /// <summary>A first sweep of <paramref name="count"/> Lidl products that closes at once; returns the clock an hour later.</summary>
    private async Task<DateTimeOffset> FirstSweepAsync(int count)
    {
        var started = _factory.Clock.GetUtcNow();
        await RecordAsync(Store.Lidl, started, Enumerable.Range(0, count).Select(Lidl).ToArray());
        (await CompleteAsync(count, started)).Store.Should().Be("lidl");
        _factory.Clock.Advance(TimeSpan.FromHours(1));
        return _factory.Clock.GetUtcNow();
    }

    [Fact]
    public async Task The_first_sweep_closes_with_a_run_and_discontinues_nothing()
    {
        // A shop's first sweep, run by the server, records one Ok sweep row and delists nothing.
        await CleanAsync();
        var started = _factory.Clock.GetUtcNow();
        await RecordAsync(Store.Lidl, started, Lidl(1), Lidl(2));

        var close = await CompleteAsync(2, started);

        close.Discontinued.Should().Be(0);
        close.Guarded.Should().BeFalse();
        close.Outcome.Should().Be("Ok");
        var run = await _factory.WithDb(db => db.PricePullRuns.SingleAsync());
        (run.Store, run.Outcome, run.Listings, run.Read).Should().Be((Store.Lidl, PullOutcome.Ok, 2, 2));
        run.Kind.Should().Be(RunKind.Sweep);
        run.StartedAt.Should().BeCloseTo(started, TimeSpan.FromMilliseconds(1));
        run.Message.Should().BeNull();
    }

    [Fact]
    public async Task A_sweep_that_saw_nearly_everything_marks_the_unseen_products_discontinued()
    {
        // A sweep that clears the 90 percent guard delists the one product it did not list, and only that one.
        await CleanAsync();
        var started = await FirstSweepAsync(10);
        await RecordAsync(Store.Lidl, _factory.Clock.GetUtcNow(), Enumerable.Range(0, 9).Select(Lidl).ToArray());

        var close = await CompleteAsync(9, started);

        close.Discontinued.Should().Be(1);
        close.PreviousLive.Should().Be(10);
        close.Guarded.Should().BeFalse();
        await _factory.WithDb(async db =>
        {
            (await db.StoreProducts.Where(p => p.DiscontinuedAt != null).Select(p => p.ExternalId).SingleAsync()).Should().Be("11210009");
            var run = await db.PricePullRuns.OrderByDescending(r => r.FinishedAt).FirstAsync();
            (run.Outcome, run.Listings, run.Read).Should().Be((PullOutcome.Ok, 9, 9));
            run.Message.Should().Contain("1 products");
            return 0;
        });
    }

    [Fact]
    public async Task A_half_failed_sweep_marks_nothing_discontinued_and_says_so_in_its_run()
    {
        // The guard. A sweep that saw 8 of the 10 known Lidl products (under 90 percent) must not delist the other 2.
        await CleanAsync();
        var started = await FirstSweepAsync(10);
        await RecordAsync(Store.Lidl, _factory.Clock.GetUtcNow(), Enumerable.Range(0, 8).Select(Lidl).ToArray());

        var close = await CompleteAsync(8, started);

        close.Guarded.Should().BeTrue();
        close.Discontinued.Should().Be(0);
        close.Outcome.Should().Be("Partial");
        await _factory.WithDb(async db =>
        {
            (await db.StoreProducts.CountAsync(p => p.DiscontinuedAt != null)).Should().Be(0);
            var run = await db.PricePullRuns.OrderByDescending(r => r.FinishedAt).FirstAsync();
            run.Outcome.Should().Be(PullOutcome.Partial);
            run.Message.Should().Contain("8 of the 10").And.Contain("nothing was marked discontinued");
            return 0;
        });
    }

    [Fact]
    public async Task A_sweep_that_saw_nothing_is_a_failed_run_and_delists_nothing()
    {
        await CleanAsync();
        var started = await FirstSweepAsync(5);

        var close = await CompleteAsync(0, started);

        close.Outcome.Should().Be("Failed");
        (await _factory.WithDb(db => db.StoreProducts.CountAsync(p => p.DiscontinuedAt != null))).Should().Be(0);
    }

    [Fact]
    public async Task A_first_sweep_that_listed_nothing_is_a_failed_run()
    {
        await CleanAsync();
        var started = _factory.Clock.GetUtcNow();

        var close = await CompleteAsync(0, started);

        close.Outcome.Should().Be("Failed");
        close.Guarded.Should().BeTrue();
        var run = await _factory.WithDb(db => db.PricePullRuns.SingleAsync());
        (run.Outcome, run.Listings, run.Read).Should().Be((PullOutcome.Failed, 0, 0));
        run.Message.Should().Contain("listed 0 products");
    }

    [Fact]
    public async Task A_sweep_of_a_shop_whose_products_were_all_discontinued_that_lists_nothing_is_a_failed_run()
    {
        await CleanAsync();
        var started = await FirstSweepAsync(2);
        await _factory.WithDb(async db =>
        {
            await db.StoreProducts.ExecuteUpdateAsync(s => s.SetProperty(p => p.DiscontinuedAt, started));
            return 0;
        });

        var close = await CompleteAsync(0, started);

        close.Outcome.Should().Be("Failed");
    }

    [Fact]
    public async Task One_item_rejected_out_of_a_thousand_known_still_passes_the_guard_and_delists_only_the_unseen_one()
    {
        // The reader counts 1000 but the server kept 999 of them (one refused as unusable). 999 of 1000 clears the guard,
        // so the one product the sweep did not list is delisted.
        await CleanAsync();
        var first = _factory.Clock.GetUtcNow();
        await RecordAsync(Store.Lidl, first, Enumerable.Range(0, 1000).Select(Lidl).ToArray());
        (await CompleteAsync(1000, first)).Outcome.Should().Be("Ok");
        _factory.Clock.Advance(TimeSpan.FromHours(1));
        var started = _factory.Clock.GetUtcNow();

        await RecordAsync(Store.Lidl, started, Enumerable.Range(0, 999).Select(Lidl).ToArray());
        var close = await CompleteAsync(1000, started);

        close.Guarded.Should().BeFalse();
        close.Outcome.Should().Be("Ok");
        close.Discontinued.Should().Be(1);
        (await _factory.WithDb(db => db.StoreProducts.Where(p => p.DiscontinuedAt != null).Select(p => p.ExternalId).SingleAsync())).Should().Be("11210999");
    }

    [Fact]
    public async Task A_first_sweep_whose_reader_counts_more_than_the_server_saw_is_not_recorded_as_healthy()
    {
        // A lying count. A reader that says it counted 50 when the server only kept 2 is a partial sweep, never an Ok one.
        await CleanAsync();
        var started = _factory.Clock.GetUtcNow();
        await RecordAsync(Store.Lidl, started, Lidl(1), Lidl(2));

        var close = await CompleteAsync(50, started);

        close.Guarded.Should().BeTrue();
        close.Outcome.Should().Be("Partial");
        var run = await _factory.WithDb(db => db.PricePullRuns.SingleAsync());
        (run.Outcome, run.Read).Should().Be((PullOutcome.Partial, 2));
        run.Message.Should().Contain("counted 50");
    }

    [Fact]
    public async Task A_reader_that_claims_more_than_it_posted_cannot_get_the_rest_delisted()
    {
        // A lying count against a known shop. The reader claims 10 but only 5 of the 10 known products were listed.
        await CleanAsync();
        var started = await FirstSweepAsync(10);
        await RecordAsync(Store.Lidl, _factory.Clock.GetUtcNow(), Enumerable.Range(0, 5).Select(Lidl).ToArray());

        var close = await CompleteAsync(10, started);

        close.Guarded.Should().BeTrue();
        (await _factory.WithDb(db => db.StoreProducts.CountAsync(p => p.DiscontinuedAt != null))).Should().Be(0);
    }

    [Fact]
    public async Task New_products_in_a_sweep_do_not_make_up_for_known_ones_it_missed()
    {
        // New products are not evidence that the known ones are still listed; 5 of 10 known is under the guard.
        await CleanAsync();
        var started = await FirstSweepAsync(10);
        await RecordAsync(Store.Lidl, _factory.Clock.GetUtcNow(), Enumerable.Range(100, 40).Select(Lidl).Concat(Enumerable.Range(0, 5).Select(Lidl)).ToArray());

        var close = await CompleteAsync(45, started);

        close.Guarded.Should().BeTrue();
        (await _factory.WithDb(db => db.StoreProducts.CountAsync(p => p.DiscontinuedAt != null))).Should().Be(0);
    }

    [Fact]
    public async Task A_sweep_never_touches_another_shops_products()
    {
        // A Lidl sweep that delists one Lidl product leaves an Aldi product, last seen before the sweep, still listed.
        await CleanAsync();
        var first = _factory.Clock.GetUtcNow();
        await RecordAsync(Store.Lidl, first, Enumerable.Range(0, 10).Select(Lidl).ToArray());
        await RecordAsync(Store.Aldi, first, Aldi());
        (await CompleteAsync(10, first)).Outcome.Should().Be("Ok");
        _factory.Clock.Advance(TimeSpan.FromHours(1));
        var started = _factory.Clock.GetUtcNow();
        await RecordAsync(Store.Lidl, started, Enumerable.Range(0, 9).Select(Lidl).ToArray());

        var close = await CompleteAsync(9, started);

        close.Discontinued.Should().Be(1);
        await _factory.WithDb(async db =>
        {
            (await db.StoreProducts.SingleAsync(p => p.Store == Store.Aldi)).DiscontinuedAt.Should().BeNull();
            (await db.StoreProducts.CountAsync(p => p.Store == Store.Lidl && p.DiscontinuedAt != null)).Should().Be(1);
            return 0;
        });
    }

    [Fact]
    public async Task Discontinued_products_do_not_count_toward_the_next_sweeps_known_total()
    {
        // Once a product is delisted it leaves the known total, so the next sweep is judged against the 9 still live.
        await CleanAsync();
        var second = await FirstSweepAsync(10);
        await RecordAsync(Store.Lidl, second, Enumerable.Range(0, 9).Select(Lidl).ToArray());
        await CompleteAsync(9, second);
        _factory.Clock.Advance(TimeSpan.FromHours(1));
        var third = _factory.Clock.GetUtcNow();
        await RecordAsync(Store.Lidl, third, Enumerable.Range(0, 9).Select(Lidl).ToArray());

        var close = await CompleteAsync(9, third);

        close.PreviousLive.Should().Be(9);
        close.Guarded.Should().BeFalse();
    }
}
