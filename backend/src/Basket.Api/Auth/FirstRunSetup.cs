using Basket.Api.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Auth;

/// <summary>
/// Startup work: applies the database migrations and makes sure the roles exist. It creates no account. People get in only
/// through the org sign-in, so the first owner is an account whose org login is linked (see docs/decisions.md).
/// </summary>
public sealed class FirstRunSetup(IServiceScopeFactory scopes) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync(ct);

        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<AppRole>>();
        foreach (var role in Roles.All)
        {
            if (!await roles.RoleExistsAsync(role))
            {
                (await roles.CreateAsync(new AppRole(role))).ThrowIfFailed($"create role {role}");
            }
        }
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}

internal static class IdentityResultExtensions
{
    public static void ThrowIfFailed(this IdentityResult result, string action)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"Could not {action}: {string.Join("; ", result.Errors.Select(e => e.Description))}");
        }
    }
}
