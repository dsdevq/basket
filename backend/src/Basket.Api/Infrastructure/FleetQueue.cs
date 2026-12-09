using System.Text.Json;
using Basket.Api.Data;
using Hangfire;
using Hangfire.PostgreSql;
using Hangfire.Storage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Basket.Api.Infrastructure;

/// <summary>The flow an item belongs to in the fleet's pipeline model (decision 0019): basket's household chores are the <c>life</c> profile.</summary>
public sealed record FleetProfile(string Id, int Version);

/// <summary>
/// One open item, in the fleet's item envelope (decision 0019): <c>id</c> is <c>&lt;store&gt;:&lt;native id&gt;</c>, <c>ref</c> the id in that
/// store, <c>since</c> epoch seconds of the item's own last state change, <c>state</c> an A2A name. Nothing here is a secret or
/// a page of text: a product's name and the type of an exception, never a message.
/// </summary>
public sealed record FleetItem(
    string Id,
    string Kind,
    string Title,
    string Owner,
    string Class,
    string Store,
    string Ref,
    long Since,
    string Stage,
    string State,
    string Origin,
    FleetProfile Profile,
    string Detail);

/// <summary>
/// One queue: <see cref="Count"/> open items (all of them, stalled or not), the epoch of the oldest, what the queue waits on, and
/// the <see cref="Stalled"/> ones, those open for longer than <see cref="StalledAfterHours"/>.
/// </summary>
public sealed record FleetQueueRecord(string Queue, string Store, int Count, long? OldestEpoch, string WaitingOn, int StalledAfterHours, IReadOnlyList<FleetItem> Stalled);

public sealed record FleetQueueReport(string Schema, long GeneratedEpoch, IReadOnlyList<FleetQueueRecord> Queues);

/// <summary>When an open item counts as stalled, in hours. The fleet publisher's <c>fleet-stalled.json</c> is where the numbers are meant to live; these are the defaults.</summary>
public sealed record FleetQueueThresholds(int ReviewHours = FleetQueue.DefaultReviewHours, int FailedHours = FleetQueue.DefaultFailedHours);

/// <summary>
/// What the fleet cannot see of basket otherwise (docs/decisions.md "The fleet reads basket's queues"): the match review queue,
/// the proposals a person has not yet confirmed or rejected, and the recurring jobs whose last run failed (every job is
/// <c>[AutomaticRetry(Attempts = 0)]</c>, so a failure waits for the next night's run and is otherwise silent). Read only: the
/// database session is read-only, and neither the Hangfire schema nor any row is written.
/// </summary>
public static class FleetQueue
{
    public const string Schema = "basket-fleet-queue.v1";

    /// <summary>The command's name: <c>dotnet Basket.Api.dll fleet-queue</c>.</summary>
    public const string Command = "fleet-queue";

    /// <summary>Three days, the fleet's Shape clock: a proposal nobody has answered for that long is stalled.</summary>
    public const int DefaultReviewHours = 72;

    /// <summary>Every job runs nightly: one still failed after a day and six hours missed its next run too, or never had it.</summary>
    public const int DefaultFailedHours = 30;

    public const string ReviewQueue = "match-review";

    public const string FailedJobsQueue = "failed-jobs";

    private static readonly FleetProfile Life = new("life", 1);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false,
    };

    public static string ToJson(FleetQueueReport report) => JsonSerializer.Serialize(report, Json);

    public static async Task<FleetQueueReport> BuildAsync(AppDbContext db, JobStorage storage, DateTimeOffset now, FleetQueueThresholds thresholds, CancellationToken ct)
    {
        var review = await ReviewAsync(db, now, thresholds.ReviewHours, ct);
        var failed = FailedJobs(storage, now, thresholds.FailedHours);
        return new FleetQueueReport(Schema, now.ToUnixTimeSeconds(), [review, failed]);
    }

    /// <summary>One item per product that has open proposals; its <c>since</c> is the oldest of them.</summary>
    public static async Task<FleetQueueRecord> ReviewAsync(AppDbContext db, DateTimeOffset now, int stalledAfterHours, CancellationToken ct)
    {
        var open = await db.MatchCandidates.AsNoTracking()
            .Where(c => c.Status == CandidateStatus.Proposed)
            .Select(c => new { c.ProductId, c.Store, c.ProposedAt })
            .ToListAsync(ct);
        var ids = open.Select(c => c.ProductId).Distinct().ToList();
        var names = await db.Products.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Name })
            .ToDictionaryAsync(p => p.Id, p => p.Name, ct);

        var items = open
            .GroupBy(c => c.ProductId)
            .Select(g =>
            {
                var shops = g.Select(c => c.Store.ToString()).Distinct().Order().ToList();
                return new FleetItem(
                    Id: $"basket-db:match/{g.Key}",
                    Kind: "match-review",
                    Title: names.GetValueOrDefault(g.Key) ?? "(unnamed product)",
                    Owner: "life",
                    Class: "life",
                    Store: "basket-db",
                    Ref: g.Key.ToString(),
                    Since: g.Min(c => c.ProposedAt).ToUnixTimeSeconds(),
                    Stage: "Evaluate",
                    State: "input-required",
                    Origin: "basket",
                    Profile: Life,
                    Detail: $"{g.Count()} open {(g.Count() == 1 ? "proposal" : "proposals")} for {string.Join(", ", shops)}");
            })
            .OrderBy(i => i.Since)
            .ThenBy(i => i.Id, StringComparer.Ordinal)
            .ToList();

        return Record(ReviewQueue, "basket-db", "person", items, now, stalledAfterHours);
    }

    /// <summary>
    /// One item per recurring job whose last run is in the Failed state (a later successful run clears it): the job's id, the
    /// type of the exception, the time it failed. Hangfire is asked through its own storage API, never by table.
    /// </summary>
    public static FleetQueueRecord FailedJobs(JobStorage storage, DateTimeOffset now, int stalledAfterHours)
    {
        using var connection = storage.GetConnection();
        var monitoring = storage.GetMonitoringApi();
        var items = new List<FleetItem>();
        foreach (var job in connection.GetRecurringJobs().Where(j => j.LastJobState == "Failed" && j.LastJobId is not null))
        {
            var failed = monitoring.JobDetails(job.LastJobId)?.History.Where(h => h.StateName == "Failed").MaxBy(h => h.CreatedAt);
            var at = failed?.CreatedAt ?? job.LastExecution ?? now.UtcDateTime;
            var type = ExceptionType(failed?.Data);
            items.Add(new FleetItem(
                Id: $"hangfire:{job.Id}",
                Kind: "failed-job",
                Title: $"{job.Id} failed",
                Owner: "life",
                Class: "life",
                Store: "hangfire",
                Ref: job.Id,
                Since: new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)).ToUnixTimeSeconds(),
                Stage: "Deliver",
                State: "failed",
                Origin: "basket",
                Profile: Life,
                Detail: type is null ? "the last run failed" : $"the last run failed with {type}"));
        }

        items = [.. items.OrderBy(i => i.Since).ThenBy(i => i.Id, StringComparer.Ordinal)];
        return Record(FailedJobsQueue, "hangfire", "next-run", items, now, stalledAfterHours);
    }

    private static FleetQueueRecord Record(string queue, string store, string waitingOn, List<FleetItem> items, DateTimeOffset now, int stalledAfterHours)
    {
        var limit = now.ToUnixTimeSeconds() - stalledAfterHours * 3600L;
        return new FleetQueueRecord(
            queue,
            store,
            items.Count,
            items.Count == 0 ? null : items.Min(i => i.Since),
            waitingOn,
            stalledAfterHours,
            items.Where(i => i.Since <= limit).ToList());
    }

    /// <summary>The exception's type name from a failed state's data, kept to a plain identifier so nothing but a name leaves the box.</summary>
    private static string? ExceptionType(IDictionary<string, string>? data)
    {
        if (data is null || !data.TryGetValue("ExceptionType", out var type) || string.IsNullOrWhiteSpace(type))
        {
            return null;
        }

        var name = type.Trim();
        return name.Length <= 120 && name.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '`' or '+') ? name : null;
    }

    /// <summary>
    /// <c>fleet-queue [--review-hours N] [--failed-hours N]</c>: prints the report as one JSON line on stdout and returns 0. On any
    /// failure it prints nothing on stdout, one line to stderr and returns 1, so the reader marks the source unread instead of empty.
    /// </summary>
    public static async Task<int> RunAsync(string[] args, IConfiguration configuration, TextWriter stdout, TextWriter stderr, CancellationToken ct = default)
    {
        try
        {
            var thresholds = ParseThresholds(args);
            var connectionString = configuration.GetConnectionString("Default") ?? throw new InvalidOperationException("ConnectionStrings:Default is not set");
            // A read-only session: whatever this command does, the database refuses a write.
            var readOnly = new NpgsqlConnectionStringBuilder(connectionString) { Options = "-c default_transaction_read_only=on" }.ConnectionString;

            // The context's model reads Identity's schema version from the service provider, as the app registers it (Auth/AuthSetup.cs).
            await using var services = new ServiceCollection()
                .Configure<IdentityOptions>(options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version3)
                .AddDbContext<AppDbContext>(options => options.UseNpgsql(readOnly))
                .BuildServiceProvider();
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // PrepareSchemaIfNecessary off: Hangfire's storage would otherwise create its schema on first use.
            GlobalConfiguration.Configuration.UsePostgreSqlStorage(storage => storage.UseNpgsqlConnection(readOnly), new PostgreSqlStorageOptions { PrepareSchemaIfNecessary = false });
            var storage = JobStorage.Current;

            var report = await BuildAsync(db, storage, DateTimeOffset.UtcNow, thresholds, ct);
            await stdout.WriteLineAsync(ToJson(report));
            return 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await stderr.WriteLineAsync($"fleet-queue: {ex.GetType().Name}: {ex.Message.ReplaceLineEndings(" ")}");
            return 1;
        }
    }

    private static FleetQueueThresholds ParseThresholds(string[] args)
    {
        int review = DefaultReviewHours, failed = DefaultFailedHours;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--review-hours":
                    review = Hours(args, ++i, "--review-hours");
                    break;
                case "--failed-hours":
                    failed = Hours(args, ++i, "--failed-hours");
                    break;
                default:
                    throw new ArgumentException($"unknown argument {args[i]}; usage: {Command} [--review-hours N] [--failed-hours N]");
            }
        }

        return new FleetQueueThresholds(review, failed);
    }

    private static int Hours(string[] args, int index, string flag) =>
        index < args.Length && int.TryParse(args[index], out var hours) && hours is >= 0 and <= 24 * 365
            ? hours
            : throw new ArgumentException($"{flag} takes a whole number of hours, 0 to {24 * 365}");
}
