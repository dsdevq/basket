using System.ComponentModel.DataAnnotations;

namespace Basket.Api.Auth;

public sealed class AuthOptions
{
    public const string Section = "Auth";

    /// <summary>
    /// Origins the app is served from, scheme + host + port, the first being the public one. Every state-changing request
    /// must come from one of them.
    /// </summary>
    [Required, MinLength(1)]
    public string[] Origins { get; set; } = [];

    public string CookieName { get; set; } = "__Host-basket";

    public int SessionDays { get; set; } = 30;

    /// <summary>Requests per minute per client address on the sign-in endpoints.</summary>
    public int AuthRequestsPerMinute { get; set; } = 20;

    /// <summary>Requests per minute per client address on the price ingest endpoint (one batch a night is the norm).</summary>
    public int IngestRequestsPerMinute { get; set; } = 30;

    public string PublicOrigin => Origins[0].TrimEnd('/');

    public bool IsAllowedOrigin(string? origin) =>
        !string.IsNullOrEmpty(origin)
        && Origins.Any(o => string.Equals(o.TrimEnd('/'), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
}
