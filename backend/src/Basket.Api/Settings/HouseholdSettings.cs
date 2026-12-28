using Basket.Api.Auth;
using Basket.Api.Data;
using Basket.Api.Language;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Settings;

public sealed record PackResponse(string Id, string Name, bool Enabled);

/// <summary>The household settings: the region (from configuration until the region setting lands) and every language pack shipped, on or off.</summary>
public sealed record HouseholdSettingsResponse(string Region, string RegionName, IReadOnlyList<PackResponse> Packs);

public sealed record UpdateHouseholdSettingsRequest(IReadOnlyList<string>? Packs);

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
        var ids = stored is null ? LanguagePacks.All.Where(p => p.Default).Select(p => p.Id) : stored.Split(',', StringSplitOptions.RemoveEmptyEntries);
        return ids.Select(LanguagePacks.Find).OfType<LanguagePack>().ToList();
    }

    private static async Task<HouseholdSettingsResponse> ReadAsync(AppDbContext db, IConfiguration config, CancellationToken ct)
    {
        var on = (await EnabledPacksAsync(db, ct)).Select(p => p.Id).ToHashSet();
        var packs = LanguagePacks.All.OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => new PackResponse(p.Id, p.Name, on.Contains(p.Id))).ToList();
        // The region is configuration until the region setting replaces it; the core holds no country.
        return new HouseholdSettingsResponse(config["Household:Region:Id"] ?? string.Empty, config["Household:Region:Name"] ?? string.Empty, packs);
    }

    private static async Task<IResult> Get(AppDbContext db, IConfiguration config, CancellationToken ct) => Results.Ok(await ReadAsync(db, config, ct));

    private static async Task<IResult> Put(UpdateHouseholdSettingsRequest request, AppDbContext db, IConfiguration config, TimeProvider clock, CancellationToken ct)
    {
        if (request.Packs is null)
        {
            return Results.Json(new { error = "packs_required", message = "Say which language packs are on." }, statusCode: 400);
        }

        var unknown = request.Packs.FirstOrDefault(id => LanguagePacks.Find(id) is null);
        if (unknown is not null)
        {
            return Results.Json(new { error = "pack_unknown", message = $"basket has no language pack “{unknown}”." }, statusCode: 400);
        }

        var packs = string.Join(',', request.Packs.Distinct());
        var now = clock.GetUtcNow();
        var changed = await db.HouseholdSettings
            .Where(s => s.Id == HouseholdSetting.SingleId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Packs, packs).SetProperty(x => x.UpdatedAt, now), ct);
        if (changed == 0)
        {
            db.HouseholdSettings.Add(new HouseholdSetting { Packs = packs, UpdatedAt = now });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (Lists.ListEndpoints.IsUniqueViolation(ex))
            {
                // Two first saves met on the primary key; the loser writes over the winner's row.
                db.ChangeTracker.Clear();
                await db.HouseholdSettings.ExecuteUpdateAsync(s => s.SetProperty(x => x.Packs, packs).SetProperty(x => x.UpdatedAt, now), ct);
            }
        }

        return Results.Ok(await ReadAsync(db, config, ct));
    }
}
