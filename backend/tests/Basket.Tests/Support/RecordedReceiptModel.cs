using System.Net;
using System.Text;
using System.Text.Json;

namespace Basket.Tests.Support;

/// <summary>
/// The Messages API as the receipt reader meets it: an HTTP handler that answers every request with a recorded response
/// (Fixtures/receipt-answer.json) and keeps what it was sent, so a test reads exactly what would have left basket.
/// </summary>
public sealed class RecordedReceiptModel(string fixture) : HttpMessageHandler
{
    private readonly string _answer = Fixtures.Read(fixture);

    public List<(Uri? Uri, string ApiKey, JsonElement Body)> Requests { get; } = [];

    /// <summary>Set to answer the next requests with this status instead of the recording.</summary>
    public HttpStatusCode? Fail { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement.Clone();
        lock (Requests)
        {
            Requests.Add((request.RequestUri, request.Headers.GetValues("x-api-key").Single(), body));
        }

        return Fail is { } status
            ? new HttpResponseMessage(status) { Content = new StringContent("{}", Encoding.UTF8, "application/json") }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_answer, Encoding.UTF8, "application/json") };
    }
}
