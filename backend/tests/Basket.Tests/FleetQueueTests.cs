using System.Text.Json;
using Basket.Api.Data;
using Basket.Api.Infrastructure;
using Basket.Api.LidlPlus;
using Basket.Api.Prices;
using Basket.Tests.Support;
using FluentAssertions;
using System.Reflection;
using Hangfire;
using Hangfire.Common;
using Hangfire.PostgreSql;
using Hangfire.States;
using Hangfire.Storage;
using Hangfire.Storage.Monitoring;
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
            ("Milk", [(Store.Lidl, CandidateStatus.Proposed, 100), (Store.Aldi, CandidateStatus.Proposed, 10)]),
            ("Bread", [(Store.Dunnes, CandidateStatus.Proposed, 5)]),
            ("Butter", [(Store.Lidl, CandidateStatus.Rejected, 500)]),
            ("Eggs", []));

        var now = DateTimeOffset.UtcNow;
        var queue = await _factory.WithDb(db => FleetQueue.ReviewAsync(db, now, Thresholds.ReviewHours, CancellationToken.None));

        queue.Queue.Should().Be("match-review");
        queue.Count.Should().Be(1, "a rejected proposal, a shop left off the lists and a product with none are not waiting on anyone");
        queue.WaitingOn.Should().Be("person");
        queue.OldestEpoch.Should().BeInRange(now.AddHours(-100).ToUnixTimeSeconds() - 5, now.AddHours(-100).ToUnixTimeSeconds() + 5);
        queue.Stalled.Should().ContainSingle("only Milk has waited past the 72 hours");
        var milk = queue.Stalled[0];
        milk.Title.Should().Be("Milk");
        milk.Id.Should().StartWith("basket-db:match/");
        milk.Detail.Should().Be("2 open proposals for Aldi, Lidl");
        milk.Owner.Should().Be("life");
        milk.State.Should().Be("input-required");
        milk.Profile.Should().Be(new FleetProfile("life", 1));
        milk.Since.Should().Be(queue.OldestEpoch);
    }

    [Fact]
    public async Task An_empty_review_queue_has_no_oldest_and_nothing_stalled()
    {
        await SeedReviewAsync(("Milk", [(Store.Lidl, CandidateStatus.Rejected, 500)]));

        var queue = await _factory.WithDb(db => FleetQueue.ReviewAsync(db, DateTimeOffset.UtcNow, 72, CancellationToken.None));

        queue.Count.Should().Be(0);
        queue.OldestEpoch.Should().BeNull();
        queue.Stalled.Should().BeEmpty();
    }

    [Fact]
    public void A_recurring_job_whose_last_run_failed_is_a_failed_item_until_a_later_run_succeeds()
    {
        var (storage, manager) = FreshJobs();
        PricePullJob.Schedule(manager);
        LidlReceiptsJob.Schedule(manager);
        var now = DateTimeOffset.UtcNow;
        FailLastRun(storage, manager, PricePullJob.Id, new InvalidOperationException("secret=hunter2 at https://shop.example/?token=abc"), now);
        SucceedLastRun(storage, manager, LidlReceiptsJob.Id);

        var fresh = FleetQueue.FailedJobs(storage, now, Thresholds.FailedHours);

        fresh.Queue.Should().Be("failed-jobs");
        fresh.Count.Should().Be(1, "the Lidl receipts run's last run succeeded");
        fresh.WaitingOn.Should().Be("next-run");
        fresh.OldestEpoch.Should().Be(now.ToUnixTimeSeconds());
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
    public void A_job_that_fails_night_after_night_is_dated_from_the_first_failure_of_the_streak()
    {
        var (storage, manager) = FreshJobs();
        PricePullJob.Schedule(manager);
        var now = DateTimeOffset.UtcNow;
        // Five nights ago a run failed, then the runs between succeeded (Hangfire has since expired them); the last two nights failed.
        FailLastRun(storage, manager, PricePullJob.Id, new InvalidOperationException("x"), now.AddHours(-120));
        FailLastRun(storage, manager, PricePullJob.Id, new InvalidOperationException("x"), now.AddHours(-24));
        FailLastRun(storage, manager, PricePullJob.Id, new TimeoutException("x"), now);

        var queue = FleetQueue.FailedJobs(storage, now.AddHours(7), Thresholds.FailedHours);

        queue.Count.Should().Be(1, "one job, however many of its runs failed");
        var item = queue.Stalled.Should().ContainSingle("the streak began 31 hours ago, though the last run failed only 7 hours ago").Subject;
        item.Since.Should().Be(now.AddHours(-24).ToUnixTimeSeconds(), "the failure five nights ago was followed by nights that did not fail");
        item.Detail.Should().Be("the last run failed with System.TimeoutException");

        SucceedLastRun(storage, manager, PricePullJob.Id);
        FleetQueue.FailedJobs(storage, now.AddHours(7), Thresholds.FailedHours).Count.Should().Be(0);
    }

    [Fact]
    public void Failed_runs_from_an_old_streak_are_not_read_and_do_not_change_the_date()
    {
        var (storage, manager) = FreshJobs();
        PricePullJob.Schedule(manager);
        var now = DateTimeOffset.UtcNow;
        // A month ago the pull failed 20 nights running; Hangfire never expires a failed run, so all 20 are still there.
        for (var night = 0; night < 20; night++)
        {
            FailLastRun(storage, manager, PricePullJob.Id, new InvalidOperationException("x"), now.AddDays(-50 + night));
        }

        FailLastRun(storage, manager, PricePullJob.Id, new InvalidOperationException("x"), now.AddHours(-24));
        FailLastRun(storage, manager, PricePullJob.Id, new TimeoutException("x"), now);
        var counting = new CountingStorage(storage);

        var queue = FleetQueue.FailedJobs(counting, now.AddHours(7), Thresholds.FailedHours);

        queue.Stalled.Should().ContainSingle().Subject.Since.Should().Be(now.AddHours(-24).ToUnixTimeSeconds(), "the old streak ended weeks before this one began");
        counting.JobDetailsReads.Should().BeLessThan(5, "only the current streak's runs are read, not the 20 failed runs of the old one");
    }

    [Fact]
    public void A_job_on_hangfires_default_retries_is_a_failed_item_while_it_waits_for_its_next_attempt()
    {
        var (storage, manager) = FreshJobs();
        PricePullJob.Schedule(manager);
        LidlReceiptsJob.Schedule(manager);
        var now = DateTimeOffset.UtcNow;
        // This job keeps Hangfire's automatic retries: a failure leaves the run Scheduled for its next attempt, not Failed.
        FailLastRun(storage, manager, LidlReceiptsJob.Id, new InvalidOperationException("x"), now.AddHours(-2));
        ChangeLastRun(storage, manager, PricePullJob.Id, new ScheduledState(TimeSpan.FromHours(1)));
        using (var connection = storage.GetConnection())
        {
            connection.GetRecurringJobs().Single(j => j.Id == LidlReceiptsJob.Id).LastJobState.Should().Be("Scheduled");
        }

        var queue = FleetQueue.FailedJobs(storage, now, Thresholds.FailedHours);

        queue.Stalled.Should().BeEmpty();
        queue.Count.Should().Be(1, "a run scheduled for later that never failed is not waiting on a fix");
        queue.OldestEpoch.Should().Be(now.AddHours(-2).ToUnixTimeSeconds());
        var stalled = FleetQueue.FailedJobs(storage, now.AddHours(29), Thresholds.FailedHours).Stalled.Should().ContainSingle().Subject;
        stalled.Id.Should().Be($"hangfire:{LidlReceiptsJob.Id}");
        stalled.Detail.Should().Be("the last run failed with System.InvalidOperationException");

        SucceedLastRun(storage, manager, LidlReceiptsJob.Id);
        FleetQueue.FailedJobs(storage, now.AddHours(29), Thresholds.FailedHours).Count.Should().Be(0);
    }

    [Fact]
    public async Task The_command_prints_one_json_line_with_both_queues()
    {
        await SeedReviewAsync(("Milk", [(Store.Lidl, CandidateStatus.Proposed, 100)]));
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

    /// <summary>
    /// Starts a run of the recurring job and fails it, dated <paramref name="at"/> as if that night had come and gone; the job's retry
    /// filter decides what state the failure leaves it in.
    /// </summary>
    private void FailLastRun(JobStorage storage, RecurringJobManager manager, string recurringId, Exception error, DateTimeOffset at)
    {
        var jobId = ChangeLastRun(storage, manager, recurringId, new FailedState(error));
        using var raw = new NpgsqlConnection(ConnectionString);
        raw.Open();
        using var command = new NpgsqlCommand(
            "update hangfire.state set createdat = @at, data = jsonb_set(data::jsonb, '{FailedAt}', to_jsonb(@failedAt::text)) where jobid = @job and name = 'Failed'", raw);
        command.Parameters.AddWithValue("at", at.UtcDateTime);
        command.Parameters.AddWithValue("failedAt", JobHelper.SerializeDateTime(at.UtcDateTime));
        command.Parameters.AddWithValue("job", long.Parse(jobId));
        command.ExecuteNonQuery().Should().Be(1);
    }

    private static void SucceedLastRun(JobStorage storage, RecurringJobManager manager, string recurringId) =>
        ChangeLastRun(storage, manager, recurringId, new SucceededState(null, 1, 1));

    private static string ChangeLastRun(JobStorage storage, RecurringJobManager manager, string recurringId, IState state)
    {
        manager.Trigger(recurringId);
        using var connection = storage.GetConnection();
        var jobId = connection.GetRecurringJobs().Single(j => j.Id == recurringId).LastJobId!;
        new BackgroundJobStateChanger().ChangeState(new StateChangeContext(storage, connection, jobId, state));
        return jobId;
    }

    /// <summary>Hangfire's storage, counting how many runs the queue reads in full.</summary>
    private sealed class CountingStorage(JobStorage inner) : JobStorage
    {
        public int JobDetailsReads { get; private set; }

        public override IStorageConnection GetConnection() => inner.GetConnection();

        public override IMonitoringApi GetMonitoringApi()
        {
            var proxy = DispatchProxy.Create<IMonitoringApi, CountingMonitoring>();
            ((CountingMonitoring)(object)proxy).Attach(inner.GetMonitoringApi(), () => JobDetailsReads++);
            return proxy;
        }
    }

    public class CountingMonitoring : DispatchProxy
    {
        private IMonitoringApi _inner = null!;
        private Action _onJobDetails = null!;

        public void Attach(IMonitoringApi inner, Action onJobDetails) => (_inner, _onJobDetails) = (inner, onJobDetails);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IMonitoringApi.JobDetails))
            {
                _onJobDetails();
            }

            return targetMethod.Invoke(_inner, args);
        }
    }

    /// <summary>Hangfire's storage with no recurring job and no failed run left from another test.</summary>
    private (JobStorage Storage, RecurringJobManager Manager) FreshJobs()
    {
        var storage = PrepareHangfire();
        var manager = new RecurringJobManager(storage);
        using var connection = storage.GetConnection();
        foreach (var job in connection.GetRecurringJobs())
        {
            manager.RemoveIfExists(job.Id);
        }

        var monitoring = storage.GetMonitoringApi();
        var client = new BackgroundJobClient(storage);
        foreach (var failed in monitoring.FailedJobs(0, (int)monitoring.FailedCount()))
        {
            client.Delete(failed.Key);
        }

        return (storage, manager);
    }
}
