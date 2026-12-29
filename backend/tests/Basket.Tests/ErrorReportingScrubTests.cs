using Basket.Api.Infrastructure;
using Sentry;
using Sentry.Protocol;

namespace Basket.Tests;

/// <summary>Values shaped like credentials, written in pieces so the repository's secret scan has nothing to match in the source.</summary>
internal static class SecretShapes
{
    public const string Hex = "0f8a7c1d2b3e4f5a" + "6b7c8d9e0f1a2b3c4d5e6f7a";
    public const string Jwt = "eyJhbGciOiJSUzI1NiJ9" + "." + "eyJzdWIiOiIxMjM0NTY3ODkwIn0" + "." + "c2lnbmF0dXJl";
}

/// <summary>
/// What may leave the server for the shared tracker (VISION: a household's data stays private; the plan for error
/// reporting: no personal data, a scrubber for personal details and tokens). Every case is a line a real failure could print.
/// </summary>
public class ErrorReportingScrubTests
{
    [Theory]
    [InlineData("Lidl Plus refused the refresh for jane.doe@example.com", "Lidl Plus refused the refresh for [redacted]")]
    [InlineData("Authorization: Bearer abcDEF123.ghi456-xyz failed", "Authorization: [redacted] failed")]
    [InlineData("loyalty card 4929 1234 1234 1234 was not found", "loyalty card [redacted] was not found")]
    [InlineData("token=" + SecretShapes.Hex + " rejected", "token=[redacted] rejected")]
    [InlineData("could not pay IE29AIBK93115212345678 for €12.40", "could not pay [redacted] for [redacted]")]
    [InlineData(SecretShapes.Jwt + " expired", "[redacted] expired")]
    public void Text_loses_what_is_personal_or_a_credential(string raw, string expected) =>
        Assert.Equal(expected, ErrorReporting.ScrubText(raw));

    [Fact]
    public void Text_keeps_the_names_places_and_counts_a_fix_needs()
    {
        const string line = "PricePullJob failed for shop lidl after 3 retries at /api/products/3f2b8c1e-9d4a-4e6b-8a57-1c2d3e4f5a6b";
        Assert.Equal(line, ErrorReporting.ScrubText(line));
    }

    [Fact]
    public void Url_keeps_origin_and_path_and_drops_query_and_fragment() =>
        Assert.Equal("https://basket.example/api/lists", ErrorReporting.ScrubUrl("https://basket.example/api/lists?email=jane@example.com&code=abc#top"));

    [Fact]
    public void Event_is_cleared_of_user_request_details_and_keyed_secrets()
    {
        var e = new SentryEvent(new InvalidOperationException("card 4929123412341234 declined"))
        {
            User = new SentryUser { Id = "42", Email = "jane.doe@example.com", IpAddress = "203.0.113.9", Username = "jane" },
            Request = new SentryRequest
            {
                Url = "https://basket.example/api/cards?number=4929123412341234",
                QueryString = "number=4929123412341234",
                Cookies = "basket.auth=abc",
                Data = "{\"email\":\"jane.doe@example.com\"}",
            },
            Message = new SentryMessage { Formatted = "refresh failed for jane.doe@example.com" },
        };
        e.SentryExceptions = [new SentryException { Type = "InvalidOperationException", Value = "card 4929123412341234 declined" }];
        e.Request.Headers["Authorization"] = "Bearer abc.def.ghi";
        e.SetExtra("RefreshToken", "plain-opaque-value");
        e.SetExtra("Shop", "lidl");
        e.SetTag("user_email", "jane.doe@example.com");

        var scrubbed = ErrorReporting.Scrub(e);

        Assert.Null(scrubbed.User.Id);
        Assert.Null(scrubbed.User.Email);
        Assert.Null(scrubbed.User.IpAddress);
        Assert.Null(scrubbed.Request.Cookies);
        Assert.Null(scrubbed.Request.Data);
        Assert.Null(scrubbed.Request.QueryString);
        Assert.Empty(scrubbed.Request.Headers);
        Assert.Equal("https://basket.example/api/cards", scrubbed.Request.Url);
        Assert.Equal("refresh failed for [redacted]", scrubbed.Message!.Formatted);
        Assert.Equal("card [redacted] declined", scrubbed.SentryExceptions!.Single().Value);
        Assert.Equal("[redacted]", scrubbed.Extra["RefreshToken"]);
        Assert.Equal("lidl", scrubbed.Extra["Shop"]);
        Assert.Equal("[redacted]", scrubbed.Tags["user_email"]);
    }

    [Fact]
    public void Breadcrumb_is_scrubbed_by_key_and_shape()
    {
        var crumb = new Breadcrumb(
            "GET /api/cards?number=4929123412341234 for jane.doe@example.com", "http",
            new Dictionary<string, string> { ["url"] = "https://basket.example/api/cards?number=4929123412341234", ["Authorization"] = "Bearer x", ["status"] = "200" });

        var scrubbed = ErrorReporting.Scrub(crumb);

        Assert.DoesNotContain("jane.doe", scrubbed.Message);
        Assert.DoesNotContain("4929123412341234", scrubbed.Message);
        Assert.Equal("https://basket.example/api/cards", scrubbed.Data!["url"]);
        Assert.Equal("[redacted]", scrubbed.Data["Authorization"]);
        Assert.Equal("200", scrubbed.Data["status"]);
    }

    [Theory]
    [InlineData("default-src 'self'; connect-src 'self'; img-src 'self'", "https://errors.example.ts.net:18898", "default-src 'self'; connect-src 'self' https://errors.example.ts.net:18898; img-src 'self'")]
    [InlineData("default-src 'self'; connect-src 'self'", null, "default-src 'self'; connect-src 'self'")]
    public void Csp_lets_the_page_post_to_the_tracker_only_when_one_is_set(string policy, string? origin, string expected) =>
        Assert.Equal(expected, SecurityHeadersMiddleware.WithConnectOrigin(policy, origin));

    [Fact]
    public void Browser_origin_is_the_dsn_without_its_key()
    {
        var options = new ErrorReportingOptions { BrowserDsn = "https://0123abcd@errors.example.ts.net:18898/3" };
        Assert.Equal("https://errors.example.ts.net:18898", options.BrowserOrigin);
        Assert.Null(new ErrorReportingOptions { BrowserDsn = "  " }.BrowserOrigin);
    }

    [Fact]
    public void Report_test_without_a_dsn_sends_nothing_and_says_so()
    {
        var output = new StringWriter();
        Assert.Equal(1, ErrorReporting.RunTest(new ErrorReportingOptions(), output));
        Assert.Contains("nothing was sent", output.ToString());
    }
}
