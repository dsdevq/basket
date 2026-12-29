using Basket.Api.Data;
using Basket.Api.Language;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Prices;

/// <summary>
/// Saved names and turned-down pairs are compared by <see cref="TextFold.Key"/>. Rows saved under an older key (lower case only, or
/// punctuation kept) would be missed, so start-up folds each stored key again. It is idempotent: a key already folded does not change.
/// </summary>
public sealed class AliasKeys(IServiceScopeFactory scopes) : IHostedService
{
    /// <summary>Runs after <c>FirstRunSetup</c> has migrated: hosted services start in the order they are added.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        await RekeyAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), ct);
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    public static async Task RekeyAsync(AppDbContext db, CancellationToken ct)
    {
        var aliases = await db.ProductAliases.ToListAsync(ct);
        var taken = aliases.Select(a => a.NormalizedText).ToHashSet();
        foreach (var alias in aliases)
        {
            var key = ProductAliases.Normalize(alias.Text);
            if (key.Length > 0 && key != alias.NormalizedText && taken.Add(key))
            {
                taken.Remove(alias.NormalizedText);
                alias.NormalizedText = key;
            }
        }

        // A rejection keeps only its key, so the stored key is folded; two rows meeting on one key are one answer.
        var rejections = await db.AliasRejections.ToListAsync(ct);
        var seen = rejections.Select(r => (r.NormalizedText, r.ProductId)).ToHashSet();
        foreach (var rejection in rejections)
        {
            var key = TextFold.Key(rejection.NormalizedText);
            if (key == rejection.NormalizedText)
            {
                continue;
            }

            if (key.Length > 0 && seen.Add((key, rejection.ProductId)))
            {
                seen.Remove((rejection.NormalizedText, rejection.ProductId));
                rejection.NormalizedText = key;
            }
            else
            {
                db.AliasRejections.Remove(rejection);
            }
        }

        await db.SaveChangesAsync(ct);
    }
}
