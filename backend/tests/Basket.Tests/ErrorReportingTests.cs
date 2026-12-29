using System.Net.Http.Json;
using Basket.Tests.Support;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Sentry;
using Sentry.AspNetCore;
using Sentry.Extensibility;
using Sentry.Protocol.Envelopes;

namespace Basket.Tests;

/// <summary>
/// The plan's acceptance for the backend: a deliberate exception, unhandled in a request or logged at Error, reaches the
/// tracker as one event with the deployed release and no personal data. The tracker is a stand-in transport.
/// </summary>
public class ErrorReportingTests(ErrorReportingTests.ReportingHost host) : IClassFixture<ErrorReportingTests.ReportingHost>
{
    private const string Release = "795ae0ad6384e753a17a24894b19272f0de6cb3e";

    private readonly CapturingTransport _transport = host.Transport;
    private readonly ReportingFactory _factory = host.Factory;

    /// <summary>
    /// One host for the class: the SDK's hub is process-wide, and a second host starting after the first one closed it
    /// does not get a working hub back, so every test shares the one that was started once.
    /// </summary>
    public sealed class ReportingHost : IAsyncLifetime
    {
        public CapturingTransport Transport { get; } = new();

        public ReportingFactory Factory { get; private set; } = null!;

        public Task InitializeAsync()
        {
            Factory = new ReportingFactory(Transport);
            Factory.CreateClient();
            return Task.CompletedTask;
        }

        public async Task DisposeAsync()
        {
            await Factory.DisposeAsync();
            SentrySdk.Close();
        }
    }

    [Fact]
    public async Task An_unhandled_exception_in_a_request_is_one_event_without_the_caller_s_details()
    {
        _transport.Clear();
        var client = _factory.NewBrowser();
        client.DefaultRequestHeaders.Add("Authorization", "Bearer abc.def.ghi");

        // The in-memory server hands the exception to the caller where a real host would answer 500.
        await Assert.ThrowsAsync<DeliberateTestException>(() => client.GetAsync("/boom?email=jane.doe@example.com"));
        await SentrySdk.FlushAsync(TimeSpan.FromSeconds(30));

        var events = _transport.Events;
        var single = Assert.Single(events);
        Assert.Contains("DeliberateTestException", single);
        Assert.Contains(Release, single);
        Assert.DoesNotContain("jane.doe", single);
        Assert.DoesNotContain("abc.def.ghi", single);
    }

    [Fact]
    public async Task An_error_level_log_line_is_one_event_and_a_warning_is_none()
    {
        _transport.Clear();
        // This host's own Serilog logger: ILoggerFactory writes to Serilog's static logger, which belongs to whichever test host was built last.
        var log = _factory.Services.GetRequiredService<Serilog.ILogger>();

        log.Warning("retrying the Lidl Plus refresh");
        log.Error(new InvalidOperationException("refresh refused"), "Lidl Plus refresh failed for {Who} with {Credential}", "jane.doe@example.com", "token=" + SecretShapes.Hex);
        await SentrySdk.FlushAsync(TimeSpan.FromSeconds(30));

        var single = Assert.Single(_transport.Events);
        Assert.Contains("Lidl Plus refresh failed", single);
        Assert.DoesNotContain("jane.doe", single);
        Assert.DoesNotContain(SecretShapes.Hex, single);
    }

    [Fact]
    public async Task The_page_is_told_where_to_report_and_may_connect_there()
    {
        var client = _factory.NewBrowser();

        var response = await client.GetAsync("/api/errors/reporter");

        var body = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        Assert.Equal("https://0123abcd@errors.example.ts.net:18898/3", body!["dsn"]);
        Assert.Equal(Release, body["release"]);
        Assert.Contains("connect-src 'self' https://errors.example.ts.net:18898", response.Headers.GetValues("Content-Security-Policy").Single());
    }

    private sealed class DeliberateTestException(string message) : Exception(message);

    public sealed class CapturingTransport : ITransport
    {
        private readonly List<string> _events = [];

        public void Clear()
        {
            lock (_events) { _events.Clear(); }
        }

        public IReadOnlyList<string> Events
        {
            get { lock (_events) { return [.. _events]; } }
        }

        public async Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
        {
            if (!envelope.Items.Any(item => item.TryGetType() == "event"))
            {
                return;
            }

            using var stream = new MemoryStream();
            await envelope.SerializeAsync(stream, null, cancellationToken);
            lock (_events)
            {
                _events.Add(System.Text.Encoding.UTF8.GetString(stream.ToArray()));
            }
        }
    }

    public sealed class ReportingFactory(ITransport transport) : BasketFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Errors:Dsn", "https://0123abcd@bugsink.test/3");
            builder.UseSetting("Errors:BrowserDsn", "https://0123abcd@errors.example.ts.net:18898/3");
            builder.UseSetting("Errors:Release", Release);
            builder.ConfigureTestServices(services =>
            {
                services.Configure<SentryAspNetCoreOptions>(options => options.Transport = transport);
                services.AddTransient<Microsoft.AspNetCore.Hosting.IStartupFilter, BoomFilter>();
            });
        }
    }

    private sealed class BoomFilter : Microsoft.AspNetCore.Hosting.IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Map("/boom", branch => branch.Run(_ => throw new DeliberateTestException("Deliberate test exception from the backend test")));
            next(app);
        };
    }
}
