using Basket.Api.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Basket.Api.Auth;

/// <summary>What the org identity provider vouched for: the stable subject, the email it holds and whether it checked it, the name, and the app role.</summary>
public sealed record ExternalIdentity(string Subject, string? Email, bool EmailVerified, string? Name, bool HasAppRole);

/// <summary>The decision for one provider sign-in: the account to open a session for, or none (access denied).</summary>
public sealed record ExternalLoginResult(AppUser? User)
{
    public static ExternalLoginResult SignedIn(AppUser user) => new(user);

    public static ExternalLoginResult Denied { get; } = new(User: null);
}

/// <summary>
/// Turns a provider identity into a basket account. A linked subject signs in. Otherwise a verified email that matches exactly one
/// account links to it, while that account has no provider login yet. Otherwise holding the app role creates a Member, but only
/// while every usable account already has a provider login: while one has none, that account may be this very person's, so nothing
/// is created beside it. Anything else is refused. An unverified email never links and never creates, and an account already linked
/// to another subject is never taken over.
/// </summary>
public sealed class ExternalLoginService(
    AppDbContext db,
    UserManager<AppUser> users,
    TimeProvider clock,
    ILogger<ExternalLoginService> log)
{
    /// <param name="identity">What the provider vouched for.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<ExternalLoginResult> ResolveAsync(ExternalIdentity identity, CancellationToken ct)
    {
        var linked = await users.FindByLoginAsync(OidcLoginOptions.Scheme, identity.Subject);
        if (linked is not null)
        {
            await RememberEmailAsync(linked, identity);
            return await IsUsableAsync(linked) ? ExternalLoginResult.SignedIn(linked) : ExternalLoginResult.Denied;
        }

        var email = identity.Email?.Trim();
        if (!identity.EmailVerified || string.IsNullOrEmpty(email))
        {
            return ExternalLoginResult.Denied;
        }

        var normalized = users.NormalizeEmail(email);
        var matches = await db.Users.Where(u => u.NormalizedEmail == normalized).Take(2).ToListAsync(ct);
        if (matches.Count > 1)
        {
            // Two accounts claim the address: guessing which one is hers is how a sign-in lands in the wrong list.
            log.LogWarning("More than one basket account holds the verified email of sign-in subject {Subject}; refused", identity.Subject);
            return ExternalLoginResult.Denied;
        }

        if (matches.Count == 1)
        {
            var existing = matches[0];
            var already = await users.GetLoginsAsync(existing);
            if (already.Any(l => l.LoginProvider == OidcLoginOptions.Scheme) || !await IsUsableAsync(existing))
            {
                return ExternalLoginResult.Denied;
            }

            var linkedNow = await users.AddLoginAsync(existing, Login(identity));
            if (!linkedNow.Succeeded)
            {
                return ExternalLoginResult.Denied;
            }

            log.LogInformation("Linked account {UserId} to its identity provider login", existing.Id);
            return ExternalLoginResult.SignedIn(existing);
        }

        if (!identity.HasAppRole)
        {
            return ExternalLoginResult.Denied;
        }

        if (await HasAccountWithoutProviderLoginAsync(ct))
        {
            // A legacy account without a provider login may be this very person's, and no path links it any more: nothing is created beside it.
            log.LogInformation("Sign-in subject {Subject} matches no account while some account has no provider login; refused", identity.Subject);
            return ExternalLoginResult.Denied;
        }

        var created = await CreateMemberAsync(identity, email, ct);
        return created is null ? ExternalLoginResult.Denied : ExternalLoginResult.SignedIn(created);
    }

    private Task<bool> HasAccountWithoutProviderLoginAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db.Users.AnyAsync(
            u => !(u.LockoutEnabled && u.LockoutEnd > now)
                && !db.UserLogins.Any(l => l.UserId == u.Id && l.LoginProvider == OidcLoginOptions.Scheme),
            ct);
    }

    private async Task<AppUser?> CreateMemberAsync(ExternalIdentity identity, string email, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var user = new AppUser
        {
            Id = id,
            UserName = id.ToString("N"),
            Email = email,
            EmailConfirmed = true,
            DisplayName = UserNames.Clean(identity.Name) ?? UserNames.Clean(email.Split('@')[0]) ?? "Member",
            CreatedAt = clock.GetUtcNow(),
        };

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!(await users.CreateAsync(user)).Succeeded
            || !(await users.AddToRoleAsync(user, Roles.Member)).Succeeded
            || !(await users.AddLoginAsync(user, Login(identity))).Succeeded)
        {
            await tx.RollbackAsync(ct);
            return null;
        }

        await tx.CommitAsync(ct);
        log.LogInformation("Created member {UserId} from an identity provider login", id);
        return user;
    }

    /// <summary>A linked account without an email takes the provider's verified one, so the session can show it. It never replaces one.</summary>
    private async Task RememberEmailAsync(AppUser user, ExternalIdentity identity)
    {
        var email = identity.Email?.Trim();
        if (identity.EmailVerified && !string.IsNullOrEmpty(email) && string.IsNullOrEmpty(user.Email))
        {
            await users.SetEmailAsync(user, email);
        }
    }

    private async Task<bool> IsUsableAsync(AppUser user) => !await users.IsLockedOutAsync(user);

    private static UserLoginInfo Login(ExternalIdentity identity) =>
        new(OidcLoginOptions.Scheme, identity.Subject, OidcLoginOptions.Scheme);
}
