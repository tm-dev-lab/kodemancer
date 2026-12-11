using System.Text;

namespace Kodemancer.Core.Delivery.Intake;

/// <summary>How the project is built or proven, as its own files say: a plain label and the exact command.</summary>
public sealed record ProfileStep(string Label, string Command);

/// <summary>A file of notes for other AI tools that the analysis read (never changed): its path and what it holds.</summary>
public sealed record ProfileNote(string Path, string Holds);

/// <summary>One question the analysis could not settle from the repository (two to four answers, one recommended).</summary>
public sealed record ProfileQuestion(string Text, IReadOnlyList<string> Options, int Recommended);

/// <summary>
/// M3-23: <c>.kodemancer/project.md</c>, the project profile. What the project is, its layout, how it builds and proves
/// itself as its own files say (no stack list, BLUEPRINT principles 8 and 9), its conventions, the commands proposed for
/// the allowlist, the notes for other AI tools that were read, and at most one open question. The analysis writes it
/// (<see cref="WriteProfileTool"/>); the human changes it only through the app's conversation (owner Q4); the planner reads
/// it for every feature (<see cref="Planner.PlannerSnapshot"/>). <see cref="AnalyzedCommit"/> is HEAD when it was written,
/// the base of the staleness check (<see cref="ProfileDrift"/>).
/// </summary>
public sealed record ProjectProfile
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    public required string AnalyzedCommit { get; init; }

    public required DateTimeOffset AnalyzedAt { get; init; }

    /// <summary>Files tracked at <see cref="AnalyzedCommit"/>, for the staleness check.</summary>
    public int Files { get; init; }

    /// <summary>The part of a large repository the analysis was about (a top folder); null for the whole repository.</summary>
    public string? Focus { get; init; }

    /// <summary>The human said "Looks right"; until then the planner is told the profile is not checked yet.</summary>
    public bool Reviewed { get; init; }

    /// <summary>How long the analysis took and what it cost ("Finished in 3 min 10 s · cost $0.84").</summary>
    public int Seconds { get; init; }

    public decimal Usd { get; init; }

    /// <summary>Review F-03: false when the model had no price, so <see cref="Usd"/> is not what was spent (written as "unknown").</summary>
    public bool Priced { get; init; } = true;

    public required string WhatItIs { get; init; }

    public string Layout { get; init; } = "";

    public IReadOnlyList<ProfileStep> Steps { get; init; } = [];

    /// <summary>Plain lines under the steps ("The database tests need Docker running on this PC.").</summary>
    public string BuildNotes { get; init; } = "";

    public string Conventions { get; init; } = "";

    /// <summary>Proposed allowlist patterns; written to the project's list only when the human agrees (never by the analysis).</summary>
    public IReadOnlyList<string> Commands { get; init; } = [];

    public IReadOnlyList<ProfileNote> Notes { get; init; } = [];

    public ProfileQuestion? Question { get; init; }

    /// <summary>Questions the human answered, as "question -> answer" lines.</summary>
    public IReadOnlyList<string> Decided { get; init; } = [];

    /// <summary>"Looks right": reviewed, and the open question answered with option <paramref name="answer"/> (its index).</summary>
    public ProjectProfile Approve(int? answer)
    {
        if (Question is not { } q)
            return this with { Reviewed = true };
        var chosen = answer is { } i && i >= 0 && i < q.Options.Count ? i : q.Recommended;
        return this with { Reviewed = true, Question = null, Decided = [.. Decided, q.Text.ReplaceLineEndings(" ") + " -> " + q.Options[chosen]] };
    }

    /// <summary>The file's text (<see cref="ProfileFormat"/>).</summary>
    public string Render() => ProfileFormat.Render(this);

    public byte[] Bytes() => Encoding.UTF8.GetBytes(Render());
}

/// <summary>Stable codes of the project intake (M3-23).</summary>
public static class IntakeCodes
{
    /// <summary>The profile file is not in the expected shape (edited by hand, or cut by a crash).</summary>
    public const string ProfileUnreadable = "profile_unreadable";

    /// <summary>The analysis ended without calling <c>write_profile</c>.</summary>
    public const string ProfileNotWritten = "profile_not_written";

    /// <summary><c>write_profile</c> was called with fields the app refuses (said to the model, never to the human).</summary>
    public const string ProfileInvalid = "profile_invalid";

    /// <summary>The part asked for is not a folder of this repository.</summary>
    public const string FocusInvalid = "focus_invalid";

    /// <summary>The repository is big: the analysis asks which part comes first (gap2/IntakeEdges B).</summary>
    public const string LargeRepo = "large_repo";

    /// <summary>The analysis was stopped by the human; what it read is kept for the next one.</summary>
    public const string Stopped = "intake_stopped";

    /// <summary>The analysis reached its spending limit before writing the profile.</summary>
    public const string LimitReached = "intake_limit_reached";

    /// <summary>The model failed or the loop ended early.</summary>
    public const string Failed = "intake_failed";
}
