using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery;

/// <summary>Planned task tier; picks the executor model class.</summary>
public enum TaskTier
{
    Simple,
    Normal,
    Complex,
}

/// <summary>
/// An agent-written task file (RPL-017/018): front matter <c>id</c>, <c>title</c>, <c>depends_on</c>, <c>scope</c>
/// globs, <c>tier</c>, <c>skills</c>, <c>proof</c> (commands run by the app, principle 9) and <c>covers</c> (spec
/// criterion refs, DLV-091); body <c>## Objective</c> and numbered <c>## Acceptance Criteria</c>. M3-22a: optional <c>setup</c>
/// (the commands that prepare a fresh workspace, run by the app like proof entries) and <c>setup_inputs</c> (the files they read).
/// Execution state (status, attempts, SHAs, findings) is never here: it lives in the orchestrator state (RPL-017).
/// </summary>
public sealed record TaskDocument(
    string Id,
    string Title,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<string> Scope,
    TaskTier Tier,
    IReadOnlyList<string> Skills,
    IReadOnlyList<string> Proof,
    IReadOnlyList<string> Covers,
    string Objective,
    IReadOnlyList<string> Criteria,
    IReadOnlyList<DeliveryWarning> Warnings)
{
    /// <summary>
    /// M3-22a (owner, 2026-12-11: setup commands come approved with the plan): the commands that prepare a fresh copy of the
    /// project (install its dependencies), written by the planner from the repository's own files. The app runs each entry exactly
    /// as written, through the proof runner, before the executor's session and before the proof; approving the task approves them
    /// like proof lines (LTP-074 a/b, the same file hash, DLV-005). Empty: nothing to prepare.
    /// </summary>
    public IReadOnlyList<string> Setup { get; init; } = [];

    /// <summary>
    /// M3-22a: the repository-relative files <see cref="Setup"/> reads (manifests and lock files). The setup runs only once one of
    /// them exists, and again whenever their content changes. Empty with a setup: it runs once per workspace.
    /// </summary>
    public IReadOnlyList<string> SetupInputs { get; init; } = [];

    /// <summary>
    /// M3-22d (owner, 2026-12-11): a short plain name for the proof ("the cart test"), written by the planner for the Board's
    /// cards and the plan ("Proof: the cart test"). Optional and display only: absent, a list, one longer than
    /// <see cref="MaxProofName"/> characters or one with control characters reads as null, never as a plan error (plans written
    /// before it have none); the app then shows the first proof line.
    /// </summary>
    public string? ProofName { get; init; }

    /// <summary>M3-22d: the longest proof name kept (a Ready card is about 150 px wide).</summary>
    public const int MaxProofName = 60;

    /// <summary>M3-22d: a proof name kept only when it is one short line (display only, so anything else is dropped).</summary>
    public static string? PlainProofName(string? name) =>
        name is { Length: > 0 and <= MaxProofName } n && !n.Any(char.IsControl) ? n : null;

    public const string ObjectiveSection = "Objective";
    public const string CriteriaSection = "Acceptance Criteria";

    private static readonly HashSet<string> Known = ["id", "title", "depends_on", "scope", "tier", "skills", "proof", "covers", "setup", "setup_inputs", "proof_name"];

    private static readonly string[] ListFields = ["depends_on", "scope", "skills", "proof", "covers", "setup", "setup_inputs"];

    private static readonly string[] Sections = [ObjectiveSection, CriteriaSection];

    private static readonly Dictionary<string, TaskTier> Tiers = new(StringComparer.Ordinal)
    {
        ["simple"] = TaskTier.Simple,
        ["normal"] = TaskTier.Normal,
        ["complex"] = TaskTier.Complex,
    };

    public static string TierCode(TaskTier tier) => Tiers.First(t => t.Value == tier).Key;

    /// <summary>Parses one task file; bad input is a coded error, never an exception.</summary>
    public static Result<TaskDocument, DeliveryError> Parse(string text)
    {
        var parsed = FrontMatter.Parse(text);
        if (!parsed.TryGetValue(out var doc))
        {
            return parsed.Error;
        }
        var id = doc.RequireString("id");
        var title = doc.RequireString("title");
        var tier = doc.RequireString("tier");
        foreach (var field in new[] { id, title, tier })
        {
            if (!field.IsSuccess)
            {
                return field.Error;
            }
        }
        var lists = ListFields.Select(doc.List).ToList();
        foreach (var list in lists)
        {
            if (!list.IsSuccess)
            {
                return list.Error;
            }
        }
        var (dependsOn, scope, skills, proof, covers) = (lists[0].Value, lists[1].Value, lists[2].Value, lists[3].Value, lists[4].Value);
        var (setup, setupInputs) = (lists[5].Value, lists[6].Value);
        if (!DeliveryIds.IsValid(id.Value))
        {
            return new DeliveryError(DeliveryCodes.InvalidId, $"task id '{id.Value}' is not valid (DLV-007)");
        }
        if (dependsOn.FirstOrDefault(d => !DeliveryIds.IsValid(d)) is { } badDep)
        {
            return new DeliveryError(DeliveryCodes.InvalidId, $"depends_on id '{badDep}' is not valid (DLV-007)");
        }
        if (!Tiers.TryGetValue(tier.Value, out var t))
        {
            return new DeliveryError(DeliveryCodes.UnknownTier, $"tier '{tier.Value}' is not simple, normal or complex");
        }
        if (proof.Count == 0 || proof.Any(string.IsNullOrWhiteSpace))
        {
            return new DeliveryError(DeliveryCodes.EmptyProof, "`proof` needs at least one command and no empty entries");
        }
        if (setup.Any(string.IsNullOrWhiteSpace) || setupInputs.Any(string.IsNullOrWhiteSpace))
        {
            return new DeliveryError(DeliveryCodes.EmptySetup, "`setup` and `setup_inputs` cannot have empty entries");
        }
        var sections = MarkdownSections.Split(doc.Body);
        foreach (var name in Sections)
        {
            if (!sections.ContainsKey(name))
            {
                return new DeliveryError(DeliveryCodes.MissingSection, $"section `## {name}` is missing (RPL-017)");
            }
        }
        var criteria = MarkdownSections.NumberedItems(sections[CriteriaSection]).Select(i => i.Text).ToList();
        if (criteria.Count == 0)
        {
            return new DeliveryError(DeliveryCodes.NoCriteria, "`## Acceptance Criteria` has no numbered criterion (RPL-018)");
        }
        return new TaskDocument(
            id.Value, title.Value, dependsOn, scope, t, skills, proof.Select(p => p.Trim()).ToList(), covers,
            sections[ObjectiveSection], criteria, doc.UnknownFields(Known))
        {
            Setup = setup.Select(c => c.Trim()).ToList(),
            SetupInputs = setupInputs.Select(f => f.Trim()).ToList(),
            ProofName = PlainProofName(doc.OptionalString("proof_name")),
        };
    }
}

/// <summary>A parse problem tied to the file it came from.</summary>
public sealed record TaskFileProblem(string FileName, DeliveryError Error);

/// <summary>The parsed tasks of a spec; a file with a problem is left out and reported.</summary>
public sealed record TaskSet(IReadOnlyList<TaskDocument> Tasks, IReadOnlyList<TaskFileProblem> Problems)
{
    /// <summary>
    /// Parses every task file. The id must equal the file name without <c>.md</c> (<c>id_mismatch</c>); ids are
    /// unique case-insensitively, because Windows paths and branch refs are (<c>duplicate_id</c>, every copy reported).
    /// </summary>
    public static TaskSet Parse(IEnumerable<(string FileName, string Text)> files)
    {
        var tasks = new List<(string File, TaskDocument Task)>();
        var problems = new List<TaskFileProblem>();
        foreach (var (file, text) in files)
        {
            var r = TaskDocument.Parse(text);
            if (!r.IsSuccess)
            {
                problems.Add(new(file, r.Error));
            }
            else if (!string.Equals(Path.GetFileNameWithoutExtension(file), r.Value.Id, StringComparison.Ordinal))
            {
                problems.Add(new(file, new DeliveryError(DeliveryCodes.IdMismatch, $"task id '{r.Value.Id}' does not match the file name")));
            }
            else
            {
                tasks.Add((file, r.Value));
            }
        }
        var duplicates = tasks.GroupBy(t => t.Task.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).SelectMany(g => g).ToList();
        problems.AddRange(duplicates.Select(d => new TaskFileProblem(d.File, new DeliveryError(DeliveryCodes.DuplicateId, $"task id '{d.Task.Id}' is used by more than one file"))));
        return new TaskSet(tasks.Except(duplicates).Select(t => t.Task).ToList(), problems);
    }
}
