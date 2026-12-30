using System.Text.RegularExpressions;
using Sentry;

namespace Basket.Api.Infrastructure;

/// <summary>
/// Where errors are reported (docs/decisions.md "Error reporting"). <see cref="Dsn"/> is the server's address in the shared
/// tracker; <see cref="BrowserDsn"/> is the same project's address as a browser reaches it. Both are deploy secrets, and
/// with <see cref="Dsn"/> empty nothing is registered and nothing is sent, so a local run and the tests need no branch.
/// </summary>
public sealed class ErrorReportingOptions
{
    public const string Section = "Errors";

    public string? Dsn { get; set; }

    public string? BrowserDsn { get; set; }

    /// <summary>The deployed commit: the same value on the server and in the browser, so an issue names the build it came from.</summary>
    public string? Release { get; set; }

    public string Environment { get; set; } = "production";

    public bool Enabled => !string.IsNullOrWhiteSpace(Dsn);

    /// <summary>The browser's address, or null when the page should report nothing.</summary>
    public string? PageDsn => string.IsNullOrWhiteSpace(BrowserDsn) ? null : BrowserDsn.Trim();

    /// <summary>The tracker's origin (scheme, host, port) the page connects to, or null without a usable browser DSN.</summary>
    public string? BrowserOrigin => Uri.TryCreate(PageDsn, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
        ? $"{uri.Scheme}://{uri.Authority}"
        : null;
}

/// <summary>
/// Sentry's options for this app, and the scrubber every event passes before it leaves. The tracker is shared with other
/// projects and kept for good, so an event carries names, places and counts only: no user, no address, no request body,
/// cookie, header or query string, and nothing shaped like a token, card or account number, an email or an amount.
/// </summary>
public static partial class ErrorReporting
{
    public const string Redacted = "[redacted]";

    /// <summary>
    /// Registers Sentry's options. <c>SendDefaultPii</c> stays off, which keeps the user, the client address and the
    /// cookies out; the scrubber is the second wall for what the SDK still collects (messages, log properties, URLs).
    /// </summary>
    public static void Configure(SentryOptions options, ErrorReportingOptions settings)
    {
        options.Dsn = settings.Dsn;
        options.Release = settings.Release;
        options.Environment = settings.Environment;
        options.SendDefaultPii = false;
        options.AutoSessionTracking = false;
        options.TracesSampleRate = 0;
        options.ServerName = "basket";
        options.SetBeforeSend((e, _) => Scrub(e));
        options.SetBeforeBreadcrumb((b, _) => Scrub(b));
    }

    /// <summary>
    /// `dotnet Basket.Api.dll report-test`: sends one deliberate exception through the real configuration and waits for the
    /// tracker's answer, so a person or a check after a deploy can see the tracker receives this deployment's errors.
    /// Exit 0 when the tracker took it, 1 when reporting is off, 2 when the tracker could not be reached or refused it.
    /// </summary>
    public const string TestCommand = "report-test";

    public static int RunTest(ErrorReportingOptions settings, TextWriter output)
    {
        if (!settings.Enabled)
        {
            output.WriteLine("report-test: Errors:Dsn is not set, nothing was sent.");
            return 1;
        }

        var options = new SentryOptions();
        Configure(options, settings);
        // The SDK logs a failed send and carries on, so the tracker's answer is read where the request leaves.
        var answer = new TrackerAnswer();
        options.CreateHttpMessageHandler = () => answer;
        // Its own client rather than SentrySdk.Init: the process-wide hub belongs to a web host, and the tests run one beside this.
        using (var client = new SentryClient(options))
        {
            client.CaptureException(new InvalidOperationException("Deliberate test exception from basket's report-test command"));
            client.FlushAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        }

        if (answer.Taken)
        {
            output.WriteLine("report-test: one test exception sent.");
            return 0;
        }

        output.WriteLine($"report-test: the tracker did not take the test exception ({answer.Failure ?? "no answer within 10 seconds"}).");
        return 2;
    }

    /// <summary>The innermost handler of the SDK's requests to the tracker: it keeps the tracker's answer to the last one.</summary>
    private sealed class TrackerAnswer() : DelegatingHandler(new HttpClientHandler())
    {
        public bool Taken { get; private set; }

        public string? Failure { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                var response = await base.SendAsync(request, cancellationToken);
                Taken = response.IsSuccessStatusCode;
                Failure = Taken ? null : $"it answered {(int)response.StatusCode} {response.ReasonPhrase}";
                return response;
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
            {
                Taken = false;
                Failure = $"{e.GetType().Name}: {e.Message}";
                throw;
            }
        }
    }

    /// <summary>The event with every free-text and keyed value scrubbed, or the event itself, changed in place.</summary>
    public static SentryEvent Scrub(SentryEvent e)
    {
        e.User = new SentryUser();
        e.ServerName = null;
        if (e.Request is { } request)
        {
            request.Cookies = null;
            request.Data = null;
            request.QueryString = null;
            request.Headers.Clear();
            request.Env.Clear();
            request.Url = request.Url is null ? null : ScrubUrl(request.Url);
        }

        if (e.Message is { } message)
        {
            message.Message = message.Message is null ? null : ScrubText(message.Message);
            message.Formatted = message.Formatted is null ? null : ScrubText(message.Formatted);
            message.Params = null;
        }

        if (e.SentryExceptions is { } exceptions)
        {
            foreach (var exception in exceptions)
            {
                exception.Value = exception.Value is null ? null : ScrubText(exception.Value);
            }
        }

        foreach (var key in e.Extra.Keys.ToList())
        {
            e.SetExtra(key, ScrubValue(key, e.Extra[key]));
        }

        foreach (var tag in e.Tags.ToList())
        {
            e.SetTag(tag.Key, IsSensitiveKey(tag.Key) ? Redacted : ScrubText(tag.Value));
        }

        return e;
    }

    /// <summary>A breadcrumb with its message, its data and a URL in it scrubbed.</summary>
    public static Breadcrumb Scrub(Breadcrumb b) => new(
        b.Message is null ? "" : ScrubText(b.Message),
        b.Type ?? "default",
        b.Data?.ToDictionary(pair => pair.Key, pair => (string)(IsSensitiveKey(pair.Key) ? Redacted : IsUrlKey(pair.Key) ? ScrubUrl(pair.Value) : ScrubText(pair.Value))),
        b.Category,
        b.Level);

    private static object? ScrubValue(string key, object? value) => value switch
    {
        null => null,
        _ when IsSensitiveKey(key) => Redacted,
        string text => ScrubText(text),
        IEnumerable<KeyValuePair<string, object?>> pairs => pairs.ToDictionary(p => p.Key, p => ScrubValue(p.Key, p.Value)),
        System.Collections.IEnumerable items and not string => items.Cast<object?>().Select(item => ScrubValue(key, item)).ToList(),
        IFormattable number => ScrubText(number.ToString(null, System.Globalization.CultureInfo.InvariantCulture)),
        _ => ScrubText(value.ToString() ?? ""),
    };

    /// <summary>Drops the query string and fragment; origin and path stay, and an id in the path goes through <see cref="ScrubText"/>.</summary>
    public static string ScrubUrl(string url)
    {
        var cut = url.IndexOfAny(['?', '#']);
        return ScrubText(cut < 0 ? url : url[..cut]);
    }

    public static string ScrubText(string text)
    {
        text = Jwt().Replace(text, Redacted);
        text = Bearer().Replace(text, "Bearer " + Redacted);
        text = SensitivePair().Replace(text, m => m.Groups[1].Value + m.Groups[2].Value + Redacted);
        text = Email().Replace(text, Redacted);
        text = Iban().Replace(text, Redacted);
        text = Amount().Replace(text, Redacted);
        text = DigitRun().Replace(text, Redacted);
        return OpaqueToken().Replace(text, m => !Guid.TryParse(m.Value, out _) && m.Value.Any(char.IsDigit) && m.Value.Any(char.IsLetter) ? Redacted : m.Value);
    }

    private static bool IsSensitiveKey(string key) => SensitiveKey().IsMatch(key);

    private static bool IsUrlKey(string key) => key.Contains("url", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"eyJ[\w-]{5,}\.[\w-]{5,}\.[\w-]*")]
    private static partial Regex Jwt();

    [GeneratedRegex(@"Bearer\s+\S+", RegexOptions.IgnoreCase)]
    private static partial Regex Bearer();

    [GeneratedRegex(@"(?i)\b((?:access_|refresh_|id_)?token|secret|password|passwd|authorization|api[-_]?key|cookie|code|card(?:number)?|iban)([""']?\s*[:=]\s*[""']?)(?:Bearer\s+)?[^\s""'&,;}]+")]
    private static partial Regex SensitivePair();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+")]
    private static partial Regex Email();

    [GeneratedRegex(@"\b[A-Z]{2}\d{2}(?: ?[A-Z0-9]){11,30}\b")]
    private static partial Regex Iban();

    [GeneratedRegex(@"[€$£]\s?\d[\d.,]*|\b\d[\d.,]*\s?(?:EUR|USD|GBP|€|\$|£)")]
    private static partial Regex Amount();

    [GeneratedRegex(@"\b\d(?:[ -]?\d){7,}\b")]
    private static partial Regex DigitRun();

    [GeneratedRegex(@"\b[A-Za-z0-9_-]{32,}\b")]
    private static partial Regex OpaqueToken();

    [GeneratedRegex(@"(?i)token|secret|password|passwd|authorization|cookie|api[-_]?key|card|iban|email|phone|address")]
    private static partial Regex SensitiveKey();
}
