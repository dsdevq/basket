using System.Security.Claims;
using Basket.Api.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace Basket.Api.Auth;

public sealed record SessionUser(Guid Id, string DisplayName, string Role, string? Email = null);

/// <param name="Authenticated">Whether the request carries a valid session.</param>
/// <param name="User">Who the session is for.</param>
public sealed record SessionResponse(bool Authenticated, SessionUser? User);

public sealed record MemberResponse(Guid Id, string DisplayName, string Role, DateTimeOffset CreatedAt);

public static class AuthEndpoints
{
    public const string AuthLimiter = "auth";

    public static void MapAuthEndpoints(this IEndpointRouteBuilder api)
    {
        api.MapGet("/session", Session).AllowAnonymous();

        // The org sign-in is the only way in: these answer 404 while its provider path is not configured.
        var auth = api.MapGroup("/auth").AllowAnonymous().RequireRateLimiting(AuthLimiter);
        auth.MapOidcEndpoints();
        api.MapPost("/auth/sign-out", SignOut).RequireAuthorization();

        api.MapGet("/members", ListMembers).RequireAuthorization(Policies.Owner);
    }

    private static IResult Session(ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true)
        {
            return Results.Ok(new SessionResponse(false, null));
        }

        return Results.Ok(new SessionResponse(true, ToSessionUser(principal)));
    }

    internal static SessionUser ToSessionUser(ClaimsPrincipal principal) => new(
        Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!),
        principal.FindFirstValue(Policies.DisplayNameClaim) ?? string.Empty,
        principal.IsInRole(Roles.Owner) ? Roles.Owner : Roles.Member,
        principal.FindFirstValue(ClaimTypes.Email));

    private static async Task<IResult> SignOut(
        HttpContext http,
        SignInManager<AppUser> signIn,
        IOptions<OidcLoginOptions> oidc,
        IDataProtectionProvider protection,
        ILogger<ExternalLoginService> log)
    {
        await signIn.SignOutAsync();

        // A session that came from the org sign-in ends there too; otherwise the next sign-in would re-enter silently.
        var provider = await OidcEndpoints.EndProviderSessionAsync(http, oidc.Value, protection, log);
        return provider is null ? Results.NoContent() : Results.Ok(provider);
    }

    private static async Task<IResult> ListMembers(AppDbContext db, CancellationToken ct)
    {
        var members = await (
            from u in db.Users.AsNoTracking()
            join ur in db.UserRoles on u.Id equals ur.UserId
            join r in db.Roles on ur.RoleId equals r.Id
            orderby u.CreatedAt
            select new MemberResponse(u.Id, u.DisplayName, r.Name!, u.CreatedAt)).ToListAsync(ct);
        return Results.Ok(members);
    }
}

public static class Policies
{
    public const string Owner = "owner";
    public const string CatalogRead = "catalog-read";
    public const string CatalogAdd = "catalog-add";
    public const string DisplayNameClaim = "display_name";
}
