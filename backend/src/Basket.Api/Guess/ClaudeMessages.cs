using System.Text.Json;
using Anthropic;
using Anthropic.Models.Messages;

namespace Basket.Api.Guess;

/// <summary>
/// <see cref="IGuessModel"/> over the Anthropic SDK: the only file here that names its types. Effort is low because a guess is a
/// short lookup, and thinking is left to the model's default, since Claude Opus 5.5 does not take it off.
/// </summary>
public sealed class ClaudeMessages(AnthropicClient client, string model) : IGuessModel
{
    private const int MaxTokens = 2048;

    public string Name => model;

    public async Task<ModelTurn> NextAsync(string system, IReadOnlyList<ModelTool> tools, IReadOnlyList<ModelMessage> messages, CancellationToken ct)
    {
        var request = new MessageCreateParams
        {
            Model = model,
            MaxTokens = MaxTokens,
            System = system,
            OutputConfig = new OutputConfig { Effort = Effort.Low },
            Tools = tools.Select(Define).ToList(),
            Messages = messages.Select(ToParam).ToList(),
        };

        Message response;
        try
        {
            response = await client.Messages.Create(request, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new GuessFailedException("The model request failed: " + ex.GetType().Name, ex);
        }

        var calls = new List<ModelToolCall>();
        var replay = new List<ContentBlockParam>();
        foreach (var block in response.Content)
        {
            if (block.TryPickToolUse(out ToolUseBlock? use))
            {
                calls.Add(new ModelToolCall(use.ID, use.Name, JsonSerializer.SerializeToElement(use.Input)));
            }

            // Every block goes back as it came, signed thinking included: the API rejects a changed one.
            replay.Add(new ContentBlockParam(block.Json));
        }

        var refused = response.StopReason?.Raw() == "refusal";
        return new ModelTurn(calls, (int)response.Usage.InputTokens, (int)response.Usage.OutputTokens, refused, replay);
    }

    private static ToolUnion Define(ModelTool tool) => new Tool
    {
        Name = tool.Name,
        Description = tool.Description,
        InputSchema = new()
        {
            Properties = tool.InputSchema["properties"]!.AsObject().ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value)),
            Required = tool.InputSchema["required"]!.AsArray().Select(r => r!.GetValue<string>()).ToList(),
        },
    };

    private static MessageParam ToParam(ModelMessage message) => message switch
    {
        UserWords words => new UserMessageParam { Content = words.Text },
        AssistantTurn turn => new AssistantMessageParam { Content = (List<ContentBlockParam>)turn.Turn.Provider! },
        ToolResults results => new UserMessageParam
        {
            Content = results.Results.Select(r => new ContentBlockParam(new ToolResultBlockParam { ToolUseID = r.CallId, Content = r.Content, IsError = r.IsError })).ToList(),
        },
        _ => throw new InvalidOperationException("Unknown message."),
    };
}
