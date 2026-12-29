using System.Text.Json;
using System.Text.Json.Nodes;

namespace Basket.Api.Guess;

/// <summary>One tool the model may call: its name, what it does and the JSON schema of its input.</summary>
public sealed record ModelTool(string Name, string Description, JsonObject InputSchema);

public sealed record ModelToolCall(string Id, string Name, JsonElement Input);

/// <summary>
/// One answer of the model. <see cref="Provider"/> is whatever the adapter needs to send this turn back unchanged on the next request
/// (the SDK's own blocks, signed thinking included); the harness never reads it.
/// </summary>
public sealed record ModelTurn(IReadOnlyList<ModelToolCall> Calls, int InputTokens, int OutputTokens, bool Refused, object? Provider = null);

public abstract record ModelMessage;

public sealed record UserWords(string Text) : ModelMessage;

public sealed record AssistantTurn(ModelTurn Turn) : ModelMessage;

public sealed record ToolResult(string CallId, string Content, bool IsError);

public sealed record ToolResults(IReadOnlyList<ToolResult> Results) : ModelMessage;

/// <summary>The one request a Claude-shaped provider needs: a model name, a system prompt, tools and the conversation so far.</summary>
public interface IGuessModel
{
    string Name { get; }

    Task<ModelTurn> NextAsync(string system, IReadOnlyList<ModelTool> tools, IReadOnlyList<ModelMessage> messages, CancellationToken ct);
}

/// <summary>
/// The first provider: a tool-use harness around a Claude model. The model gets the prompt kept in the repository
/// (<c>Guess/Prompts/guess.md</c>) and three tools: <c>search</c> and <c>read_product</c> over <see cref="IGuessCatalogue"/>, and
/// <c>answer</c>, the way it finishes. It never reaches a shop, and it sees only the line's words and catalogue names.
/// A product it names must be one a tool showed it in this guess: an invented or injected id is dropped.
/// </summary>
public sealed class ClaudeGuesser(IGuessModel model, GuessOptions options) : IProductGuesser
{
    public const string Search = "search";
    public const string ReadProduct = "read_product";
    public const string Answer = "answer";

    private static readonly string Prompt = LoadPrompt();

    private static readonly IReadOnlyList<ModelTool> Tools =
    [
        new(Search, "Search the shops' catalogue by words. Returns up to six products per shop, the main shop's first, each with an id, the shop, its name, brand, size and current price.",
            Schema("""{"type":"object","properties":{"query":{"type":"string","description":"One to four words that would appear in a product name"}},"required":["query"],"additionalProperties":false}""")),
        new(ReadProduct, "Read one product from a search result in full: size, unit price and category.",
            Schema("""{"type":"object","properties":{"id":{"type":"string","description":"The id of a product a search returned"}},"required":["id"],"additionalProperties":false}""")),
        new(Answer, "Give the final answer. Call it once, last.",
            Schema("""{"type":"object","properties":{"best":{"type":["string","null"],"description":"The id of the one product you are confident the person means, or null"},"others":{"type":"array","items":{"type":"string"},"maxItems":2,"description":"Ids of up to two other products that could be it"}},"required":["best","others"],"additionalProperties":false}""")),
    ];

    public async Task<GuessAnswer> GuessAsync(GuessQuestion question, IGuessCatalogue catalogue, CancellationToken ct)
    {
        var messages = new List<ModelMessage> { new UserWords(question.Words) };
        var shown = new HashSet<Guid>();
        int input = 0, output = 0;
        for (var turn = 0; turn < options.MaxTurns; turn++)
        {
            var reply = await model.NextAsync(Prompt, Tools, messages, ct);
            input += reply.InputTokens;
            output += reply.OutputTokens;
            var usage = new GuessUsage(model.Name, input, output);
            if (reply.Refused)
            {
                return new GuessAnswer(null, [], usage);
            }

            if (reply.Calls.Count == 0)
            {
                // The model ended its turn without answering: nothing it said is a product.
                return new GuessAnswer(null, [], usage);
            }

            var results = new List<ToolResult>();
            foreach (var call in reply.Calls)
            {
                switch (call.Name)
                {
                    case Answer:
                        return Finish(call.Input, shown, usage);
                    case Search:
                        results.Add(await SearchAsync(call, catalogue, shown, ct));
                        break;
                    case ReadProduct:
                        results.Add(await ReadAsync(call, catalogue, shown, ct));
                        break;
                    default:
                        results.Add(new ToolResult(call.Id, $"There is no tool named {call.Name}.", true));
                        break;
                }
            }

            messages.Add(new AssistantTurn(reply));
            messages.Add(new ToolResults(results));
        }

        throw new GuessFailedException("The model did not answer within its turns.");
    }

    private static async Task<ToolResult> SearchAsync(ModelToolCall call, IGuessCatalogue catalogue, HashSet<Guid> shown, CancellationToken ct)
    {
        var query = call.Input.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.String ? q.GetString() : null;
        if (string.IsNullOrWhiteSpace(query))
        {
            return new ToolResult(call.Id, "Give a query of one to four words.", true);
        }

        var hits = await catalogue.SearchAsync(query, ct);
        foreach (var hit in hits)
        {
            shown.Add(hit.Id);
        }

        return new ToolResult(call.Id, JsonSerializer.Serialize(hits.Select(h => new { id = h.Id, shop = h.Shop, name = h.Name, brand = h.Brand, size = h.Size, price = h.Price })), false);
    }

    private static async Task<ToolResult> ReadAsync(ModelToolCall call, IGuessCatalogue catalogue, HashSet<Guid> shown, CancellationToken ct)
    {
        var raw = call.Input.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null;
        if (!Guid.TryParse(raw, out var id) || !shown.Contains(id))
        {
            return new ToolResult(call.Id, "That id was not in a search result.", true);
        }

        var detail = await catalogue.ReadAsync(id, ct);
        return detail is null
            ? new ToolResult(call.Id, "The shops no longer list that product.", true)
            : new ToolResult(call.Id, JsonSerializer.Serialize(new { id = detail.Id, shop = detail.Shop, name = detail.Name, brand = detail.Brand, size = detail.Size, price = detail.Price, unitPrice = detail.UnitPrice, unitPriceBasis = detail.UnitPriceBasis, category = detail.Category }), false);
    }

    private static GuessAnswer Finish(JsonElement input, HashSet<Guid> shown, GuessUsage usage)
    {
        Guid? best = input.TryGetProperty("best", out var b) && b.ValueKind == JsonValueKind.String && Guid.TryParse(b.GetString(), out var one) && shown.Contains(one) ? one : null;
        var others = new List<Guid>();
        if (input.TryGetProperty("others", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && Guid.TryParse(item.GetString(), out var id) && shown.Contains(id) && id != best && !others.Contains(id))
                {
                    others.Add(id);
                }
            }
        }

        // Three products at most, the best among them.
        return new GuessAnswer(best, others.Take(best is null ? 3 : 2).ToList(), usage);
    }

    private static JsonObject Schema(string json) => JsonNode.Parse(json)!.AsObject();

    private static string LoadPrompt()
    {
        using var stream = typeof(ClaudeGuesser).Assembly.GetManifestResourceStream("Basket.Guess.guess.md")
            ?? throw new InvalidOperationException("The Guess prompt is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
