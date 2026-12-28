using Basket.Api.Auth;
using Basket.Api.Data;
using Basket.Tests.Support;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Basket.Tests;

/// <summary>
/// How an account from before the org sign-in gets its provider login. Only a verified email that matches it links it, once; no
/// session links anything any more, and a person who matches nothing is refused rather than sent to a page to link first.
/// </summary>
public sealed class OidcLinkingTests(OidcBasketFactory factory) : OidcTestBase(factory), IClassFixture<OidcBasketFactory>
{
    private static ProviderPerson Person(string sub, string email, string? name = "Ana", params string[] roles) =>
        new(sub, email, true, name, roles);

    private Task<int> CountUsersAsync() => _factory.WithDb(db => db.Users.CountAsync());

    [Fact]
    public async Task A_verified_email_links_the_legacy_account_once_and_signs_in_as_it_with_its_own_data()
    {
        var email = $"{Unique()}@example.test";
        var legacy = await SeedAccountAsync(email, Roles.Member, "Legacy Ana");
        var bystander = await SeedAccountAsync(null, Roles.Member, "Bystander");
        var sub = "sub-" + Unique();
        var accounts = await CountUsersAsync();

        var browser = _factory.NewBrowser();
        var landed = await SignInAtProviderAsync(browser, Person(sub, email.ToUpperInvariant(), "Name At Provider"), "/list");

        landed.Headers.Location!.ToString().Should().Be(BasketFactory.Origin + "/list");
        SetsSession(landed).Should().BeTrue();
        var user = (await SessionAsync(browser)).GetProperty("user");
        user.GetProperty("id").GetGuid().Should().Be(legacy.Id);
        user.GetProperty("displayName").GetString().Should().Be("Legacy Ana");
        (await LoginsOfAsync(legacy.Id)).Should().ContainSingle(l => l.LoginProvider == "lifekit" && l.ProviderKey == sub);
        (await LoginsOfAsync(bystander.Id)).Should().BeEmpty();
        (await CountUsersAsync()).Should().Be(accounts);
    }

    [Fact]
    public async Task The_linked_subject_signs_in_to_the_same_account_later_without_any_email_match()
    {
        var email = $"{Unique()}@example.test";
        var legacy = await SeedAccountAsync(email, Roles.Member, "Linked Later");
        var sub = "sub-" + Unique();
        await SignInAtProviderAsync(_factory.NewBrowser(), Person(sub, email));

        var later = _factory.NewBrowser();
        var landed = await SignInAtProviderAsync(later, new ProviderPerson(sub, null, false, null));

        SetsSession(landed).Should().BeTrue();
        (await SessionAsync(later)).GetProperty("user").GetProperty("id").GetGuid().Should().Be(legacy.Id);
    }

    [Fact]
    public async Task A_role_holder_matching_no_account_is_refused_with_access_denied_while_a_legacy_account_is_unlinked()
    {
        await SeedAccountAsync(null, Roles.Member, "Waiting");
        var browser = _factory.NewBrowser();
        var email = $"{Unique()}@example.test";
        var accounts = await CountUsersAsync();

        var landed = await SignInAtProviderAsync(browser, Person("sub-" + Unique(), email, "Maybe The Same Person", AppRole));

        landed.Headers.Location!.ToString().Should().Be(AccessDenied);
        SetsSession(landed).Should().BeFalse();
        (await SessionAsync(browser)).GetProperty("authenticated").GetBoolean().Should().BeFalse();
        (await CountUsersAsync()).Should().Be(accounts);
        (await _factory.WithDb(db => db.Users.AnyAsync(u => u.Email == email))).Should().BeFalse();
    }

    [Fact]
    public async Task A_person_without_the_role_and_no_match_is_refused_while_an_account_is_unlinked()
    {
        await SeedAccountAsync(null, Roles.Member, "Waiting");

        var landed = await SignInAtProviderAsync(_factory.NewBrowser(), Person("sub-" + Unique(), $"{Unique()}@example.test", "Stranger", "some-other-app"));

        landed.Headers.Location!.ToString().Should().Be(AccessDenied);
    }

    [Fact]
    public async Task A_second_subject_cannot_take_a_legacy_account_that_is_already_linked_by_its_email()
    {
        var email = $"{Unique()}@example.test";
        var legacy = await SeedAccountAsync(email, Roles.Member, "Taken");
        var first = "sub-" + Unique();
        await SignInAtProviderAsync(_factory.NewBrowser(), Person(first, email));
        var accounts = await CountUsersAsync();

        var browser = _factory.NewBrowser();
        var landed = await SignInAtProviderAsync(browser, Person("sub-" + Unique(), email, "Second Person"));

        SetsSession(landed).Should().BeFalse();
        landed.Headers.Location!.ToString().Should().Be(AccessDenied);
        (await LoginsOfAsync(legacy.Id)).Should().ContainSingle(l => l.ProviderKey == first);
        (await CountUsersAsync()).Should().Be(accounts);
    }

    [Fact]
    public async Task A_subject_already_linked_to_one_account_signs_in_as_that_account_even_under_another_accounts_email()
    {
        var linkedEmail = $"{Unique()}@example.test";
        var linked = await SeedAccountAsync(linkedEmail, Roles.Member, "Linked");
        var other = await SeedAccountAsync($"{Unique()}@example.test", Roles.Member, "Other");
        var sub = "sub-" + Unique();
        await SignInAtProviderAsync(_factory.NewBrowser(), Person(sub, linkedEmail));

        var browser = _factory.NewBrowser();
        var landed = await SignInAtProviderAsync(browser, new ProviderPerson(sub, other.Email, true, null));

        SetsSession(landed).Should().BeTrue();
        (await SessionAsync(browser)).GetProperty("user").GetProperty("id").GetGuid().Should().Be(linked.Id);
        (await LoginsOfAsync(other.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_locked_out_legacy_account_is_not_linked_by_its_email()
    {
        var email = $"{Unique()}@example.test";
        var legacy = await SeedAccountAsync(email, Roles.Member, "Locked");
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            (await users.SetLockoutEndDateAsync((await users.FindByIdAsync(legacy.Id.ToString()))!, DateTimeOffset.UtcNow.AddDays(1))).Succeeded.Should().BeTrue();
        }

        var browser = _factory.NewBrowser();
        var landed = await SignInAtProviderAsync(browser, Person("sub-" + Unique(), email));

        SetsSession(landed).Should().BeFalse();
        (await LoginsOfAsync(legacy.Id)).Should().BeEmpty();
    }
}
