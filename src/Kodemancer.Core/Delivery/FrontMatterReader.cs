using Kodemancer.Core.Models;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using Fields = System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, Kodemancer.Core.Delivery.FrontMatterValue>>;

namespace Kodemancer.Core.Delivery;

/// <summary>
/// Builds front matter fields straight from YamlDotNet parser events; task files are agent-written, so untrusted.
/// The representation model (<c>YamlStream.Load</c>) is never used: it hashes mapping keys structurally, so an
/// aliased or self-recursive key overflows the stack and an alias bomb as a key hangs the CPU. Here the first
/// anchor, alias, tag, non-scalar key or collection deeper than <see cref="MaxDepth"/> stops the read with
/// <c>invalid_yaml</c>. Spec and task front matter need only a mapping of scalars and lists of scalars (depth 2).
/// </summary>
internal sealed class FrontMatterReader(IParser parser)
{
    /// <summary>The root mapping is depth 1; a list (or an unused mapping) as a value is depth 2.</summary>
    public const int MaxDepth = 2;

    private const string TooDeep = "front matter nests deeper than 2 levels (only scalars and lists of scalars are used)";

    /// <summary>The first shape problem; once set, every step returns null and the walk unwinds.</summary>
    private string? _error;

    public static Result<IReadOnlyList<KeyValuePair<string, FrontMatterValue>>, DeliveryError> Read(string yaml)
    {
        var reader = new FrontMatterReader(new Parser(new StringReader(yaml)));
        try
        {
            if (reader.ReadStream() is { } fields)
            {
                return fields;
            }
        }
        catch (Exception ex) when (ex is YamlException or InvalidOperationException)
        {
            // YamlException: a syntax error. InvalidOperationException: YamlDotNet's own limits ("maximum depth
            // exceeded"), should one ever be reached before ours.
            return new DeliveryError(DeliveryCodes.InvalidYaml, ex.Message);
        }
        return new DeliveryError(DeliveryCodes.InvalidYaml, reader._error ?? "the front matter is malformed");
    }

    private Fields? ReadStream()
    {
        var fields = new Fields();
        if (Next() is not StreamStart)
        {
            return Fail<Fields>("the front matter is malformed");
        }
        var first = Next();
        if (first is StreamEnd)
        {
            return fields; // Nothing but blank lines or comments.
        }
        if (first is not DocumentStart || Node() is not MappingStart)
        {
            return Fail<Fields>("the front matter is not a key/value mapping");
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (Node() is { } key and not MappingEnd)
        {
            if (key is not Scalar { Value: var name })
            {
                return Fail<Fields>("a front matter key is not a plain name");
            }
            if (!names.Add(name))
            {
                return Fail<Fields>($"the key `{name}` appears more than once");
            }
            if (Value() is not { } value)
            {
                return null;
            }
            fields.Add(new(name, value));
        }
        if (_error is not null)
        {
            return null;
        }
        if (Next() is DocumentEnd && Next() is StreamEnd)
        {
            return fields;
        }
        return Fail<Fields>("the front matter holds more than one YAML document");
    }

    /// <summary>A value at depth 2: a scalar, a list of scalars, or a mapping of scalars (read, then unsupported).</summary>
    private FrontMatterValue? Value()
    {
        switch (Node())
        {
            case Scalar s:
                return IsNull(s) ? FrontMatterValue.Null : new FrontMatterValue(s.Value, null);
            case SequenceStart:
                var items = new List<string>();
                while (Node() is { } item and not SequenceEnd)
                {
                    if (item is not Scalar s)
                    {
                        return Fail<FrontMatterValue>(TooDeep);
                    }
                    items.Add(IsNull(s) ? "" : s.Value); // A null item fails the field's own check (empty proof, invalid id).
                }
                return _error is null ? new FrontMatterValue(null, items) : null;
            case MappingStart:
                while (Node() is { } e and not MappingEnd)
                {
                    if (e is not Scalar)
                    {
                        return Fail<FrontMatterValue>(TooDeep);
                    }
                }
                return _error is null ? FrontMatterValue.Unsupported : null;
            case null:
                return null;
            default:
                return Fail<FrontMatterValue>("a front matter value is malformed");
        }
    }

    /// <summary>The next node event, refusing anchors, aliases and explicit tags (none is needed by delivery files).</summary>
    private ParsingEvent? Node()
    {
        var e = Next();
        if (e is AnchorAlias || e is NodeEvent { Anchor.IsEmpty: false })
        {
            return Fail<ParsingEvent>("anchors and aliases are not allowed in front matter");
        }
        return e is NodeEvent { Tag.IsEmpty: false } ? Fail<ParsingEvent>("YAML tags are not allowed in front matter") : e;
    }

    private ParsingEvent? Next() => _error is null && parser.MoveNext() ? parser.Current : Fail<ParsingEvent>("the front matter ends unexpectedly");

    /// <summary>Records the first problem and returns null, so every caller unwinds without exceptions.</summary>
    private T? Fail<T>(string message)
        where T : class
    {
        _error ??= message;
        return null;
    }

    /// <summary>YAML null: a plain (unquoted) <c>null</c>, <c>Null</c>, <c>NULL</c>, <c>~</c> or nothing.</summary>
    private static bool IsNull(Scalar s) => s.Style == ScalarStyle.Plain && s.Value is "" or "~" or "null" or "Null" or "NULL";
}
