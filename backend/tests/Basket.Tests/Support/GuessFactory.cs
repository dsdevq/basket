using Basket.Api.Guess;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Basket.Tests.Support;

/// <summary>The app with a Guess key configured (an invented one: nothing here reaches the Claude API) and the recorded model standing in for it.</summary>
public class GuessFactoryBase : BasketFactory
{
    public RecordedGuessModel Model { get; } = new("guess-zorbel.json");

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
        });
    }
}

public sealed class GuessFactory : GuessFactoryBase;
