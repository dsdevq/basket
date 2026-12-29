using Basket.Api.Guess;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Basket.Tests.Support;

/// <summary>The app with a Guess key configured (an invented one: nothing here reaches the Claude API) and the recorded model standing in for it.</summary>
public class GuessFactoryBase : BasketFactory
{
    public RecordedGuessModel Model { get; } = new("guess-zorbel.json");

    /// <summary>The usage log of this host only: the shared log capture can miss a line when parallel hosts swap Serilog's logger.</summary>
    public UsageLog Usage { get; } = new();

    public virtual int DailyCap => 20;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Anthropic:ApiKey", "sk-test-not-a-real-key");
        builder.UseSetting("Guess:DailyCap", DailyCap.ToString());
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IGuessModel>();
            services.AddSingleton<IGuessModel>(Model);
            services.AddSingleton<ILogger<GuessUsage>>(Usage);
        });
    }
}

public sealed class GuessFactory : GuessFactoryBase;

public sealed class UsageLog : ILogger<GuessUsage>
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

    public IReadOnlyCollection<string> Lines => _lines.ToArray();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        _lines.Enqueue(formatter(state, exception));
}
