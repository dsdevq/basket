using Basket.Api.Auth;
using Basket.Api.Data;
using Basket.Api.Language;
using Basket.Api.Prices;
using Basket.Api.Regions;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Settings;

public sealed record PackResponse(string Id, string Name, bool Enabled);

public sealed record ShopSettingResponse(string Slug, string Name, bool Enabled);

/// <summary>The household settings: every language pack shipped and every shop the region offers, each on or off. The region is the region plugin's, read from <c>GET /api/region</c>.</summary>
public sealed record HouseholdSettingsResponse(IReadOnlyList<PackResponse> Packs, IReadOnlyList<ShopSettingResponse> Shops);

/// <summary>Either part may be left out; a part that is sent replaces what was chosen for it.</summary>
public sealed record UpdateHouseholdSettingsRequest(IReadOnlyList<string>? Packs, IReadOnlyList<string>? Shops = null);

/// <summary><c>GET</c> and <c>PUT /api/household-settings</c>, for the owner like the rest of the Workspace settings; there is one household.</summary>
public static class HouseholdSettings
{
    public static void MapHouseholdSettingsEndpoints(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/household-settings").RequireAuthorization(Policies.Owner);
        group.MapGet("/", Get);
        group.MapPut("/", Put);
    }

    /// <summary>The packs that are on. A household that never chose has the packs that declare themselves on by default.</summary>
    public static async Task<IReadOnlyList<LanguagePack>> EnabledPacksAsync(AppDbContext db, CancellationToken ct)
    {
        var stored = await db.HouseholdSettings.AsNoTracking().Select(s => s.Packs).SingleOrDefaultAsync(ct);
        return PackIds(stored).Select(LanguagePacks.Find).OfType<LanguagePack>().ToList();
    }

    /// <summary>
    /// The shops the household uses, in the region's order. A household that never chose has every shop the region offers, so a shop
    /// a later version adds is on until the household turns it off.
    /// </summary>
    public static async Task<IReadOnlyList<Store>> ChosenShopsAsync(AppDbContext db, CancellationToken ct)
    {
        var stored = await db.HouseholdSettings.AsNoTracking().Select(s => s.Shops).SingleOrDefaultAsync(ct);
        var all = Stores.All;
        if (stored is null)
        {
            return all;
        }

        var slugs = stored.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        return all.Where(s => slugs.Contains(s.Slug())).ToList();
    }

    private static IEnumerable<string> PackIds(string? stored) =>
        stored is null ? LanguagePacks.All.Where(p => p.Default).Select(p => p.Id) : stored.Split(',', StringSplitOptions.RemoveEmptyEntries);

    private static async Task<HouseholdSettingsResponse> ReadAsync(AppDbContext db, CancellationToken ct)
    {
        var on = (await EnabledPacksAsync(db, ct)).Select(p => p.Id).ToHashSet();
        var packs = LanguagePacks.All.OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => new PackResponse(p.Id, p.Name, on.Contains(p.Id))).ToList();
        var chosen = (await ChosenShopsAsync(db, ct)).ToHashSet();
        var shops = RegionRegistry.Active.Shops.Select(s => new ShopSettingResponse(s.Store.Slug(), s.DisplayName, chosen.Contains(s.Store))).ToList();
        return new HouseholdSettingsResponse(packs, shops);
    }

    private static async Task<IResult> Get(AppDbContext db, CancellationToken ct) => Results.Ok(await ReadAsync(db, ct));

    private static async Task<IResult> Put(UpdateHouseholdSettingsRequest request, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (request.Packs is null && request.Shops is null)
        {
            return Results.Json(new { error = "settings_required", message = "Say which language packs or which shops are on." }, statusCode: 400);
        }

        if (request.Packs?.FirstOrDefault(id => LanguagePacks.Find(id) is null) is { } unknown)
        {
            return Results.Json(new { error = "pack_unknown", message = $"basket has no language pack “{unknown}”." }, statusCode: 400);
        }

        if (request.Shops?.FirstOrDefault(slug => !Stores.TryParse(slug, out _)) is { } unknownShop)
        {
            return Results.Json(new { error = "shop_unknown", message = $"This region has no shop “{unknownShop}”." }, statusCode: 400);
        }

        var packs = request.Packs is null ? null : string.Join(',', request.Packs.Distinct());
        var shops = request.Shops is null ? null : string.Join(',', request.Shops.Select(s => s.ToLowerInvariant()).Distinct());
        var now = clock.GetUtcNow();

        var existing = await db.HouseholdSettings.SingleOrDefaultAsync(s => s.Id == HouseholdSetting.SingleId, ct);
        if (existing is not null)
        {
            await ApplyAsync(db, packs, shops, now, ct);
            return Results.Ok(await ReadAsync(db, ct));
        }

        // A first save for one part keeps the other at what a household that never chose has: the default packs, every shop.
        db.HouseholdSettings.Add(new HouseholdSetting
        {
            Packs = packs ?? string.Join(',', PackIds(null)),
            Shops = shops,
            UpdatedAt = now,
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (Lists.ListEndpoints.IsUniqueViolation(ex))
        {
            // Two first saves met on the primary key; the loser writes over the winner's row.
            db.ChangeTracker.Clear();
            await ApplyAsync(db, packs, shops, now, ct);
        }

        return Results.Ok(await ReadAsync(db, ct));
    }

    private static async Task ApplyAsync(AppDbContext db, string? packs, string? shops, DateTimeOffset now, CancellationToken ct)
    {
        var rows = db.HouseholdSettings.Where(s => s.Id == HouseholdSetting.SingleId);
        if (packs is not null)
        {
            await rows.ExecuteUpdateAsync(s => s.SetProperty(x => x.Packs, packs).SetProperty(x => x.UpdatedAt, now), ct);
        }

        if (shops is not null)
        {
            await rows.ExecuteUpdateAsync(s => s.SetProperty(x => x.Shops, shops).SetProperty(x => x.UpdatedAt, now), ct);
        }
    }
}
