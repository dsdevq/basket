using System.Text.Json;
using Basket.Api.Data;
using Basket.Api.Infrastructure;
using Basket.Api.Prices;
using Basket.Tests.Support;
using FluentAssertions;
using Hangfire;
using Hangfire.PostgreSql;
using Hangfire.States;
using Hangfire.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Basket.Tests;

/// <summary>
/// The fleet's read-only look at basket's queues (<c>dotnet Basket.Api.dll fleet-queue</c>): the match review queue and the
/// recurring jobs whose last run failed. Nothing here touches a shop; the jobs are real Hangfire rows on the test database.
/// </summary>
public sealed class FleetQueueTests : IClassFixture<BasketFactory>
{
    private static readonly FleetQueueThresholds Thresholds = new(ReviewHours: 72, FailedHours: 30);

    private readonly BasketFactory _factory;

    public FleetQueueTests(BasketFactory factory) => _factory = factory;

    private string ConnectionString => _factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("Default")!;

    private async Task SeedReviewAsync(params (string Name, (Store Store, CandidateStatus Status, int HoursAgo)[] Candidates)[] products)
    {
        await _factory.OwnerAsync();
        var now = DateTimeOffset.UtcNow;
        await _factory.WithDb(async db =>
        {
            await db.MatchCandidates.ExecuteDeleteAsync();
            await db.Products.ExecuteDeleteAsync();
            var userId = await db.Users.Select(u => u.Id).FirstAsync();
            foreach (var (name, candidates) in products)
            {
                var product = new Product { Id = Guid.NewGuid(), Name = name, AddedAt = now, AddedByUserId = userId };
                db.Products.Add(product);
                foreach (var (store, status, hoursAgo) in candidates)
                {
                    db.MatchCandidates.Add(new MatchCandidate
                    {
                        Id = Guid.NewGuid(),
                        ProductId = product.Id,
                        Store = store,
                        Url = $"https://shop.example/{Guid.NewGuid():N}",
                        Title = "t",
                        Basis = "name",
                        Score = 50,
                        Status = status,
                        ProposedAt = now.AddHours(-hoursAgo),
                    });
                }
            }

            await db.SaveChangesAsync();
            return 0;
        });
    }

    [Fact]
    public async Task The_review_queue_counts_products_with_open_proposals_and_dates_the_oldest()
    {
        await SeedReviewAsync(
            ("Milk", [(Store.Tesco, CandidateStatus.Proposed, 100), (Store.Aldi, CandidateStatus.Proposed, 10)]),
            ("Bread", [(Store.Dunnes, CandidateStatus.Proposed, 5)]),
            ("Butter", [(Store.Tesco, CandidateStatus.Rejected, 500)]),
            ("Eggs", []));

        var now = DateTimeOffset.UtcNow;
        var queue = await _factory.WithDb(db => FleetQueue.ReviewAsync(db, now, Thresholds.ReviewHours, CancellationToken.None));

        queue.Queue.Should().Be("match-review");
        queue.Count.Should().Be(2, "a rejected proposal and a product with none are not waiting on anyone");
        queue.WaitingOn.Should().Be("person");
        queue.OldestEpoch.Should().BeInRange(now.AddHours(-100).ToUnixTimeSeconds() - 5, now.AddHours(-100).ToUnixTimeSeconds() + 5);
        queue.Stalled.Should().ContainSingle("only Milk has waited past the 72 hours");
        var milk = queue.Stalled[0];
        milk.Title.Should().Be("Milk");
        milk.Id.Should().StartWith("basket-db:match/");
        milk.Detail.Should().Be("2 open proposals for Aldi, Tesco");
        milk.Owner.Should().Be("life");
        milk.State.Should().Be("input-required");
        milk.Profile.Should().Be(new FleetProfile("life", 1));
        milk.Since.Should().Be(queue.OldestEpoch);
    }

    [Fact]
    public async Task An_empty_review_queue_has_no_oldest_and_nothing_stalled()
    {
        await SeedReviewAsync(("Milk", [(Store.Tesco, CandidateStatus.Rejected, 500)]));

        var queue = await _factory.WithDb(db => FleetQueue.ReviewAsync(db, DateTimeOffset.UtcNow, 72, CancellationToken.None));

        queue.Count.Should().Be(0);
        queue.OldestEpoch.Should().BeNull();
        queue.Stalled.Should().BeEmpty();
    }

    [Fact]
    public void A_recurring_job_whose_last_run_failed_is_a_failed_item_until_a_later_run_succeeds()
    {
        var storage = PrepareHangfire();
        var manager = new RecurringJobManager(storage);
        foreach (var job in new RecurringJobManagerIds(storage).All())
        {
            manager.RemoveIfExists(job);
        }

        PricePullJob.Schedule(manager);
        InviteCleanupJob.Schedule(manager);
        FailLastRun(storage, manager, PricePullJob.Id, new InvalidOperationException("secret=hunter2 at https://shop.example/?token=abc"));
        SucceedLastRun(storage, manager, InviteCleanupJob.Id);

        var now = DateTimeOffset.UtcNow;
        var fresh = FleetQueue.FailedJobs(storage, now, Thresholds.FailedHours);

        fresh.Queue.Should().Be("failed-jobs");
        fresh.Count.Should().Be(1, "the cleanup's last run succeeded");
        fresh.WaitingOn.Should().Be("next-run");
        fresh.OldestEpoch.Should().BeInRange(now.ToUnixTimeSeconds() - 60, now.ToUnixTimeSeconds() + 60);
        fresh.Stalled.Should().BeEmpty("it failed just now: tonight's run may still fix it");

        var later = FleetQueue.FailedJobs(storage, now.AddHours(31), Thresholds.FailedHours);
        var item = later.Stalled.Should().ContainSingle().Subject;
        item.Id.Should().Be($"hangfire:{PricePullJob.Id}");
        item.Kind.Should().Be("failed-job");
        item.State.Should().Be("failed");
        item.Owner.Should().Be("life");
        item.Detail.Should().Be("the last run failed with System.InvalidOperationException");
        FleetQueue.ToJson(new FleetQueueReport(FleetQueue.Schema, 0, [later])).Should().NotContain("hunter2").And.NotContain("token=abc");

        SucceedLastRun(storage, manager, PricePullJob.Id);
        FleetQueue.FailedJobs(storage, now.AddHours(31), Thresholds.FailedHours).Count.Should().Be(0);
    }

    [Fact]
    public async Task The_command_prints_one_json_line_with_both_queues()
    {
        await SeedReviewAsync(("Milk", [(Store.Tesco, CandidateStatus.Proposed, 100)]));
        PrepareHangfire();
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = await FleetQueue.RunAsync(["--review-hours", "24", "--failed-hours", "0"], Config(ConnectionString), stdout, stderr);

        exit.Should().Be(0, stderr.ToString());
        stderr.ToString().Should().BeEmpty();
        var lines = stdout.ToString().TrimEnd().Split('\n');
        lines.Should().ContainSingle();
        using var doc = JsonDocument.Parse(lines[0]);
        var root = doc.RootElement;
        root.GetProperty("schema").GetString().Should().Be("basket-fleet-queue.v1");
        root.GetProperty("generated_epoch").GetInt64().Should().BeGreaterThan(0);
        var queues = root.GetProperty("queues").EnumerateArray().ToList();
        queues.Select(q => q.GetProperty("queue").GetString()).Should().Equal("match-review", "failed-jobs");
        var review = queues[0];
        review.GetProperty("count").GetInt32().Should().Be(1);
        review.GetProperty("oldest_epoch").GetInt64().Should().BeGreaterThan(0);
        review.GetProperty("waiting_on").GetString().Should().Be("person");
        review.GetProperty("stalled_after_hours").GetInt32().Should().Be(24);
        var item = review.GetProperty("stalled")[0];
        item.GetProperty("id").GetString().Should().StartWith("basket-db:match/");
        item.GetProperty("profile").GetProperty("id").GetString().Should().Be("life");
        item.GetProperty("since").GetInt64().Should().Be(review.GetProperty("oldest_epoch").GetInt64());
    }

    [Theory]
    [InlineData("--nope")]
    [InlineData("--review-hours")]
    [InlineData("--review-hours", "soon")]
    public async Task A_bad_argument_prints_nothing_and_fails(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = await FleetQueue.RunAsync(args, Config("Host=127.0.0.1;Port=1;Username=x;Password=x;Database=x"), stdout, stderr);

        exit.Should().Be(1);
        stdout.ToString().Should().BeEmpty();
        stderr.ToString().Should().StartWith("fleet-queue: ArgumentException");
    }

    [Fact]
    public async Task An_unreadable_database_prints_nothing_and_fails_and_never_creates_the_job_schema()
    {
        // Hangfire never started on this database, so its schema is missing: the command must say it could not read, not make the schema.
        await using var bare = new BasketFactory();
        await bare.OwnerAsync();
        var connection = bare.Services.GetRequiredService<IConfiguration>().GetConnectionString("Default")!;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = await FleetQueue.RunAsync([], Config(connection), stdout, stderr);

        exit.Should().Be(1);
        stdout.ToString().Should().BeEmpty();
        stderr.ToString().Should().StartWith("fleet-queue: ");
        await using var raw = new NpgsqlConnection(connection);
        await raw.OpenAsync();
        await using var command = new NpgsqlCommand("select count(*) from information_schema.schemata where schema_name = 'hangfire'", raw);
        ((long)(await command.ExecuteScalarAsync())!).Should().Be(0);
    }

    private static IConfiguration Config(string connection) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = connection }).Build();

    /// <summary>Hangfire's own tables on the test database, made the way the app makes them when it starts.</summary>
    private JobStorage PrepareHangfire()
    {
        GlobalConfiguration.Configuration.UsePostgreSqlStorage(storage => storage.UseNpgsqlConnection(ConnectionString));
        return JobStorage.Current;
    }

    /// <summary>Starts the recurring job's run now and leaves it in the Failed state, as <c>[AutomaticRetry(Attempts = 0)]</c> does.</summary>
    private static void FailLastRun(JobStorage storage, RecurringJobManager manager, string recurringId, Exception error) =>
        ChangeLastRun(storage, manager, recurringId, new FailedState(error));

    private static void SucceedLastRun(JobStorage storage, RecurringJobManager manager, string recurringId) =>
        ChangeLastRun(storage, manager, recurringId, new SucceededState(null, 1, 1));

    private static void ChangeLastRun(JobStorage storage, RecurringJobManager manager, string recurringId, IState state)
    {
        manager.Trigger(recurringId);
        using var connection = storage.GetConnection();
        var jobId = connection.GetRecurringJobs().Single(j => j.Id == recurringId).LastJobId!;
        new BackgroundJobStateChanger().ChangeState(new StateChangeContext(storage, connection, jobId, state));
    }

    /// <summary>The ids of every recurring job in the storage, so a test starts from none.</summary>
    private sealed class RecurringJobManagerIds(JobStorage storage)
    {
        public IReadOnlyList<string> All()
        {
            using var connection = storage.GetConnection();
            return connection.GetRecurringJobs().Select(j => j.Id).ToList();
        }
    }
}
