using Basket.Api.Auth;
using Basket.Api.Cards;
using Basket.Api.Data;
using Basket.Api.Guess;
using Basket.Api.Infrastructure;
using Basket.Api.LidlPlus;
using Basket.Api.Lists;
using Basket.Api.Matching;
using Basket.Api.Plan;
using Basket.Api.Preferences;
using Basket.Api.Receipts;
using Basket.Api.Settings;
using Basket.Api.Prices;
using Basket.Api.Prices.Catalog;
using Basket.Api.Prices.Fetching;
using Basket.Api.Prices.Promotions;
using Basket.Api.Prices.Sources;
using Basket.Api.Scorecard;
using Basket.Api.Walk;
using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using Serilog;
using Serilog.Formatting.Compact;

// `dotnet Basket.Api.dll fleet-queue`: the fleet's read-only look at the queues (docs/decisions.md "The fleet reads basket's
// queues"). It runs before the web host exists, so it starts no server, no job runner and no migration.
if (args is [FleetQueue.Command, .. var fleetArgs])
{
    var fleetConfiguration = WebApplication.CreateBuilder().Configuration;
    Environment.ExitCode = await FleetQueue.RunAsync(fleetArgs, fleetConfiguration, Console.Out, Console.Error);
    return;
}

// `dotnet Basket.Api.dll undo-receipt-links RUN-ID`: sets the trip lines one receipt-link pass linked back to plain text
// (docs/decisions.md "Lidl Plus receipts"). Like fleet-queue it runs before the web host exists.
if (args is [ReceiptNamePromotion.UndoCommand, .. var undoArgs])
{
    Environment.ExitCode = await ReceiptNamePromotion.RunUndoAsync(undoArgs, WebApplication.CreateBuilder().Configuration, Console.Out, Console.Error);
    return;
}

// `dotnet Basket.Api.dll map-products export|apply FILE|undo RUN`: the crew's mapping of Shelf products to catalogue rows
// (docs/decisions.md "The crew links matches"). Like fleet-queue it runs before the web host exists.
if (args is [MapProducts.Command, .. var mapArgs])
{
    Environment.ExitCode = await MapProducts.RunAsync(mapArgs, WebApplication.CreateBuilder().Configuration, Console.Out, Console.Error);
    return;
}

// `dotnet Basket.Api.dll report-test`: one deliberate exception through the real error-reporting configuration.
if (args is [ErrorReporting.TestCommand])
{
    var reportConfiguration = WebApplication.CreateBuilder().Configuration;
    Environment.ExitCode = ErrorReporting.RunTest(
        reportConfiguration.GetSection(ErrorReportingOptions.Section).Get<ErrorReportingOptions>() ?? new ErrorReportingOptions(), Console.Out);
    return;
}

var builder = WebApplication.CreateBuilder(args);
RegionRegistry.Select(builder.Configuration["Region:Id"]);

var errorReporting = builder.Configuration.GetSection(ErrorReportingOptions.Section).Get<ErrorReportingOptions>() ?? new ErrorReportingOptions();
builder.Services.Configure<ErrorReportingOptions>(builder.Configuration.GetSection(ErrorReportingOptions.Section));
if (errorReporting.Enabled)
{
    // Unhandled exceptions of requests and jobs. Without a DSN the SDK is never touched, so test hosts side by side
    // cannot replace each other's static hub.
    builder.WebHost.UseSentry(options =>
    {
        ErrorReporting.Configure(options, errorReporting);
        options.MaxRequestBodySize = Sentry.Extensibility.RequestSize.None;
    });
}

builder.Host.UseSerilog((context, services, logger) =>
{
    logger
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        // One compact JSON object per line on stdout, with the W3C trace id as @tr: the platform contract's logs item.
        .WriteTo.Console(new RenderedCompactJsonFormatter());
    if (errorReporting.Enabled)
    {
        // Error-level lines become tracker issues through the SDK UseSentry started; the sink starts none of its own.
        logger.WriteTo.Sentry(sink =>
        {
            sink.MinimumEventLevel = Serilog.Events.LogEventLevel.Error;
            sink.MinimumBreadcrumbLevel = Serilog.Events.LogEventLevel.Information;
        });
    }
});

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("ConnectionStrings:Default is not set");

builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.Configure<PricesOptions>(builder.Configuration.GetSection(PricesOptions.Section));
builder.Services.AddSingleton<HostThrottle>();
builder.Services.AddHttpClient<IPageFetcher, PoliteFetcher>((services, client) =>
{
    var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<PricesOptions>>().Value;
    client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
    client.MaxResponseContentBufferSize = 4 * 1024 * 1024;
    // Honest and ordinary: who is asking, why, and how little. Nothing here pretends to be a browser.
    client.DefaultRequestHeaders.UserAgent.ParseAdd("basket-price-check/1.0 (a household app reading its own products' prices once a night)");
    client.DefaultRequestHeaders.AcceptLanguage.ParseAdd($"{RegionRegistry.Active.Culture},en;q=0.8");
    client.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.5");
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AutomaticDecompression = System.Net.DecompressionMethods.All,
    MaxAutomaticRedirections = 3,
    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
});
builder.Services.AddScoped<IStorePriceSource, LidlPriceSource>();
builder.Services.AddScoped<IStorePriceSource, AldiCatalogSource>();
builder.Services.AddScoped<PriceRecorder>();
builder.Services.AddScoped<PricePullJob>();
builder.Services.AddSingleton<CardNumberProtector>();
builder.Services.Configure<LidlPlusOptions>(builder.Configuration.GetSection(LidlPlusOptions.Section));
builder.Services.AddSingleton<LidlPlusTokenProtector>();
builder.Services.AddHttpClient<ILidlPlusAuth, LidlPlusAuthClient>((services, client) =>
{
    var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<LidlPlusOptions>>().Value;
    client.BaseAddress = new Uri(options.AccountsBase.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(20);
    client.MaxResponseContentBufferSize = 64 * 1024;
    client.DefaultRequestHeaders.UserAgent.ParseAdd("basket/1.0 (a household app keeping its own Lidl Plus sign-in alive)");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
});
builder.Services.AddScoped<LidlPlusConnectionService>();
builder.Services.AddHttpClient<ILidlPlusTickets, LidlPlusTicketsClient>((services, client) =>
{
    var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<LidlPlusOptions>>().Value;
    client.BaseAddress = new Uri(options.TicketsBase.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(30);
    client.MaxResponseContentBufferSize = 2 * 1024 * 1024;
    client.DefaultRequestHeaders.UserAgent.ParseAdd("basket/1.0 (a household app reading its own Lidl Plus receipts once a night)");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
});
builder.Services.AddHttpClient<ILidlPlusCoupons, LidlPlusCouponsClient>((services, client) =>
{
    var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptions<LidlPlusOptions>>().Value;
    client.BaseAddress = new Uri(options.CouponsBase.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(30);
    client.MaxResponseContentBufferSize = 2 * 1024 * 1024;
    client.DefaultRequestHeaders.UserAgent.ParseAdd("basket/1.0 (a household app reading its own Lidl Plus coupons once a night)");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
});
builder.Services.AddScoped<LidlCouponService>();
builder.Services.AddScoped<LidlCouponsJob>();
builder.Services.AddScoped<ReceiptNamePromotion>();
builder.Services.AddScoped<LidlReceiptImport>();
builder.Services.AddScoped<LidlReceiptsJob>();
builder.Services.AddScoped<CatalogRecorder>();
builder.Services.AddScoped<CatalogIngest>();
builder.Services.AddScoped<LidlCatalogSweep>();
builder.Services.AddScoped<LidlCatalogJob>();
builder.Services.AddScoped<ServerCandidates>();
builder.Services.AddGuess(builder.Configuration);
builder.Services.AddReceipts(builder.Configuration);
builder.Services.AddBasketAuth(builder.Configuration);
builder.Services.Configure<SecurityOptions>(builder.Configuration.GetSection(SecurityOptions.Section));
builder.Services.AddHostedService<FirstRunSetup>();

// The cookie and the sign-in state are protected with these keys; they live on a volume so a
// restart or a redeploy does not sign everyone out.
var keyDirectory = builder.Configuration["DataProtection:KeyDirectory"];
if (!string.IsNullOrEmpty(keyDirectory))
{
    builder.Services.AddDataProtection()
        .SetApplicationName("basket")
        .PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
}

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    // Tailscale Funnel reaches the container through the host's loopback and the Docker bridge, so only
    // private-network peers may tell us the client address.
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
    foreach (var network in new[] { "127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "::1/128", "fc00::/7" })
    {
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    }
});

// Metrics for the platform contract: ASP.NET request counters and runtime gauges, as Prometheus text on /metrics.
// The meters are process-wide, so a test host that builds one meter provider each (dozens of hosts side by side) holds
// them all in memory; the tests turn this off except where they read /metrics.
var metricsEnabled = builder.Configuration.GetValue("Observability:Metrics:Enabled", true);
if (metricsEnabled)
{
    builder.Services.AddOpenTelemetry()
        .ConfigureResource(resource => resource.AddService("basket"))
        .WithMetrics(metrics => metrics
            .AddAspNetCoreInstrumentation()
            .AddRuntimeInstrumentation()
            .AddPrometheusExporter());
}

builder.Services.AddHealthChecks().AddNpgSql(connectionString, name: "postgres", tags: ["ready"]);

if (builder.Configuration.GetValue("Hangfire:Enabled", true))
{
    builder.Services.AddHangfire(config => config
        .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
        .UseSimpleAssemblyNameTypeSerializer()
        .UseRecommendedSerializerSettings()
        .UsePostgreSqlStorage(storage => storage.UseNpgsqlConnection(connectionString)));
    builder.Services.AddHangfireServer(options => options.WorkerCount = 2);
}

var app = builder.Build();

// Before the forwarded-headers middleware, which consumes X-Forwarded-For: /metrics is for Prometheus on the docker network.
app.UseWhen(
    context => context.Request.Path.StartsWithSegments(Observability.MetricsPath) && Observability.CameThroughProxy(context.Request),
    branch => branch.Run(context =>
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }));
app.UseForwardedHeaders();
app.UseSerilogRequestLogging(options =>
{
    RequestLogging.Configure(options);
    // This host's own logger, not Serilog's process-wide static one: hosts built side by side (the integration tests)
    // would otherwise log each other's requests to whichever logger was set last.
    options.Logger = app.Services.GetRequiredService<Serilog.ILogger>();
    options.GetLevel = (context, _, ex) =>
        ex is not null || context.Response.StatusCode >= 500
            ? Serilog.Events.LogEventLevel.Error
            : context.Request.Path.StartsWithSegments("/api/health") && !Observability.IsLoggedHealthProbe(context.Request)
                ? Serilog.Events.LogEventLevel.Verbose
                : Serilog.Events.LogEventLevel.Information;
});
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseHsts();
app.UseMiddleware<OriginCheckMiddleware>();

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        // Hashed bundles never change; the shell and the service worker must be re-checked every time.
        var hashed = System.Text.RegularExpressions.Regex.IsMatch(context.File.Name, @"-[A-Z0-9]{8}\.(js|css|woff2)$");
        context.Context.Response.Headers.CacheControl = hashed ? "public, max-age=31536000, immutable" : "no-cache";
    },
});

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

var api = app.MapGroup("/api").RequireAuthorization();
// The browser reporter's address is public to the pages that load it by nature: it only authorizes sending events.
api.MapGet("/errors/reporter", (Microsoft.Extensions.Options.IOptions<ErrorReportingOptions> options) =>
    Results.Ok(new { dsn = options.Value.PageDsn, release = options.Value.Release, environment = options.Value.Environment })).AllowAnonymous();
api.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
api.MapHealthChecks("/health/ready", new() { Predicate = check => check.Tags.Contains("ready") }).AllowAnonymous();
api.MapAuthEndpoints();
api.MapListEndpoints();
api.MapTripEndpoints();
api.MapReceiptEndpoints();
api.MapHabitEndpoints();
api.MapProductEndpoints();
api.MapProductAliasEndpoints();
api.MapAliasProposalEndpoints();
api.MapCatalogEndpoints();
api.MapMatchEndpoints();
api.MapPromotionEndpoints();
api.MapPlanEndpoints();
api.MapScorecardEndpoints();
api.MapWalkEndpoints();
api.MapRegionEndpoints();
api.MapCardEndpoints();
api.MapPreferencesEndpoints();
api.MapHouseholdSettingsEndpoints();
api.MapLidlPlusEndpoints();
api.MapLidlCouponEndpoints();
api.MapFallback(() => Results.NotFound()).AllowAnonymous();
if (metricsEnabled)
{
    app.MapPrometheusScrapingEndpoint(Observability.MetricsPath).AllowAnonymous();
}

app.MapFallbackToFile("index.html");

if (builder.Configuration.GetValue("Hangfire:Enabled", true))
{
    // The invite purge job is retired with the invite links; removing its entry stops the daily run from failing on a missing job.
    app.Services.GetRequiredService<IRecurringJobManager>().RemoveIfExists("invite-cleanup");
    PricePullJob.Schedule(app.Services.GetRequiredService<IRecurringJobManager>());
    LidlCatalogJob.Schedule(app.Services.GetRequiredService<IRecurringJobManager>());
    LidlReceiptsJob.Schedule(app.Services.GetRequiredService<IRecurringJobManager>());
    LidlCouponsJob.Schedule(app.Services.GetRequiredService<IRecurringJobManager>());
}

app.Run();

public partial class Program;
