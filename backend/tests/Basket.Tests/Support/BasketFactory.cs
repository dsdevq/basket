using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Basket.Api.Auth;
using Basket.Api.Data;
using Basket.Api.LidlPlus;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Npgsql;

namespace Basket.Tests.Support;

/// <summary>
/// The whole app on an in-memory server over a throwaway Postgres database. Point <c>BASKET_TEST_POSTGRES</c>
/// at a server the test user may create databases on (CI and scripts/test-backend.sh both do).
/// </summary>
public class BasketFactory : WebApplicationFactory<Program>
{
    public const string Origin = "https://basket.test";
    /// <summary>The app role the fake org provider grants, as the real provider does for the basket app.</summary>
    private const string AppRole = "basket";

    private readonly string _adminConnection = Environment.GetEnvironmentVariable("BASKET_TEST_POSTGRES")
        ?? throw new InvalidOperationException(
            "BASKET_TEST_POSTGRES is not set. Example: Host=localhost;Port=55432;Username=basket;Password=basket-dev;Database=postgres");

    private readonly string _database = $"basket_test_{Guid.NewGuid():N}";

    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    /// <summary>What every test host has logged so far; see <see cref="LogCapture"/>.</summary>
    public LogCapture Logs => LogCapture.Shared;

    /// <summary>Runs on its own connection just before a new loyalty card is written, so a test can cause the moment the insert meets.</summary>
    public Func<Task>? BeforeCardInsert { get; set; }

    /// <summary>Runs on its own connection just before a new paid price is written, so a test can make another pull get there first.</summary>
    public Func<Task>? BeforePaidPriceInsert { get; set; }

    /// <summary>Lidl's sign-in service, as a test sets it up: what it answers and which tokens it was asked about.</summary>
    public FakeLidlPlusAuth Lidl { get; } = new();

    /// <summary>Lidl Plus's receipts service, as a test sets it up: which receipts exist and which calls were made.</summary>
    public FakeLidlPlusTickets Receipts { get; } = new();

    /// <summary>Lidl Plus's coupons service, as a test sets it up: which coupons exist and which were switched on.</summary>
    public FakeLidlPlusCoupons Coupons { get; } = new();

    public int AuthRequestsPerMinute { get; init; } = 1000;

    /// <summary>The price and catalog ingest limit per client and minute; the app's own default unless a test needs more room.</summary>
    public int IngestRequestsPerMinute { get; init; } = 30;

    /// <summary>Whether the host serves /metrics. Off by default: each host's meter provider stays in memory for the whole run.</summary>
    public bool Metrics { get; init; }

    /// <summary>The fleet identity's issuer and signing key, as the app is configured to trust them. Off when false.</summary>
    public bool FleetAgentEnabled { get; init; } = true;

    /// <summary>The issuer the (test-injected) discovery document reports; defaults to the configured one.</summary>
    public string MetadataIssuer { get; init; } = FleetTokens.Issuer;

    public FleetTokens Fleet { get; } = new();

    /// <summary>The org identity provider the app signs people in through. Null = no provider is configured, so nobody can sign in.</summary>
    public FakeIdentityProvider? IdentityProvider { get; init; } = new();

    public BasketFactory()
    {
        using var connection = new NpgsqlConnection(_adminConnection);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE \"{_database}\"";
        command.ExecuteNonQuery();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Fleet.Dispose();
        IdentityProvider?.Dispose();
        NpgsqlConnection.ClearAllPools();
        await using var connection = new NpgsqlConnection(_adminConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)";
        await command.ExecuteNonQueryAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var connection = new NpgsqlConnectionStringBuilder(_adminConnection) { Database = _database, Pooling = true, MaxPoolSize = 10 };
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", connection.ConnectionString);
        builder.UseSetting("Auth:Origins:0", Origin);
        builder.UseSetting("Auth:AuthRequestsPerMinute", AuthRequestsPerMinute.ToString());
        builder.UseSetting("Auth:IngestRequestsPerMinute", IngestRequestsPerMinute.ToString());
        builder.UseSetting("Hangfire:Enabled", "false");
        builder.UseSetting("Observability:Metrics:Enabled", Metrics ? "true" : "false");
        builder.UseSetting("LidlPlus:ReceiptPauseMilliseconds", "0");
        if (FleetAgentEnabled)
        {
            builder.UseSetting("FleetAgent:Authority", FleetTokens.Issuer);
        }

        if (IdentityProvider is not null)
        {
            builder.UseSetting("Auth:Oidc:Authority", FakeIdentityProvider.Authority);
            builder.UseSetting("Auth:Oidc:BackchannelAuthority", FakeIdentityProvider.Backchannel);
            builder.UseSetting("Auth:Oidc:ClientId", FakeIdentityProvider.ClientId);
            builder.UseSetting("Auth:Oidc:ClientSecret", FakeIdentityProvider.ClientSecret);
            builder.UseSetting("Auth:Oidc:PublicBaseUrl", Origin);
        }

        builder.ConfigureTestServices(services =>
        {
            if (IdentityProvider is { } provider)
            {
                // The container's own back channel, replaced by the in-process provider; the rewrite handler stays in front of it.
                services.Configure<OpenIdConnectOptions>(OidcLoginOptions.Scheme, options =>
                    options.BackchannelHttpHandler = new OidcAuthorityRewriteHandler(
                        FakeIdentityProvider.Authority, FakeIdentityProvider.Backchannel, provider));
            }

            services.AddSingleton<Serilog.Core.ILogEventSink>(Logs);
            services.ConfigureDbContext<AppDbContext>(options => options.AddInterceptors(new SaveHooks(this)));
            services.RemoveAll<ILidlPlusAuth>();
            services.AddSingleton<ILidlPlusAuth>(Lidl);
            services.RemoveAll<ILidlPlusTickets>();
            services.AddSingleton<ILidlPlusTickets>(Receipts);
            services.RemoveAll<ILidlPlusCoupons>();
            services.AddSingleton<ILidlPlusCoupons>(Coupons);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            if (FleetAgentEnabled)
            {
                // The identity service's discovery document, replaced by a fixed one holding the test key.
                var configuration = new OpenIdConnectConfiguration { Issuer = MetadataIssuer };
                configuration.SigningKeys.Add(Fleet.PublicKey);
                services.Configure<JwtBearerOptions>(FleetAgent.Scheme, options => options.Configuration = configuration);
            }
        });
    }

    /// <summary>A browser-like client: https origin, cookies kept, the Origin header a page would send.</summary>
    public HttpClient NewBrowser(string origin = Origin)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(origin),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        client.DefaultRequestHeaders.Add("Origin", origin);
        return client;
    }

    public async Task<T> WithDb<T>(Func<AppDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    /// <summary>
    /// Walks a browser through the org sign-in with <paramref name="person"/>, as the real provider would: start, the provider's answer,
    /// the code exchange, then the account decision. Returns the answer of the step that decides the account.
    /// </summary>
    public async Task<HttpResponseMessage> SignInAtProviderAsync(
        HttpClient browser, ProviderPerson person, string? returnUrl = "/list", string issuer = FakeIdentityProvider.Authority)
    {
        var provider = IdentityProvider ?? throw new InvalidOperationException("No org provider is configured for this app.");
        var start = await browser.GetAsync("/api/auth/oidc/start" + (returnUrl is null ? string.Empty : "?returnUrl=" + Uri.EscapeDataString(returnUrl)));
        if (start.StatusCode != HttpStatusCode.Redirect)
        {
            throw new InvalidOperationException($"Sign-in start answered {(int)start.StatusCode}.");
        }

        var query = QueryHelpers.ParseQuery(start.Headers.Location!.Query);
        var code = provider.IssueCode(person, query["nonce"]!, query["code_challenge"]!, issuer);
        var signin = await browser.GetAsync($"/api/auth/oidc/signin?code={code}&state={Uri.EscapeDataString(query["state"]!)}");
        if (signin.StatusCode != HttpStatusCode.Redirect)
        {
            throw new InvalidOperationException($"Provider answer answered {(int)signin.StatusCode}.");
        }

        if (signin.Headers.Location!.ToString().Contains("/sign-in?error=", StringComparison.Ordinal))
        {
            return signin;
        }

        return await browser.GetAsync(signin.Headers.Location);
    }

    private readonly SemaphoreSlim _ownerLock = new(1, 1);
    private ProviderPerson? _owner;

    /// <summary>
    /// A client signed in as the owner, through the org sign-in. The owner's account is seeded once per app, with its org login
    /// linked as an existing account is; every further call signs a new browser in with that login, as a second visit would.
    /// </summary>
    public async Task<(HttpClient Client, ProviderPerson Person)> OwnerAsync(string name = "Owner")
    {
        await _ownerLock.WaitAsync();
        try
        {
            _owner ??= await SeedAccountWithLoginAsync(name, Roles.Owner);
            var client = NewBrowser();
            var landed = await SignInAtProviderAsync(client, _owner);
            if (!await IsSignedInAsync(client))
            {
                throw new InvalidOperationException($"The owner did not sign in: {(int)landed.StatusCode}.");
            }

            return (client, _owner);
        }
        finally
        {
            _ownerLock.Release();
        }
    }

    /// <summary>
    /// A member: a new person whose org login brings the app role and a verified email that no account holds, so the first sign-in
    /// creates the Member account. Returns the client signed in as that member.
    /// </summary>
    public async Task<(HttpClient Client, ProviderPerson Person)> MemberAsync(string name = "Member")
    {
        var person = new ProviderPerson("member-" + Unique(), $"{Unique()}@example.test", true, name, AppRole);
        var client = NewBrowser();
        await SignInAtProviderAsync(client, person);
        if (!await IsSignedInAsync(client))
        {
            throw new InvalidOperationException("The member did not sign in.");
        }

        return (client, person);
    }

    private async Task<ProviderPerson> SeedAccountWithLoginAsync(string name, string role)
    {
        var person = new ProviderPerson("seed-" + Unique(), $"{Unique()}@example.test", true, name, AppRole);
        var id = Guid.NewGuid();
        await using var scope = Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser { Id = id, UserName = id.ToString("N"), Email = person.Email, EmailConfirmed = true, DisplayName = name, CreatedAt = DateTimeOffset.UtcNow };
        (await users.CreateAsync(user)).ThrowIfFailed("create the seeded account");
        (await users.AddToRoleAsync(user, role)).ThrowIfFailed("grant the seeded account its role");
        (await users.AddLoginAsync(user, new UserLoginInfo("lifekit", person.Subject, "lifekit"))).ThrowIfFailed("link the seeded account to the org login");
        return person;
    }

    private static string Unique() => Guid.NewGuid().ToString("N")[..10];

    private async Task<bool> IsSignedInAsync(HttpClient client)
    {
        var session = await client.GetFromJsonAsync<JsonElement>("/api/session");
        return session.GetProperty("authenticated").GetBoolean();
    }
}

internal static class IdentityResultAssertions
{
    public static void ThrowIfFailed(this IdentityResult result, string action)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"Could not {action}: {string.Join("; ", result.Errors.Select(e => e.Description))}");
        }
    }
}

file sealed class SaveHooks(BasketFactory factory) : SaveChangesInterceptor
{
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        var entries = eventData.Context!.ChangeTracker;
        if (entries.Entries<LoyaltyCard>().Any(e => e.State == EntityState.Added) && factory.BeforeCardInsert is { } cardHook)
        {
            factory.BeforeCardInsert = null;
            await cardHook();
        }

        if (entries.Entries<PaidPrice>().Any(e => e.State == EntityState.Added) && factory.BeforePaidPriceInsert is { } paidHook)
        {
            factory.BeforePaidPriceInsert = null;
            await paidHook();
        }

        return result;
    }
}
