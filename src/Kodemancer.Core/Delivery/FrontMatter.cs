using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery;

/// <summary>
/// A front matter value: a scalar, a list of scalars, a YAML null (<see cref="IsNull"/>: plain <c>null</c>, <c>~</c>
/// or nothing), or (all unset) a shape the delivery files never use.
/// </summary>
internal sealed record FrontMatterValue(string? Scalar, IReadOnlyList<string>? Items, bool IsNull = false)
{
    public static readonly FrontMatterValue Null = new(null, null, IsNull: true);

    public static readonly FrontMatterValue Unsupported = new(null, null);
}

/// <summary>Front matter fields in file order plus the Markdown body after the closing <c>---</c>.</summary>
internal sealed record FrontMatterDocument(IReadOnlyList<KeyValuePair<string, FrontMatterValue>> Fields, string Body)
{
    private FrontMatterValue? Find(string key) => Fields.FirstOrDefault(f => f.Key == key).Value;

    /// <summary>A non-empty scalar; YAML scalars stay text (<c>id: 01</c> is "01"); a YAML null is missing.</summary>
    public Result<string, DeliveryError> RequireString(string key)
    {
        var value = Find(key);
        if (value is null || value.IsNull || (value.Scalar is not null && string.IsNullOrWhiteSpace(value.Scalar)))
        {
            return new DeliveryError(DeliveryCodes.MissingField, $"`{key}` is missing");
        }
        return value.Scalar is { } s ? s.Trim() : new DeliveryError(DeliveryCodes.WrongType, $"`{key}` must be a single value");
    }

    /// <summary>M3-22d: an optional single value; absent, empty, a YAML null or a list is null (never an error).</summary>
    public string? OptionalString(string key) =>
        Find(key) is { Scalar: { } s } && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    /// <summary>A list of scalars; absent, empty or a YAML null means an empty list.</summary>
    public Result<IReadOnlyList<string>, DeliveryError> List(string key)
    {
        var value = Find(key);
        if (value is null || value.IsNull || (value.Scalar is not null && string.IsNullOrWhiteSpace(value.Scalar)))
        {
            return Result.Ok<IReadOnlyList<string>, DeliveryError>([]);
        }
        return value.Items is { } items
            ? Result.Ok<IReadOnlyList<string>, DeliveryError>(items)
            : Result.Fail<IReadOnlyList<string>, DeliveryError>(new DeliveryError(DeliveryCodes.WrongType, $"`{key}` must be a list"));
    }

    /// <summary>RPL-015: unknown fields are warned about, never dropped silently.</summary>
    public IReadOnlyList<DeliveryWarning> UnknownFields(IReadOnlySet<string> known) =>
        Fields.Where(f => !known.Contains(f.Key))
            .Select(f => new DeliveryWarning(DeliveryCodes.UnknownField, $"unknown field `{f.Key}` is ignored"))
            .ToList();
}

/// <summary>
/// Splits a Markdown file into YAML front matter and body. The YAML is read by <see cref="FrontMatterReader"/> from
/// parser events, so every scalar stays text and a wrong shape is a coded error rather than an exception.
/// </summary>
internal static class FrontMatter
{
    public static Result<FrontMatterDocument, DeliveryError> Parse(string text)
    {
        var lines = text.TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines[0].TrimEnd() != "---")
        {
            return new DeliveryError(DeliveryCodes.MissingFrontMatter, "the file must start with a `---` front matter block");
        }
        var end = Array.FindIndex(lines, 1, l => l.TrimEnd() is "---" or "...");
        if (end < 0)
        {
            return new DeliveryError(DeliveryCodes.UnterminatedFrontMatter, "the front matter has no closing `---`");
        }
        var fields = FrontMatterReader.Read(string.Join('\n', lines[1..end]));
        return fields.Map(f => new FrontMatterDocument(f, string.Join('\n', lines[(end + 1)..])));
    }
}
