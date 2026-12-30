using System.Net.Http.Json;
using Basket.Api.Prices;
using Basket.Api.Prices.Promotions;
using Basket.Api.Prices.Sources;
using Basket.Tests.Support;
using FluentAssertions;

namespace Basket.Tests;

/// <summary>
/// The region is the one place a country is written down (the owner's generic-core rule, docs/decisions.md "Region"). Ireland is
/// the default, so every value here is read from its own definition, not retyped.
/// </summary>
public sealed class RegionTests : IClassFixture<BasketFactory>
{
    private readonly BasketFactory _factory;

    public RegionTests(BasketFactory factory) => _factory = factory;

    [Fact]
    public void Ireland_is_the_default_and_the_active_region()
    {
        RegionRegistry.Default.Should().BeSameAs(Ireland.Region);
        RegionRegistry.Active.Should().BeSameAs(Ireland.Region);
        Ireland.Region.MainShop.Should().Be(Store.Lidl);
        Ireland.Region.SecondShop.Should().Be(Store.Aldi);
        Stores.Listed.Should().Equal(Ireland.Region.Shops.Where(s => s.Has(ShopRoles.Reader)).Select(s => s.Store));
    }

    [Fact]
    public void An_unknown_region_id_stops_the_start_and_an_empty_one_means_the_default()
    {
        var unknown = () => RegionRegistry.Select("atlantis");

        unknown.Should().Throw<InvalidOperationException>().WithMessage("*atlantis*");
        RegionRegistry.Select(null).Should().BeSameAs(Ireland.Region);
    }

    [Theory]
    [InlineData("2026-07-01T23:30:00Z")]
    [InlineData("2026-12-01T23:30:00Z")]
    public void A_moment_belongs_to_the_day_in_the_regions_time_zone(string utc)
    {
        var moment = DateTimeOffset.Parse(utc);
        var local = moment.ToOffset(Ireland.Region.TimeZone.GetUtcOffset(moment));

        Ireland.Region.DayOf(moment).Should().Be(DateOnly.FromDateTime(local.DateTime));
    }

    [Fact]
    public void A_coupon_ending_at_the_regions_last_minute_ends_that_day_in_summer_and_in_winter()
    {
        foreach (var day in new[] { new DateOnly(2026, 7, 1), new DateOnly(2026, 12, 1) })
        {
            var end = Ireland.Region.StartOfDay(day.AddDays(1)).AddMinutes(-1);

            Ireland.Region.LastDayOver(end).Should().Be(day);
        }
    }

    [Fact]
    public void Money_is_in_the_regions_currency_and_a_whole_amount_loses_its_cents()
    {
        OfferCalculator.Money(4m).Should().Be(Ireland.Region.CurrencySymbol + "4");
        OfferCalculator.Money(4.5m).Should().Be(Ireland.Region.CurrencySymbol + "4.50");
    }

    [Fact]
    public void The_promo_wording_is_read_with_the_regions_currency_sign()
    {
        var sign = Ireland.Region.CurrencySymbol;

        PromoText.ParseMultiBuy($"2 for {sign}4")!.Total.Should().Be(4m);
        PromoText.ParseAmountOff($"{sign}1.50 off").Should().Be(1.5m);
    }

    [Fact]
    public void Each_reader_of_a_reader_shop_declares_the_region_it_serves()
    {
        IStorePriceSource[] readers = [new LidlPriceSource(null!, null!, null!), new AldiCatalogSource(null!, null!, null!, null!, null!, null!)];

        readers.Should().OnlyContain(r => r.Regions.Contains(Ireland.Id));
        readers.Select(r => r.Store).Should().BeEquivalentTo(Ireland.Region.ReaderShops.Select(s => s.Store));
    }

    [Fact]
    public async Task The_region_endpoint_gives_the_shop_names_and_currency_the_frontend_reads()
    {
        var (owner, _) = await _factory.OwnerAsync();

        var region = await owner.GetFromJsonAsync<RegionResponse>("/api/region");

        region.Should().NotBeNull();
        region!.Id.Should().Be(Ireland.Region.Id);
        region.TimeZone.Should().Be(Ireland.Region.TimeZoneId);
        region.Culture.Should().Be(Ireland.Region.Culture);
        region.CurrencyCode.Should().Be(Ireland.Region.CurrencyCode);
        region.CurrencySymbol.Should().Be(Ireland.Region.CurrencySymbol);
        region.MainShop.Should().Be(Ireland.Region.MainShop.Slug());
        region.SecondShop.Should().Be(Ireland.Region.SecondShop.Slug());
        region.Shops.Select(s => (s.Slug, s.Name, s.UrlExample)).Should().Equal(Ireland.Region.Shops.Select(s => (s.Store.Slug(), s.DisplayName, s.UrlExample)));
        region.Shops.Where(s => s.Roles.Contains("reader")).Select(s => s.Slug).Should().Equal("lidl", "aldi");
        region.Shops.Where(s => s.Roles.Contains("card")).Select(s => s.Slug).Should().Equal("lidl", "tesco", "dunnes", "centra", "polonez");
    }

    [Fact]
    public async Task The_region_endpoint_lists_only_the_shops_the_household_chose()
    {
        var (owner, _) = await _factory.OwnerAsync();
        await owner.PutAsJsonAsync("/api/household-settings", new { shops = new[] { "lidl", "aldi", "polonez" } });
        try
        {
            var region = await owner.GetFromJsonAsync<RegionResponse>("/api/region");

            region!.Shops.Select(s => s.Slug).Should().Equal("lidl", "aldi", "polonez");
        }
        finally
        {
            await owner.PutAsJsonAsync("/api/household-settings", new { shops = Stores.All.Select(s => s.Slug()) });
        }
    }
}
