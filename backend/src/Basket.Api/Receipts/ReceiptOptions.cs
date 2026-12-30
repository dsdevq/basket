namespace Basket.Api.Receipts;

/// <summary>
/// The receipt reading settings (<c>Receipts:*</c>). The key is the one Guess uses (<c>Anthropic:ApiKey</c>): with none configured
/// no model reader is registered, so the app offers none.
/// </summary>
public sealed class ReceiptOptions
{
    public const string Section = "Receipts";

    /// <summary>The model that reads a photo: one that takes images and accepts a forced tool call (Haiku 5.5 does; Opus 5.5, Sonnet 5.5 and Fable refuse a forced <c>tool_choice</c> with thinking on, so they do not fit here).</summary>
    public string Model { get; set; } = "claude-haiku-5-5";

    /// <summary>Where the model's messages go; changed only to aim a test at a stand-in.</summary>
    public string ApiBase { get; set; } = "https://api.anthropic.com";

    /// <summary>Most model reads a day (a day in the region's time zone).</summary>
    public int DailyCap { get; set; } = 30;

    /// <summary>How long a tap waits for the model before it answers that it could not.</summary>
    public int TimeoutSeconds { get; set; } = 45;

    /// <summary>The largest photo accepted, in bytes (the model takes at most 5 MB an image).</summary>
    public int MaxImageBytes { get; set; } = 5 * 1024 * 1024;
}
