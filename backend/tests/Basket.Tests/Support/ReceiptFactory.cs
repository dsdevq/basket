using Basket.Api.Receipts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Basket.Tests.Support;

/// <summary>The app with a key configured (an invented one: nothing here reaches the Claude API) and the recorded model answering at the HTTP boundary.</summary>
public class ReceiptFactoryBase : BasketFactory
{
    public RecordedReceiptModel Model { get; } = new("receipt-answer.json");

    public virtual int DailyCap => 30;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Anthropic:ApiKey", "sk-test-not-a-real-key");
        builder.UseSetting("Receipts:DailyCap", DailyCap.ToString());
        builder.ConfigureTestServices(services =>
            services.AddHttpClient(ReceiptRegistration.ClientName).ConfigurePrimaryHttpMessageHandler(() => Model));
    }
}

public sealed class ReceiptFactory : ReceiptFactoryBase;

public sealed class CappedReceiptFactory : ReceiptFactoryBase
{
    public override int DailyCap => 2;
}
