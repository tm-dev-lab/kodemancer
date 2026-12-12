using System.Text;
using System.Text.Json;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Fix;

/// <summary>One task of a proposed fix, as the app wrote its file: the id the app gave it and the file's full text.</summary>
public sealed record FixTaskFile(string TaskId, string Content)
{
    public string FileName => TaskId + ".md";
}

/// <summary>
/// M3-33: the fix the planner proposes for a held feature: a short title, the plain-words explanation of what went wrong and
/// what it proposes (shown in the conversation, redacted), one line on what it looked at, and the task files the app wrote
/// from the planner's fields (ids and order are the app's, after every task the feature already has).
/// </summary>
public sealed record FixDraft(string Title, string Explanation, string LookedAt, IReadOnlyList<FixTaskFile> Tasks)
{
    /// <summary>
    /// A short identity of what the person was shown (title, explanation, task files): approval names it, so a draft that
    /// changed since is refused (<see cref="FixCodes.DraftChanged"/>), as M3-34's grant names the paths shown.
    /// </summary>
    public string Fingerprint()
    {
        var b = new StringBuilder().Append(Title).Append('\0').Append(Explanation).Append('\0').Append(LookedAt);
        foreach (var t in Tasks)
            b.Append('\0').Append(t.TaskId).Append('\0').Append(t.Content);
        return AtomicFile.Hash(Encoding.UTF8.GetBytes(b.ToString()));
    }
}

/// <summary>
/// M3-33: the planning of one fix round, saved after every turn to <c>state/&lt;spec&gt;.fixplan.json</c> so an interrupted
/// planning resumes from it. <see cref="Round"/> is the fix's number (the feature's approved fixes plus one); a file of an
/// earlier round is stale and a new planning starts over. The changes asked for are stored redacted (DLV-048).
/// </summary>
public sealed record FixPlanState(int Version, string SpecId, int Round, IReadOnlyList<string> Changes, int Turns)
{
    public const int CurrentVersion = 1;

    public FixDraft? Draft { get; init; }

    /// <summary>What planning this fix has cost so far (the planner's calls only; they are in the spend log too).</summary>
    public decimal Usd { get; init; }

    /// <summary>The draft was approved (<see cref="DeliveryRunner.ApproveFix"/>): its tasks belong to the feature now.</summary>
    public bool Approved { get; init; }

    public static FixPlanState Start(string specId, int round) => new(CurrentVersion, specId, round, [], 0);
}

/// <summary>Compare-before-write store of <see cref="FixPlanState"/> (DLV-005/006), like the planner's.</summary>
public sealed class FixPlanStore(DeliveryPaths paths, string specId)
{
    private string? _hash;

    private string File => paths.FixPlanFile(specId);

    public Result<FixPlanState?, DeliveryError> Load()
    {
        var read = AtomicFile.Read(File);
        if (!read.TryGetValue(out var file))
            return read.Error;
        if (!file.Exists)
        {
            _hash = null;
            return Result.Ok<FixPlanState?, DeliveryError>(null);
        }
        var state = DeliveryJson.Deserialize<FixPlanState>(file.Bytes);
        if (!state.TryGetValue(out var value))
            return state.Error;
        if (value.Version != FixPlanState.CurrentVersion || value.SpecId != specId || value.Changes is null || value.Round < 1)
            return new DeliveryError(DeliveryCodes.InvalidState, $"the fix planning of `{specId}` is not usable (version {value.Version})");
        _hash = file.Hash;
        return value;
    }

    public DeliveryError? Save(FixPlanState state)
    {
        var written = AtomicFile.Write(File, DeliveryJson.Serialize(state), _hash);
        if (!written.TryGetValue(out var hash))
            return written.Error;
        _hash = hash;
        return null;
    }
}

/// <summary>Stable codes of planning and approving a fix for a held feature (M3-33).</summary>
public static class FixCodes
{
    /// <summary>The feature is not on hold because a goal was not met: there is nothing to plan a fix for.</summary>
    public const string NotHeld = "fix_not_held";

    /// <summary>No proposed fix to approve (none written yet, or it was approved already).</summary>
    public const string NoDraft = "fix_not_planned";

    /// <summary>The proposed fix is for an earlier round, or its task ids are taken by now.</summary>
    public const string DraftStale = "fix_draft_stale";

    /// <summary>The proposed fix changed since the person saw it (another window asked for a change): nothing is approved.</summary>
    public const string DraftChanged = "fix_draft_changed";

    /// <summary>The feature has a spending limit and its spend log cannot be read: what is left is unknown, so nothing is planned.</summary>
    public const string SpendUnknown = "fix_spend_unknown";

    /// <summary>The planner ended without proposing a fix.</summary>
    public const string Missing = "fix_missing";

    /// <summary>A <c>write_fix</c> call was refused (fields missing or the tasks fail the plan check).</summary>
    public const string Invalid = "fix_invalid";
}

/// <summary>
/// M3-33: what the fix is about, from the held feature's state: the goals the final check found unmet with the reviewer's words,
/// or the failed test when no goal was judged. Pure.
/// </summary>
public sealed record FixContext(IReadOnlyList<FinalCriterion> Unmet, IReadOnlyList<string> FailedTests)
{
    public static FixContext Of(SpecState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var final = state.Final;
        var unmet = final?.Criteria.Where(c => c.Status == FinalCriterionStatus.NotMet).ToList() ?? [];
        var failed = final?.Proofs.Where(p => p.ExitCode is not 0).Select(p => p.Command).ToList() ?? [];
        return new FixContext(unmet, failed);
    }
}

/// <summary>
/// M3-33: a fix task the planner described as fields; the app writes its file (front matter in JSON-quoted YAML, the plan's
/// file format) so ids, order and dependencies are never the model's.
/// </summary>
public sealed record FixTaskFields(string Title, string Objective, IReadOnlyList<string> Criteria, IReadOnlyList<string> Scope,
    IReadOnlyList<string> Proof, TaskTier Tier, IReadOnlyList<string> Covers)
{
    /// <summary>
    /// M3-22a (review F-01): the fix task's setup and its inputs, written into the file so approving the fix approves them under
    /// the same file hash (DLV-005, LTP-074 a). The tool fills them from the feature's tasks when the planner gives none.
    /// </summary>
    public IReadOnlyList<string> Setup { get; init; } = [];

    public IReadOnlyList<string> SetupInputs { get; init; } = [];

    /// <summary>M3-22k: the feature's skills, already approved with it (their spec copies and hashes).</summary>
    public IReadOnlyList<string> Skills { get; init; } = [];

    /// <summary>M3-22d: the proof's short plain name, when the fix planner gave one (display only).</summary>
    public string? ProofName { get; init; }

    /// <summary>JSON strings are YAML double-quoted scalars; the relaxed encoder keeps the file readable (apostrophes, accents).</summary>
    private static readonly JsonSerializerOptions Quoted = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The task file text, depending on every task the feature already has and on the fix tasks before it.</summary>
    public string Render(string id, IReadOnlyList<string> dependsOn)
    {
        static string Q(string v) => JsonSerializer.Serialize(v, Quoted);
        static string L(IEnumerable<string> v) => "[" + string.Join(", ", v.Select(Q)) + "]";
        var b = new StringBuilder("---\n");
        b.Append("id: ").Append(id).Append('\n');
        b.Append("title: ").Append(Q(Title)).Append('\n');
        b.Append("depends_on: ").Append(L(dependsOn)).Append('\n');
        b.Append("scope: ").Append(L(Scope)).Append('\n');
        b.Append("tier: ").Append(TaskDocument.TierCode(Tier)).Append('\n');
        b.Append("skills: ").Append(L(Skills)).Append('\n');
        b.Append("proof: ").Append(L(Proof)).Append('\n');
        if (ProofName is { } name)
            b.Append("proof_name: ").Append(Q(name)).Append('\n');
        if (Setup.Count > 0)
            b.Append("setup: ").Append(L(Setup)).Append('\n');
        if (SetupInputs.Count > 0)
            b.Append("setup_inputs: ").Append(L(SetupInputs)).Append('\n');
        b.Append("covers: ").Append(L(Covers)).Append('\n');
        b.Append("---\n## Objective\n").Append(Objective.Trim()).Append("\n## Acceptance Criteria\n");
        for (var i = 0; i < Criteria.Count; i++)
            b.Append(i + 1).Append(". ").Append(Criteria[i].ReplaceLineEndings(" ").Trim()).Append('\n');
        return b.ToString();
    }
}
