using System.Text.RegularExpressions;
using Basket.Api.Auth;
using Microsoft.Extensions.Options;

namespace Basket.Api.Infrastructure;

/// <summary>
/// CSRF defence for the cookie-authenticated API, on top of the SameSite=Strict session cookie: a state-changing
/// request must name an allowed origin. Browsers always send Origin on such requests, so a missing one is refused.
/// </summary>
public sealed partial class OriginCheckMiddleware(RequestDelegate next, IOptions<AuthOptions> options)
{
    public Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        var unsafeMethod = !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)
            && !HttpMethods.IsOptions(request.Method);
        if (unsafeMethod && request.Path.StartsWithSegments("/api") && !IsMachine(request)
            && !options.Value.IsAllowedOrigin(request.Headers.Origin.ToString()))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }

        return next(context);
    }

    /// <summary>
    /// The fleet identity is a program, not a page: it sends no Origin and signs with a bearer token. The catalog
    /// add (<c>POST /api/products</c>), the store-page link (<c>PUT /api/products/{id}/stores/{store}</c>), the barcode
    /// (<c>PUT /api/products/{id}/barcode</c>) and the match proposals (<c>POST /api/products/{id}/candidates</c>) take the
    /// bearer path only when the request carries a bearer header, and then ignore the cookie entirely; a cross-site page
    /// cannot set that header, so there is nothing for a forged request to ride on. No other product route is skipped.
    /// </summary>
    private static bool IsMachine(HttpRequest request) =>
        FleetAgent.HasBearer(request) && IsFleetCatalogWrite(request);

    private static bool IsFleetCatalogWrite(HttpRequest request)
    {
        var path = (request.Path.Value ?? string.Empty).TrimEnd('/');
        return (HttpMethods.IsPost(request.Method) && string.Equals(path, "/api/products", StringComparison.OrdinalIgnoreCase))
            || (HttpMethods.IsPut(request.Method) && StoreLinkPath().IsMatch(path))
            || (HttpMethods.IsPut(request.Method) && BarcodePath().IsMatch(path))
            || (HttpMethods.IsPost(request.Method) && CandidatesPath().IsMatch(path));
    }

    [GeneratedRegex("^/api/products/[0-9a-fA-F-]{36}/stores/[^/]+$")]
    private static partial Regex StoreLinkPath();

    [GeneratedRegex("^/api/products/[0-9a-fA-F-]{36}/barcode$")]
    private static partial Regex BarcodePath();

    [GeneratedRegex("^/api/products/[0-9a-fA-F-]{36}/candidates$")]
    private static partial Regex CandidatesPath();
}

/// <summary>Response headers for a public surface. The CSP is configuration so the theme script's hash can be pinned in it.</summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next, IOptions<SecurityOptions> options, IOptions<ErrorReportingOptions> errors)
{
    private readonly string _policy = WithConnectOrigin(options.Value.ContentSecurityPolicy, errors.Value.BrowserOrigin);

    /// <summary>The page's own connect-src plus the tracker's origin, so the browser reporter may post there and nowhere else.</summary>
    public static string WithConnectOrigin(string policy, string? origin)
    {
        if (origin is null)
        {
            return policy;
        }

        var directives = policy.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        var index = directives.FindIndex(d => d.StartsWith("connect-src ", StringComparison.Ordinal));
        if (index < 0)
        {
            directives.Add($"connect-src 'self' {origin}");
        }
        else
        {
            directives[index] += " " + origin;
        }

        return string.Join("; ", directives);
    }

    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var h = context.Response.Headers;
            h["Content-Security-Policy"] = _policy;
            h["X-Content-Type-Options"] = "nosniff";
            h["X-Frame-Options"] = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h["Cross-Origin-Opener-Policy"] = "same-origin";
            h["Permissions-Policy"] =
                "camera=(), microphone=(), geolocation=(), payment=(), usb=(), publickey-credentials-get=(self), publickey-credentials-create=(self)";
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                h.CacheControl = "no-store";
            }

            return Task.CompletedTask;
        });
        return next(context);
    }
}

public sealed class SecurityOptions
{
    public const string Section = "Security";

    public string ContentSecurityPolicy { get; set; } = "default-src 'self'";
}
