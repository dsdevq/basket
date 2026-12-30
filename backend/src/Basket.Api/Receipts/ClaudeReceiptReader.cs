using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Basket.Api.Receipts;

/// <summary>
/// The model reader: one request to the Messages API with the photo and a single tool, <c>record_receipt</c>, that the model is
/// forced to call, so the answer is the tool's JSON input and never free text. It goes over a plain <see cref="HttpClient"/> so a
/// test can answer at the HTTP boundary. The photo leaves basket only in this request and is not kept anywhere.
/// </summary>
public sealed class ClaudeReceiptReader(HttpClient http, ReceiptOptions options) : IReceiptReader
{
    public const string ReaderId = "model";
    public const string Tool = "record_receipt";

    private static readonly string Prompt = LoadPrompt();

    private static readonly JsonNode InputSchema = JsonNode.Parse("""
        {
          "type": "object",
          "properties": {
            "lines": {
              "type": "array",
              "maxItems": 150,
              "items": {
                "type": "object",
                "properties": {
                  "name": { "type": "string", "description": "The product's name as printed" },
                  "quantity": { "type": "number", "description": "How many were bought; kilograms for a weighed line" },
                  "price": { "type": "number", "description": "What the whole line came to" }
                },
                "required": ["name", "quantity", "price"],
                "additionalProperties": false
              }
            },
            "total": { "type": ["number", "null"], "description": "The receipt's total" },
            "date": { "type": ["string", "null"], "description": "The receipt's date as YYYY-MM-DD" }
          },
          "required": ["lines", "total", "date"],
          "additionalProperties": false
        }
        """)!;

    public string Id => ReaderId;

    public string Name => "Claude Haiku";

    public async Task<ReceiptReading> ReadAsync(ReceiptImage image, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = options.Model,
            ["max_tokens"] = 4096,
            ["system"] = Prompt,
            ["tools"] = new JsonArray(new JsonObject
            {
                ["name"] = Tool,
                ["description"] = "Record the purchased lines, the total and the date of the receipt.",
                ["input_schema"] = InputSchema.DeepClone(),
            }),
            ["tool_choice"] = new JsonObject { ["type"] = "tool", ["name"] = Tool },
            ["messages"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray(
                    new JsonObject
                    {
                        ["type"] = "image",
                        ["source"] = new JsonObject
                        {
                            ["type"] = "base64",
                            ["media_type"] = image.MediaType,
                            ["data"] = Convert.ToBase64String(image.Bytes),
                        },
                    },
                    new JsonObject { ["type"] = "text", ["text"] = "Read this receipt." }),
            }),
        };

        JsonElement answer;
        try
        {
            using var response = await http.PostAsJsonAsync("v1/messages", body, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new ReceiptReadException("The model request failed with status " + (int)response.StatusCode);
            }

            answer = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            throw new ReceiptReadException("The model request failed: " + ex.GetType().Name, ex);
        }

        var usage = answer.TryGetProperty("usage", out var u)
            ? new ReceiptUsage(options.Model, Int(u, "input_tokens"), Int(u, "output_tokens"))
            : new ReceiptUsage(options.Model, 0, 0);

        if (!answer.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            throw new ReceiptReadException("The model answered nothing usable.");
        }

        foreach (var block in content.EnumerateArray())
        {
            if (block.TryGetProperty("type", out var type) && type.GetString() == "tool_use"
                && block.TryGetProperty("name", out var name) && name.GetString() == Tool
                && block.TryGetProperty("input", out var input))
            {
                return Parse(input, usage);
            }
        }

        throw new ReceiptReadException("The model did not read a receipt from the photo.");
    }

    /// <summary>A line with no name, a count that is not above zero or no price is dropped: nothing the model left half-read is offered as a line.</summary>
    private static ReceiptReading Parse(JsonElement input, ReceiptUsage usage)
    {
        var lines = new List<ReceiptLineRead>();
        if (input.TryGetProperty("lines", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                if (string.IsNullOrWhiteSpace(name) || !Number(item, "quantity", out var quantity) || !Number(item, "price", out var price) || quantity <= 0)
                {
                    continue;
                }

                lines.Add(new ReceiptLineRead(name, quantity, price));
            }
        }

        decimal? total = Number(input, "total", out var t) ? t : null;
        DateOnly? date = input.TryGetProperty("date", out var d) && d.ValueKind == JsonValueKind.String
            && DateOnly.TryParseExact(d.GetString(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day)
                ? day
                : null;
        return new ReceiptReading(lines, total, date, usage);
    }

    private static bool Number(JsonElement parent, string property, out decimal value)
    {
        value = 0;
        return parent.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out value);
    }

    private static int Int(JsonElement parent, string property) =>
        parent.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var value) ? value : 0;

    private static string LoadPrompt()
    {
        using var stream = typeof(ClaudeReceiptReader).Assembly.GetManifestResourceStream("Basket.Receipts.receipt.md")
            ?? throw new InvalidOperationException("The receipt prompt is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
