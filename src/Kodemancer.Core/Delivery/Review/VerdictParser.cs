using System.Text;
using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Review;

/// <summary>
/// Strict parser of the reviewer verdict (RPL-006): unknown fields at any level, wrong JSON types, missing or empty
/// required fields and unknown enum values are all coded errors, collected in one pass so the single repair
/// (RPL-005) can list every problem. Walks a <see cref="JsonElement"/> by hand: the contract mixes upper-case
/// (<c>APPROVED</c>, <c>HIGH</c>) and lower-case (<c>met</c>, <c>still_open</c>) values, and a
/// <see cref="JsonException"/> could not give distinct codes.
/// </summary>
public static class VerdictParser
{
    private static readonly Dictionary<string, ReviewVerdict> Verdicts = Values<ReviewVerdict>(JsonNamingPolicy.SnakeCaseUpper);
    private static readonly Dictionary<string, FindingSeverity> Severities = Values<FindingSeverity>(JsonNamingPolicy.SnakeCaseUpper);
    private static readonly Dictionary<string, CriterionStatus> CriterionStatuses = Values<CriterionStatus>(JsonNamingPolicy.SnakeCaseLower);
    private static readonly Dictionary<string, FindingConfidence> Confidences = Values<FindingConfidence>(JsonNamingPolicy.SnakeCaseLower);
    private static readonly Dictionary<string, PreviousFindingStatus> PreviousStatuses = Values<PreviousFindingStatus>(JsonNamingPolicy.SnakeCaseLower);

    public static Result<ReviewerVerdict, IReadOnlyList<DeliveryError>> Parse(string json)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            return Fail([new DeliveryError(VerdictCodes.InvalidJson, ex.Message)]);
        }
        using (doc)
        {
            var r = new Reader();
            var root = doc.RootElement;
            const string fields = "verdict summary criteria findings previous_findings weakens_checks weakens_checks_detail? flaky_acknowledged";
            if (!r.Object(root, "$", fields))
            {
                return Fail(r.Errors);
            }
            var verdict = new ReviewerVerdict(
                r.Enum(root, "verdict", "$", Verdicts),
                r.Str(root, "summary", "$") ?? "",
                r.List(root, "criteria", "$", Criterion),
                r.List(root, "findings", "$", Finding),
                r.List(root, "previous_findings", "$", Previous),
                r.Bool(root, "weakens_checks", "$"),
                r.Str(root, "weakens_checks_detail", "$", required: false),
                r.Bool(root, "flaky_acknowledged", "$"));
            return r.Errors.Count == 0 ? verdict : Fail(r.Errors);
        }
    }

    /// <summary>Wire spellings of an enum (<c>ChangesRequested</c> to <c>CHANGES_REQUESTED</c>, <c>StillOpen</c> to <c>still_open</c>); matched case-sensitively.</summary>
    private static Dictionary<string, T> Values<T>(JsonNamingPolicy policy)
        where T : struct, Enum =>
        Enum.GetValues<T>().ToDictionary(v => policy.ConvertName(v.ToString()), StringComparer.Ordinal);

    private static Result<ReviewerVerdict, IReadOnlyList<DeliveryError>> Fail(IReadOnlyList<DeliveryError> errors) =>
        Result.Fail<ReviewerVerdict, IReadOnlyList<DeliveryError>>(errors);

    private static CriterionVerdict? Criterion(Reader r, JsonElement e, string path)
    {
        if (!r.Object(e, path, "id status evidence"))
        {
            return null;
        }
        var evidencePath = path + ".evidence";
        CriterionEvidence evidence = new("", []);
        if (e.TryGetProperty("evidence", out var ev) && r.Object(ev, evidencePath, "text refs?"))
        {
            evidence = new(r.Str(ev, "text", evidencePath) ?? "", r.List(ev, "refs", evidencePath, Ref, required: false));
        }
        return new(r.Int(e, "id", path) ?? 0, r.Enum(e, "status", path, CriterionStatuses), evidence);
    }

    private static EvidenceRef? Ref(Reader r, JsonElement e, string path) =>
        r.Object(e, path, "path start_line? end_line?")
            ? new(r.Str(e, "path", path) ?? "", r.Int(e, "start_line", path), r.Int(e, "end_line", path))
            : null;

    private static VerdictFinding? Finding(Reader r, JsonElement e, string path)
    {
        if (!r.Object(e, path, "id severity location description failure_scenario? expected recommendation confidence"))
        {
            return null;
        }
        var locationPath = path + ".location";
        FindingLocation location = new("", null);
        if (e.TryGetProperty("location", out var loc) && r.Object(loc, locationPath, "path line?"))
        {
            location = new(r.Str(loc, "path", locationPath) ?? "", r.Int(loc, "line", locationPath));
        }
        return new(
            r.Str(e, "id", path) ?? "",
            r.Enum(e, "severity", path, Severities),
            location,
            r.Str(e, "description", path) ?? "",
            r.Str(e, "failure_scenario", path, required: false),
            r.Str(e, "expected", path) ?? "",
            r.Str(e, "recommendation", path) ?? "",
            r.Enum(e, "confidence", path, Confidences));
    }

    private static PreviousFindingVerdict? Previous(Reader r, JsonElement e, string path) =>
        r.Object(e, path, "id status note")
            ? new(r.Str(e, "id", path) ?? "", r.Enum(e, "status", path, PreviousStatuses), r.Str(e, "note", path) ?? "")
            : null;

    /// <summary>Typed field access that records a coded error instead of throwing; absent fields read as null.</summary>
    private sealed class Reader
    {
        public List<DeliveryError> Errors { get; } = [];

        /// <summary>Checks <paramref name="e"/> is an object with exactly the listed fields; <c>?</c> marks optional ones.</summary>
        public bool Object(JsonElement e, string path, string fields)
        {
            if (e.ValueKind != JsonValueKind.Object)
            {
                Errors.Add(new(DeliveryCodes.WrongType, $"`{path}` must be an object"));
                return false;
            }
            var spec = fields.Split(' ');
            var known = spec.Select(f => f.TrimEnd('?')).ToHashSet(StringComparer.Ordinal);
            foreach (var p in e.EnumerateObject().Where(p => !known.Contains(p.Name)))
            {
                Errors.Add(new(DeliveryCodes.UnknownField, $"`{path}.{p.Name}` is not part of the verdict schema"));
            }
            // JsonDocument keeps one copy of a repeated key silently; the contract rejects it (RPL-006 strictness).
            foreach (var name in e.EnumerateObject().GroupBy(p => p.Name, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key))
            {
                Errors.Add(new(VerdictCodes.DuplicateField, $"`{path}.{name}` appears more than once"));
            }
            foreach (var f in spec.Where(f => !f.EndsWith('?') && !e.TryGetProperty(f, out _)))
            {
                Errors.Add(new(DeliveryCodes.MissingField, $"`{path}.{f}` is required"));
            }
            return true;
        }

        public string? Str(JsonElement obj, string name, string path, bool required = true)
        {
            if (!Field(obj, name, out var v) || (!required && v.ValueKind == JsonValueKind.Null))
            {
                return null;
            }
            if (v.ValueKind != JsonValueKind.String)
            {
                return Wrong(path, name, "a string");
            }
            var s = v.GetString() ?? "";
            if (required && string.IsNullOrWhiteSpace(s))
            {
                Errors.Add(new(VerdictCodes.EmptyField, $"`{path}.{name}` must not be empty"));
            }
            return s;
        }

        /// <summary>A positive JSON integer: criterion numbers and 1-based lines. Strings and fractions are wrong types.</summary>
        public int? Int(JsonElement obj, string name, string path)
        {
            if (!Field(obj, name, out var v))
            {
                return null;
            }
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n > 0)
            {
                return n;
            }
            Wrong(path, name, "a positive integer");
            return null;
        }

        public bool Bool(JsonElement obj, string name, string path)
        {
            if (!Field(obj, name, out var v))
            {
                return false;
            }
            if (v.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return v.GetBoolean();
            }
            Wrong(path, name, "true or false");
            return false;
        }

        public T Enum<T>(JsonElement obj, string name, string path, Dictionary<string, T> values)
            where T : struct
        {
            if (!Field(obj, name, out var v))
            {
                return default;
            }
            if (v.ValueKind != JsonValueKind.String)
            {
                Wrong(path, name, "a string");
                return default;
            }
            if (values.TryGetValue(v.GetString() ?? "", out var value))
            {
                return value;
            }
            Errors.Add(new(VerdictCodes.UnknownValue, $"`{path}.{name}` is '{v.GetString()}'; allowed: {string.Join(", ", values.Keys)}"));
            return default;
        }

        public List<T> List<T>(JsonElement obj, string name, string path, Func<Reader, JsonElement, string, T?> item, bool required = true)
            where T : class
        {
            if (!Field(obj, name, out var v) || (!required && v.ValueKind == JsonValueKind.Null))
            {
                return [];
            }
            if (v.ValueKind != JsonValueKind.Array)
            {
                Wrong(path, name, "an array");
                return [];
            }
            return v.EnumerateArray().Select((e, i) => item(this, e, $"{path}.{name}[{i}]")).OfType<T>().ToList();
        }

        private static bool Field(JsonElement obj, string name, out JsonElement value) => obj.TryGetProperty(name, out value);

        private string? Wrong(string path, string name, string expected)
        {
            Errors.Add(new(DeliveryCodes.WrongType, $"`{path}.{name}` must be {expected}"));
            return null;
        }
    }
}

/// <summary>The one repair request (RPL-005): a model prompt, not UI text, listing every error found.</summary>
public static class VerdictRepair
{
    private const int MaxListed = 20;

    public static string Request(IReadOnlyList<DeliveryError> errors)
    {
        var sb = new StringBuilder("Your review verdict was rejected. Fix these problems and resend only the corrected JSON object, with the same schema and no other text:\n");
        foreach (var e in errors.Take(MaxListed))
        {
            sb.Append("- ").Append(e.Code).Append(": ").Append(e.Detail).Append('\n');
        }
        if (errors.Count > MaxListed)
        {
            sb.Append("- and ").Append(errors.Count - MaxListed).Append(" more\n");
        }
        return sb.Append("This is the only retry; another invalid answer fails the review.").ToString();
    }
}
