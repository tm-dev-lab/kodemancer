using System.Text.Json;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Executor;

public enum ClaimStatus
{
    Met,
    Partial,
    NotMet,
}

public enum FindingAnswer
{
    Fixed,
    TestAdded,
    Contested,
}

public enum ContestReason
{
    Environment,
    OutOfScope,
    Incorrect,
}

/// <summary>The executor's claim on one criterion, by its 1-based number; evidence per clause (RPL-004).</summary>
public sealed record CriterionClaim(int Id, ClaimStatus Status, IReadOnlyList<string> Evidence);

/// <summary>The answer to one open finding, kept as data for the reviewer (Q10: no arbitration).</summary>
public sealed record FindingResponse(string Id, FindingAnswer Answer, ContestReason? Reason, string Evidence);

/// <summary>Typed <c>needs_scope</c> (Q9): the paths the task needs beyond its scope, and why. Parks the task.</summary>
public sealed record ScopeRequest(IReadOnlyList<string> Paths, string Reason);

/// <summary>Typed <c>question</c> (Q9): a decision only the human can make. Parks the task.</summary>
public sealed record ExecutorQuestion(string Text, IReadOnlyList<string> Options);

/// <summary>What <c>submit_result</c> carries (RPL-004): claims, finding answers, warnings, summary and the typed asks.</summary>
public sealed record ExecutorResult(
    IReadOnlyList<CriterionClaim> Criteria,
    IReadOnlyList<FindingResponse> FindingResponses,
    IReadOnlyList<string> Warnings,
    string Summary,
    ScopeRequest? NeedsScope,
    ExecutorQuestion? Question)
{
    /// <summary>
    /// Strict parse (RPL-062): unknown or duplicate fields, wrong types and unknown values are coded errors, all listed
    /// at once so the model can fix them in one go. Shares the verdict contract's reader (M2-08).
    /// </summary>
    public static Result<ExecutorResult, IReadOnlyList<DeliveryError>> Parse(JsonElement root)
    {
        var r = new VerdictParser.Reader();
        if (!r.Object(root, "$", "criteria finding_responses warnings summary needs_scope? question?"))
        {
            return Result.Fail<ExecutorResult, IReadOnlyList<DeliveryError>>(r.Errors);
        }
        var result = new ExecutorResult(
            r.List(root, "criteria", "$", Claim),
            r.List(root, "finding_responses", "$", Response),
            Strings(r, root, "warnings", "$"),
            r.Str(root, "summary", "$") ?? "",
            Optional(r, root, "needs_scope", "paths reason", (o, p) => new ScopeRequest(Strings(r, o, "paths", p), r.Str(o, "reason", p) ?? "")),
            Optional(r, root, "question", "text options?", (o, p) => new ExecutorQuestion(r.Str(o, "text", p) ?? "", Strings(r, o, "options", p, required: false))));
        // M2-07 review: one entry per criterion and per finding, as the verdict contract (M2-08).
        foreach (var id in result.Criteria.GroupBy(c => c.Id).Where(g => g.Count() > 1).Select(g => g.Key))
        {
            r.Errors.Add(new(DeliveryCodes.DuplicateId, $"criterion {id} has more than one entry"));
        }
        foreach (var id in result.FindingResponses.GroupBy(f => f.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key))
        {
            r.Errors.Add(new(DeliveryCodes.DuplicateId, $"finding {id} has more than one response"));
        }
        if (result.NeedsScope is { Paths.Count: 0 })
        {
            r.Errors.Add(new(VerdictCodes.EmptyField, "`$.needs_scope.paths` must list at least one path"));
        }
        return r.Errors.Count == 0 ? result : Result.Fail<ExecutorResult, IReadOnlyList<DeliveryError>>(r.Errors);
    }

    private static readonly Dictionary<string, ClaimStatus> Statuses = new(StringComparer.Ordinal)
    {
        ["met"] = ClaimStatus.Met, ["partial"] = ClaimStatus.Partial, ["not_met"] = ClaimStatus.NotMet,
    };

    private static readonly Dictionary<string, FindingAnswer> Answers = new(StringComparer.Ordinal)
    {
        ["fixed"] = FindingAnswer.Fixed, ["test_added"] = FindingAnswer.TestAdded, ["contested"] = FindingAnswer.Contested,
    };

    private static readonly Dictionary<string, ContestReason> Reasons = new(StringComparer.Ordinal)
    {
        ["environment"] = ContestReason.Environment, ["out_of_scope"] = ContestReason.OutOfScope, ["incorrect"] = ContestReason.Incorrect,
    };

    private static CriterionClaim? Claim(VerdictParser.Reader r, JsonElement e, string path) =>
        r.Object(e, path, "id status evidence")
            ? new(r.Int(e, "id", path) ?? 0, r.Enum(e, "status", path, Statuses), Strings(r, e, "evidence", path))
            : null;

    private static FindingResponse? Response(VerdictParser.Reader r, JsonElement e, string path)
    {
        if (!r.Object(e, path, "id response reason? evidence"))
        {
            return null;
        }
        var answer = r.Enum(e, "response", path, Answers);
        var contested = answer == FindingAnswer.Contested;
        ContestReason? reason = e.TryGetProperty("reason", out var rv) && rv.ValueKind != JsonValueKind.Null ? r.Enum(e, "reason", path, Reasons) : null;
        if (contested != reason.HasValue)
        {
            r.Errors.Add(new(contested ? DeliveryCodes.MissingField : DeliveryCodes.UnknownField,
                $"`{path}.reason` is required for contested and only for contested (environment, out_of_scope, incorrect)"));
        }
        return new(r.Str(e, "id", path) ?? "", answer, reason, r.Str(e, "evidence", path) ?? "");
    }

    private static T? Optional<T>(VerdictParser.Reader r, JsonElement root, string name, string fields, Func<JsonElement, string, T> read)
        where T : class =>
        root.TryGetProperty(name, out var o) && o.ValueKind != JsonValueKind.Null && r.Object(o, "$." + name, fields) ? read(o, "$." + name) : null;

    /// <summary>An array of strings; blank entries are dropped, other types are coded errors.</summary>
    private static List<string> Strings(VerdictParser.Reader r, JsonElement obj, string name, string path, bool required = true) =>
        r.List(obj, name, path, (rr, e, p) =>
        {
            if (e.ValueKind == JsonValueKind.String)
            {
                return string.IsNullOrWhiteSpace(e.GetString()) ? null : e.GetString()!.Trim();
            }
            rr.Errors.Add(new(DeliveryCodes.WrongType, $"`{p}` must be a string"));
            return null;
        }, required);
}
