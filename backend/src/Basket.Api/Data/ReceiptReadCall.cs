namespace Basket.Api.Data;

/// <summary>
/// One call to a receipt reader that reaches a model: what bounds its daily cap and what the token log reports. Neither the photo,
/// nor any word read from it, nor a person is kept here.
/// </summary>
public sealed class ReceiptReadCall
{
    public Guid Id { get; set; }

    public DateTimeOffset At { get; set; }

    public string Model { get; set; } = string.Empty;

    public int InputTokens { get; set; }

    public int OutputTokens { get; set; }
}
