namespace Kodemancer.Core.Models;

/// <summary>Message roles of the canonical shape (PRV-002).</summary>
public enum MessageRole
{
    System,
    User,
    Assistant,
    Tool,
}

/// <summary>An immutable conversation message (PRV-002). Parts compare structurally.</summary>
public sealed record ChatMessage(MessageRole Role, EquatableList<ContentPart> Parts)
{
    public static ChatMessage System(string text) => new(MessageRole.System, new ContentPart[] { new TextPart(text) });

    public static ChatMessage User(string text) => new(MessageRole.User, new ContentPart[] { new TextPart(text) });

    public static ChatMessage Assistant(string text) => new(MessageRole.Assistant, new ContentPart[] { new TextPart(text) });

    public static ChatMessage ToolResult(string callId, string content, bool isError = false) =>
        new(MessageRole.Tool, new ContentPart[] { new ToolResultPart(callId, content, isError) });

    /// <summary>Concatenated text parts.</summary>
    public string Text => string.Concat(Parts.OfType<TextPart>().Select(p => p.Text));

    public IReadOnlyList<ToolCallPart> ToolCalls => Parts.OfType<ToolCallPart>().ToArray();

    public IReadOnlyList<OpaqueProviderItem> ProviderItems => Parts.OfType<OpaqueProviderItem>().ToArray();
}
