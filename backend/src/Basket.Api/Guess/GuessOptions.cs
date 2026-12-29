namespace Basket.Api.Guess;

/// <summary>
/// The Guess settings (<c>Guess:*</c>). The key (<c>Anthropic:ApiKey</c>) is not here: with none configured basket registers no
/// provider and the button is hidden.
/// </summary>
public sealed class GuessOptions
{
    public const string Section = "Guess";

    /// <summary>The model the Claude provider asks; any model id the API serves.</summary>
    public string Model { get; set; } = "claude-opus-5-5";

    /// <summary>Most model calls a day (a day in the region's time zone); a cached answer costs none.</summary>
    public int DailyCap { get; set; } = 20;

    /// <summary>How long a tap waits for the model before it answers that it could not.</summary>
    public int TimeoutSeconds { get; set; } = 12;

    /// <summary>Most requests to the model in one guess, tool turns included.</summary>
    public int MaxTurns { get; set; } = 5;

    public int CacheDays { get; set; } = 30;
}

public static class GuessRegistration
{
    /// <summary>
    /// Registers the Guess settings and its catalogue; the Claude provider only when <c>Anthropic:ApiKey</c> is set, so an install
    /// with no key has no provider and no button. Another provider is another <see cref="IProductGuesser"/> registered here.
    /// </summary>
    public static IServiceCollection AddGuess(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<GuessOptions>(configuration.GetSection(GuessOptions.Section));
        services.AddScoped<IGuessCatalogue, GuessCatalogue>();
        var key = configuration["Anthropic:ApiKey"];
        if (!string.IsNullOrWhiteSpace(key))
        {
            var options = configuration.GetSection(GuessOptions.Section).Get<GuessOptions>() ?? new GuessOptions();
            services.AddSingleton<IGuessModel>(_ => new ClaudeMessages(new Anthropic.AnthropicClient { ApiKey = key }, options.Model));
            services.AddScoped<IProductGuesser>(sp => new ClaudeGuesser(sp.GetRequiredService<IGuessModel>(), sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<GuessOptions>>().Value));
        }

        return services;
    }
}
