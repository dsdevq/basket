using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Basket.Api.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Basket.Tests;

/// <summary>
/// `dotnet Basket.Api.dll report-test`, the proof after a deploy that the tracker receives this deployment's errors
/// (docs/decisions.md "Error reporting to the shared tracker", Proof). A check reads its exit code, so the code is 0 only
/// once the tracker took the test exception, never when the tracker could not be reached or refused it. The tracker is a
/// local stand-in that answers an envelope as the shared tracker (Bugsink) does: 200 with the event's id for its project's
/// key, 403 for any other key.
/// </summary>
public sealed partial class ReportTestCommandTests
{
    private const string Release = "b44612c03f4df57a1be7012fa5756b1890d214bc";

    [Fact]
    public async Task A_test_exception_the_tracker_took_exits_0()
    {
        await using var tracker = await StandInTracker.StartAsync();

        var exit = ErrorReporting.RunTest(Settings(tracker.Dsn(StandInTracker.ProjectKey)), new StringWriter());

        Assert.Equal(0, exit);
        var envelope = Assert.Single(tracker.Envelopes);
        Assert.Contains(Release, envelope);
    }

    [Fact]
    public async Task A_tracker_refusing_the_key_exits_2_and_says_what_it_answered()
    {
        await using var tracker = await StandInTracker.StartAsync();
        var output = new StringWriter();

        var exit = ErrorReporting.RunTest(Settings(tracker.Dsn(Guid.NewGuid().ToString("N"))), output);

        Assert.Equal(2, exit);
        Assert.Empty(tracker.Envelopes);
        Assert.Contains("403", output.ToString());
    }

    [Fact]
    public void An_unreachable_tracker_exits_2()
    {
        // Bound but never listening: a connection to it is refused, and no other program can take the port meanwhile.
        using var closed = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        closed.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)closed.LocalEndPoint!).Port;

        var exit = ErrorReporting.RunTest(Settings($"http://{StandInTracker.ProjectKey}@127.0.0.1:{port}/{StandInTracker.Project}"), new StringWriter());

        Assert.Equal(2, exit);
    }

    private static ErrorReportingOptions Settings(string dsn) => new() { Dsn = dsn, Release = Release, Environment = "test" };

    /// <summary>One tracker project's envelope endpoint on a free loopback port.</summary>
    private sealed partial class StandInTracker : IAsyncDisposable
    {
        // Bugsink makes a project's key the same way: a random UUID, written as 32 hex digits in the DSN.
        public static readonly string ProjectKey = Guid.NewGuid().ToString("N");
        public const int Project = 5;

        private readonly WebApplication _app;
        private readonly List<string> _envelopes = [];

        private StandInTracker(WebApplication app) => _app = app;

        public IReadOnlyList<string> Envelopes
        {
            get { lock (_envelopes) { return [.. _envelopes]; } }
        }

        public string Dsn(string key) => $"http://{key}@{new Uri(_app.Urls.Single()).Authority}/{Project}";

        public static async Task<StandInTracker> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            var tracker = new StandInTracker(app);
            app.MapPost($"/api/{Project}/envelope/", tracker.IngestAsync);
            await app.StartAsync();
            return tracker;
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();

        // Bugsink takes the key from the X-Sentry-Auth header when the envelope's own header names no DSN, as .NET's does not.
        private async Task<IResult> IngestAsync(HttpRequest request)
        {
            if (SentryKey().Match(request.Headers["X-Sentry-Auth"].ToString()) is not { Success: true } key || key.Groups[1].Value != ProjectKey)
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var body = request.Headers.ContentEncoding == "gzip" ? new GZipStream(request.Body, CompressionMode.Decompress) : request.Body;
            var envelope = await new StreamReader(body).ReadToEndAsync();
            using var header = JsonDocument.Parse(envelope[..envelope.IndexOf('\n')]);
            lock (_envelopes)
            {
                _envelopes.Add(envelope);
            }

            return Results.Json(new { id = header.RootElement.GetProperty("event_id").GetString() });
        }

        [GeneratedRegex(@"sentry_key=([^,\s]+)")]
        private static partial Regex SentryKey();
    }
}
