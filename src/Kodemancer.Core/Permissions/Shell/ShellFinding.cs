using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Permissions.Shell;

/// <summary>A shell line to check (M1-18b).</summary>
/// <param name="Text">The line exactly as the model wrote it; grant keys and proof matches use it (LTP-073, LTP-074 a).</param>
/// <param name="WorkingDirectory">Working directory relative to the root (<c>.</c> for the root).</param>
/// <param name="Root">Canonical workspace root.</param>
/// <param name="Environment">The child environment; its PATH and PATHEXT resolve native parts (LTP-053).</param>
public sealed record ShellGateRequest(string Text, string WorkingDirectory, string Root, IReadOnlyDictionary<string, string> Environment)
{
    /// <summary>File test for program lookup; defaults to <see cref="ProgramResolver.IsExecutableFile"/>.</summary>
    public Func<string, bool>? IsExecutable { get; init; }

    /// <summary>File test for a <c>&lt;name&gt;.ps1</c> on PATH (review F-01); defaults to <see cref="File.Exists(string)"/>.</summary>
    public Func<string, bool>? FileExists { get; init; }
}

internal enum FindingKind
{
    Allow,
    Ask,
    Deny,
}

/// <summary>The verdict for one part, redirect or unknown fragment of a shell line.</summary>
/// <param name="Kind">Allow, ask or deny.</param>
/// <param name="Subject">What the human sees: the part's canonical command, the redirect, or the fragment.</param>
/// <param name="Reason">Why it asks or is denied.</param>
internal sealed record ShellFinding(FindingKind Kind, string Subject, string? Reason)
{
    /// <summary>Only the human, once: no "always" for it, no run grant, no proof match, no Full auto, no judge.</summary>
    public bool OnceOnly { get; init; }

    /// <summary>A Deny that counts for LTP-018; false for structural refusals and the elevation guidance.</summary>
    public bool IsDenial { get; init; } = true;

    /// <summary>"Always" may save <see cref="Subject"/> (the broker re-checks LTP-072).</summary>
    public bool AlwaysCandidate { get; init; }

    public AlwaysDeniedReason NotAlways { get; init; } = AlwaysDeniedReason.Generic;

    public bool IsFragment { get; init; }

    /// <summary>A native part Full auto may still clear through the danger classifier and the judge (LTP-080..LTP-084).</summary>
    public PreparedCommand? AutoCandidate { get; init; }

    /// <summary>Allowed by Full auto (announced, LTP-085); the judge's reason when it decided.</summary>
    public bool Auto { get; init; }

    public string? JudgeReason { get; init; }

    public static ShellFinding Allow(string subject) => new(FindingKind.Allow, subject, null);

    public static ShellFinding Ask(string subject, string reason) => new(FindingKind.Ask, subject, reason);

    public static ShellFinding HumanOnly(string subject, string reason) => new(FindingKind.Ask, subject, reason) { OnceOnly = true };

    public static ShellFinding Deny(string subject, string reason) => new(FindingKind.Deny, subject, reason);

    /// <summary>Not run and not a denial (structural refusal, LTP-054; elevation guidance, LTP-058).</summary>
    public static ShellFinding Refuse(string subject, string reason) => new(FindingKind.Deny, subject, reason) { IsDenial = false };

    public ApprovalPart ToApprovalPart() => new(Subject, Reason ?? "needs approval")
    {
        OnceOnly = OnceOnly,
        AlwaysCandidate = AlwaysCandidate,
        NotAlways = NotAlways,
        IsFragment = IsFragment,
    };
}
