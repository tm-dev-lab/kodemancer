using System.Text;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>Where the person's version of a file the AI also changed comes from (M3-39).</summary>
public enum SameFileSource
{
    /// <summary>(a) Their uncommitted change in the project folder, where their branch is checked out: "mine" is the working file.</summary>
    Uncommitted,

    /// <summary>(b) Their own commits on their branch since approval: "mine" is the file at their branch's tip.</summary>
    Committed,
}

/// <summary>The person's answer for one file.</summary>
public enum SameFileChoice
{
    /// <summary>The AI combines both changes (a merge first, the model only where that conflicts); every goal is checked again.</summary>
    Join,

    /// <summary>The person's version goes in; every goal is checked again.</summary>
    KeepMine,

    /// <summary>The feature's version goes in, as it was proven.</summary>
    KeepAi,
}

public enum SameFileStage
{
    /// <summary>Waiting for the person (every mode: never answered by the app).</summary>
    Asked,

    /// <summary>Answered; the next run backs up, joins, commits on the feature's branch and checks again.</summary>
    Answered,

    /// <summary>The feature-side commit is built and named in <see cref="SameFileState.Commit"/>; the branch may or may not have moved yet.</summary>
    Committing,

    /// <summary>The answer is on the feature's branch (or needed nothing there); the hand-off puts it into the project.</summary>
    Applied,

    /// <summary>Delivered with this answer (kept for the delivered card's words).</summary>
    Delivered,
}

/// <summary>A version of a file: the SHA-256 of its exact bytes and their length; <see cref="Blob"/> when it is a Git blob.</summary>
public sealed record FileVersion(string Sha256, long Size)
{
    public string? Blob { get; init; }

    public static FileVersion Of(byte[] bytes, string? blob = null) => new(Delivery.AtomicFile.Hash(bytes), bytes.LongLength) { Blob = blob };
}

/// <summary>
/// One file the person and the AI both changed. A null version is a file that does not exist on that side (deleted, or not
/// there yet). <see cref="Base"/> is the version both started from (for a 3-way join).
/// </summary>
public sealed record SameFileEntry(string Path, FileVersion? Mine, FileVersion? Ai, FileVersion? Base)
{
    /// <summary>Either version is binary (a NUL byte in its first 8,000 bytes, as Git decides): it cannot be joined.</summary>
    public bool Binary { get; init; }

    public SameFileChoice? Choice { get; init; }

    /// <summary>The SHA-256 of the joined version once made (stored with the backups, so a rerun never joins twice).</summary>
    public string? Joined { get; init; }

    /// <summary>The joined version needed the model (a plain merge conflicted).</summary>
    public bool JoinedByModel { get; init; }

    /// <summary>
    /// Why Join both was refused for this file and is no longer offered (too large, not text, a secret in it); null when it was not.
    /// Kept when the question is asked again, so the person is never offered a join that cannot be made.
    /// </summary>
    public string? JoinRefused { get; init; }

    /// <summary>Join both needs text on both sides: not for a binary file nor a file one side deleted (keep one of them instead).</summary>
    public bool CanJoin => !Binary && Mine is not null && Ai is not null && JoinRefused is null;
}

/// <summary>
/// M3-39: the question "you and the AI changed the same file", for one integration tip and one base tip. <see cref="Id"/> names it
/// in the backups. Bound to exact bytes: an answer applies only while every file is still as it was asked (<see cref="Fingerprint"/>),
/// so a person who keeps working is asked again and nothing is ever overwritten on a stale answer.
/// </summary>
public sealed record SameFileState(string Id, SameFileSource Source, string Tip, string BaseTip, IReadOnlyList<SameFileEntry> Files, SameFileStage Stage,
    DateTimeOffset At)
{
    public DateTimeOffset? AnsweredAt { get; init; }

    /// <summary>
    /// The folder where the person's branch is checked out when asked (the main checkout or a linked worktree; null: checked out
    /// nowhere): the person's working files are read, checked and restored there, and nowhere else (review F-04).
    /// </summary>
    public string? RunIn { get; init; }

    /// <summary>The commit made on the feature's branch for this answer (Committing: planned; Applied: on the branch); null when none was needed.</summary>
    public string? Commit { get; init; }

    /// <summary>
    /// The code of why an earlier answer was not applied (the files changed, the join failed or was withheld): the question is asked
    /// again and says so in plain words; null on a first question and once answered.
    /// </summary>
    public string? AskedAgain { get; init; }

    /// <summary>The answer changed what was proven (Join or Keep mine, or the person's commits brought in), so every goal is checked again.</summary>
    public bool ChecksAgain => Source == SameFileSource.Committed || Files.Any(f => f.Choice is SameFileChoice.Join or SameFileChoice.KeepMine);

    /// <summary>What the question was asked about: the source, both tips and each file's versions (never the answers).</summary>
    public string Fingerprint => Of(Source, Tip, BaseTip, Files);

    public static string Of(SameFileSource source, string tip, string baseTip, IEnumerable<SameFileEntry> files)
    {
        var sb = new StringBuilder().Append(source).Append('|').Append(tip).Append('|').Append(baseTip);
        foreach (var f in files.OrderBy(f => f.Path, StringComparer.Ordinal))
            sb.Append('|').Append(f.Path).Append(':').Append(f.Mine?.Sha256 ?? "-").Append(':').Append(f.Ai?.Sha256 ?? "-");
        return Delivery.AtomicFile.Hash(Encoding.UTF8.GetBytes(sb.ToString()))[..16];
    }
}

/// <summary>Stable codes of the same-file question (M3-39).</summary>
public static class SameFileCodes
{
    /// <summary>No same-file question waits for an answer.</summary>
    public const string NotAsked = "same_file_not_asked";

    /// <summary>The files changed since the question was shown: nothing applied, the question is asked again.</summary>
    public const string Changed = "same_file_changed";

    /// <summary>An answer names a file the question does not hold, leaves one out, or joins a file that cannot be joined.</summary>
    public const string InvalidAnswer = "same_file_invalid_answer";

    /// <summary>Join both needs the AI and no model is available to this run: nothing changed, asked again.</summary>
    public const string JoinUnavailable = "same_file_join_unavailable";

    /// <summary>The AI's joined version was refused (empty, conflict markers left, not one JSON text): nothing changed, asked again.</summary>
    public const string JoinFailed = "same_file_join_failed";

    /// <summary>A version holds what looks like a secret, so it is never sent to a model: nothing changed, asked again.</summary>
    public const string JoinWithheld = "same_file_join_withheld";

    /// <summary>A version is larger than <see cref="SameFileLimits.JoinBytes"/>: never sent to a model; nothing changed, asked again.</summary>
    public const string JoinTooLarge = "same_file_join_too_large";

    /// <summary>A version is not UTF-8 text: never sent to a model (it would come back re-encoded); nothing changed, asked again.</summary>
    public const string JoinNotText = "same_file_join_not_text";

    /// <summary>A warning: the answer was put on the feature's branch; every goal is checked again.</summary>
    public const string Applied = "same_file_applied";
}

/// <summary>The bounds of what Join both sends to a model (review F-06).</summary>
public static class SameFileLimits
{
    /// <summary>The largest version, in bytes, a model is asked to join (each of the three versions).</summary>
    public const int JoinBytes = 256 * 1024;
}

/// <summary>What the joiner gets: the three versions of one file as text (base may be empty: both sides added it).</summary>
public sealed record JoinRequest(string MainRepo, string SpecId, string Path, string Base, string Mine, string Ai);

/// <summary>The joined text, or a coded failure (<see cref="Code"/>); the spend is already in the feature's spend log.</summary>
public sealed record JoinOutcome(string? Text, string? Code, string Detail);

/// <summary>
/// M3-39: the AI step of "Join both", used only where a plain 3-way merge conflicts. One call, no tools; the implementation logs
/// its spend against the feature. Results, never exceptions.
/// </summary>
public interface ISameFileJoiner
{
    Task<JoinOutcome> JoinAsync(JoinRequest request, CancellationToken ct);
}
