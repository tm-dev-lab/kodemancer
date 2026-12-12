using Kodemancer.Core.Delivery.TryIt;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery;

/// <summary>Spec lifecycle (RPL-015); written as <c>DRAFT</c>, <c>AWAITING_APPROVAL</c>, ... in files and state.</summary>
public enum SpecStatus
{
    Draft,
    AwaitingApproval,
    InProgress,
    Completed,
    Blocked,
}

/// <summary>A global acceptance criterion, <c>G1</c>..<c>Gn</c> (RPL-016).</summary>
public sealed record GlobalCriterion(string Ref, string Text);

/// <summary>
/// <c>spec.md</c>: front matter <c>id</c>, <c>title</c>, <c>status</c> (RPL-015) and the four body sections (RPL-016).
/// There is no test command field (BLUEPRINT principle 9): proof lives in each task.
/// </summary>
public sealed record SpecDocument(
    string Id,
    string Title,
    SpecStatus Status,
    string Context,
    string Approach,
    string Assumptions,
    IReadOnlyList<GlobalCriterion> GlobalCriteria,
    IReadOnlyList<DeliveryWarning> Warnings)
{
    public const string ContextSection = "Context";
    public const string ApproachSection = "Approach";
    public const string AssumptionsSection = "Assumptions";
    public const string CriteriaSection = "Global Acceptance Criteria";

    /// <summary>
    /// M3-22i: the planner's "How to try it", approved with the plan (the app writes the section from <c>write_plan</c>'s
    /// <c>try_it</c>). Optional here: specs written before M3-22i have none; a malformed one is a warning, never a refusal.
    /// </summary>
    public TryItPlan? TryIt { get; init; }

    private static readonly HashSet<string> Known = ["id", "title", "status"];

    private static readonly string[] Sections = [ContextSection, ApproachSection, AssumptionsSection, CriteriaSection];

    private static readonly Dictionary<string, SpecStatus> Statuses = new(StringComparer.Ordinal)
    {
        ["DRAFT"] = SpecStatus.Draft,
        ["AWAITING_APPROVAL"] = SpecStatus.AwaitingApproval,
        ["IN_PROGRESS"] = SpecStatus.InProgress,
        ["COMPLETED"] = SpecStatus.Completed,
        ["BLOCKED"] = SpecStatus.Blocked,
    };

    /// <summary>Parses a spec; bad input is a coded error, never an exception. A <c>test_command</c> is an unknown field.</summary>
    public static Result<SpecDocument, DeliveryError> Parse(string text)
    {
        var parsed = FrontMatter.Parse(text);
        if (!parsed.TryGetValue(out var doc))
        {
            return parsed.Error;
        }
        var id = doc.RequireString("id");
        var title = doc.RequireString("title");
        var status = doc.RequireString("status");
        foreach (var field in new[] { id, title, status })
        {
            if (!field.IsSuccess)
            {
                return field.Error;
            }
        }
        if (!DeliveryIds.IsValid(id.Value))
        {
            return new DeliveryError(DeliveryCodes.InvalidId, $"spec id '{id.Value}' is not valid (DLV-007)");
        }
        if (!Statuses.TryGetValue(status.Value, out var st))
        {
            return new DeliveryError(DeliveryCodes.UnknownStatus, $"spec status '{status.Value}' is unknown");
        }
        var sections = MarkdownSections.Split(doc.Body);
        foreach (var name in Sections)
        {
            if (!sections.ContainsKey(name))
            {
                return new DeliveryError(DeliveryCodes.MissingSection, $"section `## {name}` is missing (RPL-016)");
            }
        }
        var criteria = MarkdownSections.NumberedItems(sections[CriteriaSection], globalRefs: true)
            .Select(i => new GlobalCriterion("G" + i.Number, i.Text))
            .ToList();
        var warnings = doc.UnknownFields(Known).ToList();
        TryItPlan? tryIt = null;
        if (sections.TryGetValue(TryItPlan.SectionTitle, out var tryText))
        {
            var read = TryItPlan.FromSection(tryText);
            if (read.TryGetValue(out var plan))
                tryIt = plan;
            else
                warnings.Add(new DeliveryWarning(read.Error.Code, read.Error.Detail));
        }
        return new SpecDocument(
            id.Value,
            title.Value,
            st,
            sections[ContextSection],
            sections[ApproachSection],
            sections[AssumptionsSection],
            criteria,
            warnings) { TryIt = tryIt };
    }
}
