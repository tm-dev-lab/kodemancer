using System.Text;

namespace Kodemancer.Core.Models;

/// <summary>One piece of a message's content (PRV-002). Closed set: the subclasses below.</summary>
public abstract record ContentPart
{
    private protected ContentPart()
    {
    }
}

public sealed record TextPart(string Text) : ContentPart;

/// <summary>
/// A tool call. <see cref="ArgumentsJson"/> is JSON text, never a parsed object, so the loop stays
/// protocol-neutral (PRV-002). An empty or whitespace id means the provider omitted it (LTP-009).
/// </summary>
public sealed record ToolCallPart(string Id, string Name, string ArgumentsJson) : ContentPart;

/// <summary>The result paired with a tool call by id (LTP-007). Errors are data (LTP-008).</summary>
public sealed record ToolResultPart(string CallId, string Content, bool IsError = false) : ContentPart;

/// <summary>An image given either as bytes or as a URL, plus its media type.</summary>
public sealed record ImagePart : ContentPart
{
    private readonly byte[]? _data;

    private ImagePart(byte[]? data, Uri? url, string mediaType)
    {
        _data = data;
        Url = url;
        MediaType = mediaType;
    }

    /// <summary>Copy of the image bytes; null when the image is a URL.</summary>
    public ReadOnlyMemory<byte>? Data => _data is null ? (ReadOnlyMemory<byte>?)null : _data;

    public Uri? Url { get; }

    public string MediaType { get; }

    public static ImagePart FromBytes(ReadOnlySpan<byte> data, string mediaType) => new(data.ToArray(), null, mediaType);

    public static ImagePart FromUrl(Uri url, string mediaType)
    {
        ArgumentNullException.ThrowIfNull(url);
        return new(null, url, mediaType);
    }

    public bool Equals(ImagePart? other) =>
        other is not null
        && MediaType == other.MediaType
        && Url == other.Url
        && (_data is null ? other._data is null : other._data is not null && _data.AsSpan().SequenceEqual(other._data));

    public override int GetHashCode() => HashCode.Combine(MediaType, Url, _data?.Length);

    // PRV-007: debug output shows only the size, never the bytes.
    protected override bool PrintMembers(StringBuilder builder)
    {
        builder.Append("MediaType = ").Append(MediaType).Append(", ");
        if (_data is not null)
        {
            builder.Append(_data.Length).Append(" bytes");
        }
        else
        {
            builder.Append("Url = ").Append(Url);
        }
        return true;
    }
}

/// <summary>
/// A provider-native block kept verbatim and resent unchanged on the next turn
/// (PRV-033 Responses output items, PRV-040 Anthropic thinking blocks). The raw JSON text is the
/// source of truth and is never re-serialized, so it round-trips byte for byte.
/// </summary>
public sealed record OpaqueProviderItem(ProtocolFamily Family, string RawJson) : ContentPart
{
    public static OpaqueProviderItem FromUtf8(ProtocolFamily family, ReadOnlySpan<byte> utf8Json) =>
        new(family, Encoding.UTF8.GetString(utf8Json));

    public byte[] ToUtf8Bytes() => Encoding.UTF8.GetBytes(RawJson);

    // PRV-007: opaque items can hold encrypted_content; debug output shows only family and size.
    protected override bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Family = ").Append(Family).Append(", ").Append(RawJson.Length).Append(" chars");
        return true;
    }
}
