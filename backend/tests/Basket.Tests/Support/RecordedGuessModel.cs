using System.Text.Json;
using Basket.Api.Guess;

namespace Basket.Tests.Support;

/// <summary>
/// The model, replayed: each turn of a recorded run (Fixtures/guess-*.json) is answered in order, by how many turns the conversation
/// has had so far. It also keeps every request it was sent, so a test can read exactly what would have left basket.
/// </summary>
public sealed class RecordedGuessModel(string fixture) : IGuessModel
{
    private readonly JsonElement[] _turns = JsonDocument.Parse(Fixtures.Read(fixture)).RootElement.GetProperty("turns").EnumerateArray().ToArray();

    public string Name => "recorded-model";

    /// <summary>Set to make the next request fail as a service error would.</summary>
    public bool Fail { get; set; }

    public List<(string System, IReadOnlyList<ModelMessage> Messages)> Requests { get; } = [];

    public Task<ModelTurn> NextAsync(string system, IReadOnlyList<ModelTool> tools, IReadOnlyList<ModelMessage> messages, CancellationToken ct)
    {
        lock (Requests)
        {
            Requests.Add((system, messages.ToList()));
        }

        if (Fail)
        {
            throw new GuessFailedException("The recorded model was told to fail.");
        }

        var turn = _turns[messages.OfType<AssistantTurn>().Count()];
        var calls = turn.GetProperty("calls").EnumerateArray()
            .Select(c => new ModelToolCall(c.GetProperty("id").GetString()!, c.GetProperty("name").GetString()!, c.GetProperty("input").Clone()))
            .ToList();
        return Task.FromResult(new ModelTurn(calls, turn.GetProperty("inputTokens").GetInt32(), turn.GetProperty("outputTokens").GetInt32(), false));
    }
}
