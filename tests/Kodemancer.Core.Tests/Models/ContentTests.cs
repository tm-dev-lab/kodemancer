using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Models;

public class ContentTests
{
    [Fact]
    public void OpaqueItem_RawJsonWithOddFormatting_RoundTripsByteForByte()
    {
        // PRV-033 / PRV-040: opaque items are resent exactly as received.
        const string raw = "{ \"type\":\"thinking\",  \"signature\":\"abc\\u00e9==\" ,\"thinking\":\"x\"}";
        var item = new OpaqueProviderItem(ProtocolFamily.AnthropicMessages, raw);

        Assert.Equal(raw, item.RawJson);
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(raw), item.ToUtf8Bytes());
    }

    [Fact]
    public void OpaqueItem_FromUtf8Bytes_PreservesBytes()
    {
        byte[] bytes = "{\"type\":\"reasoning\",\"encrypted_content\":\"zz\"}"u8.ToArray();
        var item = OpaqueProviderItem.FromUtf8(ProtocolFamily.OpenAIResponses, bytes);
        Assert.Equal(bytes, item.ToUtf8Bytes());
    }

    [Fact]
    public void OpaqueItem_ToString_DoesNotRevealRawJson()
    {
        // PRV-007: debug output redacts opaque items (they can hold encrypted_content).
        var item = new OpaqueProviderItem(ProtocolFamily.OpenAIResponses, "{\"encrypted_content\":\"secret\"}");
        Assert.DoesNotContain("secret", item.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ChatMessage_SameContent_AreEqual()
    {
        var a = ChatMessage.User("hi");
        var b = ChatMessage.User("hi");
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void ChatMessage_DifferentParts_AreNotEqual()
    {
        Assert.NotEqual(ChatMessage.User("hi"), ChatMessage.User("ho"));
    }

    [Fact]
    public void ChatMessage_SourceArrayMutated_MessageUnchanged()
    {
        var parts = new ContentPart[] { new TextPart("a") };
        var message = new ChatMessage(MessageRole.User, parts);
        parts[0] = new TextPart("b");
        Assert.Equal(new TextPart("a"), message.Parts[0]);
    }

    [Fact]
    public void ChatMessage_ToolCalls_ReturnsOnlyCallParts()
    {
        // PRV-002: assistant message carries text plus tool calls with JSON-text arguments.
        var message = new ChatMessage(MessageRole.Assistant,
            [new TextPart("x"), new ToolCallPart("c1", "read", "{\"path\":\"a\"}")]);
        Assert.Single(message.ToolCalls);
        Assert.Equal("x", message.Text);
    }

    [Fact]
    public void ImagePart_SameBytes_AreEqual()
    {
        var a = ImagePart.FromBytes([1, 2, 3], "image/png");
        var b = ImagePart.FromBytes([1, 2, 3], "image/png");
        Assert.Equal(a, b);
        Assert.NotEqual(a, ImagePart.FromUrl(new Uri("https://example.com/a.png"), "image/png"));
    }

    [Fact]
    public void ImagePart_ToString_HidesBytes()
    {
        // PRV-007: debug shows only size.
        var image = ImagePart.FromBytes([9, 9, 9, 9], "image/png");
        Assert.Contains("4 bytes", image.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ToolDefinition_StructurallyEqualSchemas_AreEqual()
    {
        using var s1 = JsonDocument.Parse("{\"type\":\"object\"}");
        using var s2 = JsonDocument.Parse("{ \"type\" : \"object\" }");
        var a = new ToolDefinition("read", "Read a file", s1.RootElement);
        var b = new ToolDefinition("read", "Read a file", s2.RootElement);
        Assert.Equal(a, b);
    }

    [Fact]
    public void ToolDefinition_SchemaDocumentDisposed_SchemaStillUsable()
    {
        ToolDefinition def;
        using (var doc = JsonDocument.Parse("{\"type\":\"object\"}"))
        {
            def = new ToolDefinition("t", "d", doc.RootElement);
        }
        Assert.Equal("object", def.ParametersSchema.GetProperty("type").GetString());
    }

    [Fact]
    public void ToolResultPart_ErrorFlag_ParticipatesInEquality()
    {
        // LTP-008: tool errors are data.
        Assert.NotEqual(new ToolResultPart("c1", "erro: x", IsError: true), new ToolResultPart("c1", "erro: x", IsError: false));
    }
}
