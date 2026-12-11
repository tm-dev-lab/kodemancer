using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Delivery.Executor;

/// <summary>
/// M3-34: the person allowed these exact paths for one task, beyond its scope, when it asked for them (<c>needs_scope</c>). Stored
/// on the task's state in the same save as the answer, so a killed or resumed run keeps it; kept through the task's retries and
/// reworks (a reopen keeps the state's other fields), never shared with another task.
/// </summary>
/// <param name="Paths">Exact repository-relative paths, <c>/</c>-joined, as <see cref="ScopeGrants.Check"/> normalised them.</param>
public sealed record ScopeGrant(IReadOnlyList<string> Paths, DateTimeOffset At);

/// <summary>A requested path that can never be allowed, with its stable code (<see cref="ScopeGrants"/> codes).</summary>
public sealed record GrantRefusal(string Path, string Code);

/// <summary>What of a scope request can be allowed: the exact paths, and the ones refused with a code.</summary>
public sealed record GrantCheck(IReadOnlyList<string> Grantable, IReadOnlyList<GrantRefusal> Refused);

/// <summary>
/// M3-34: one pure check for every place that offers or applies a grant (<see cref="Runner.Unblock"/>, the CLI's
/// <c>status</c>, the app's panel), so the count a button shows is the count the engine grants. A grant is an exact path:
/// a pattern, a folder or the root would widen the scope, so they are refused. A path outside the repository, inside
/// <c>.git</c> or <c>.kodemancer</c>, or under any protected entry (<see cref="PathFacts.ProtectedEntry"/>, LTP-041/LTP-082:
/// a write there always goes to the human, once) is refused too. The Windows rules apply on every OS (the stricter reading).
/// </summary>
public static class ScopeGrants
{
    /// <summary>Absolute, a drive, a device or UNC path, <c>..</c>, or a name Windows refuses.</summary>
    public const string OutsideRepository = "grant_outside_repository";

    /// <summary>Under <c>.git</c>, <c>.kodemancer</c> or another protected entry (LTP-041, DLV-024).</summary>
    public const string ProtectedPath = "grant_protected_path";

    /// <summary>A pattern (<c>*</c>), a folder (a trailing separator) or the repository root: not one exact file.</summary>
    public const string NotOneFile = "grant_not_one_file";

    /// <summary>
    /// A name that would not be the file the person read: Unicode format characters (bidirectional overrides, zero-width
    /// marks), or a path Windows would turn into another one (trailing dots or spaces).
    /// </summary>
    public const string UnsafeName = "grant_unsafe_name";

    /// <summary>The request saved now is not the one the person was shown: nothing is granted; they look again.</summary>
    public const string RequestChanged = "grant_request_changed";

    /// <summary>Every path the task asked for is refused, so <c>allow_files</c> is not offered.</summary>
    public const string NothingToGrant = "grant_nothing_to_allow";

    public static GrantCheck Check(IEnumerable<string> requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        var grantable = new List<string>();
        var refused = new List<GrantRefusal>();
        foreach (var raw in requested)
        {
            var (path, code) = One(raw);
            if (code is not null)
                refused.Add(new GrantRefusal(raw, code));
            else if (!grantable.Contains(path!, StringComparer.OrdinalIgnoreCase))
                grantable.Add(path!);
        }
        return new GrantCheck(grantable, refused);
    }

    /// <summary>The paths the task's last scope request names, while it waits on that request; else none.</summary>
    public static IReadOnlyList<string> Requested(TaskState task)
    {
        ArgumentNullException.ThrowIfNull(task);
        // Review F-04: the same file asked twice (another case, `./`, `\\`) is listed once, so the title's count is the button's.
        return task is { Status: DeliveryTaskStatus.NeedsYou, NeedsYou: [.., { Kind: NeedsYouKind.NeedsScope }], LastResult.NeedsScope: { } asked }
            ? asked.Paths.DistinctBy(Canonical, StringComparer.OrdinalIgnoreCase).ToList()
            : [];
    }

    /// <summary>
    /// Review F-01: the person's answer names the paths the panel or <c>status</c> showed; null when the caller did not say.
    /// Null when they match what the engine would grant now (any order, any case), else the coded refusal.
    /// </summary>
    public static DeliveryError? Unchanged(TaskState task, IReadOnlyList<string>? shown)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (shown is null)
            return null;
        var now = Offer(task).Grantable;
        var same = shown.Select(Canonical).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return same.SetEquals(now) && shown.Count > 0
            ? null
            : new DeliveryError(RequestChanged, $"task '{task.TaskId}' now asks for {(now.Count == 0 ? "nothing that can be allowed" : string.Join(", ", now))}, "
                + $"not {string.Join(", ", shown)}; nothing was allowed");
    }

    /// <summary>The path as asked, with only <c>\\</c> as <c>/</c>, empty and <c>.</c> segments dropped.</summary>
    private static string Canonical(string raw) =>
        string.Join('/', (raw ?? string.Empty).Trim().Replace('\\', '/').Split('/').Where(p => p.Length > 0 && p != "."));

    /// <summary>What the panel and <c>status</c> offer for the task's current scope request.</summary>
    public static GrantCheck Offer(TaskState task) => Check(Requested(task));

    /// <summary>Every path the person allowed for this task, in order, once each.</summary>
    public static IReadOnlyList<string> Granted(TaskState task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.ScopeGrants.SelectMany(g => g.Paths).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The reviewer's line on the person's grant (changes there are expected, still judged like any change); empty without one.</summary>
    public static string ForReviewer(TaskState task) => Granted(task) is { Count: > 0 } granted
        ? "\nFiles outside the task's scope that the human allowed for this task (their decision, not a finding by itself):\n- " + string.Join("\n- ", granted)
        : string.Empty;

    /// <summary>The human's note, followed by the requested paths that were not allowed (they must stay unchanged); null when both are empty.</summary>
    public static string? RefusedNote(GrantCheck offer, string? note)
    {
        ArgumentNullException.ThrowIfNull(offer);
        if (offer.Refused.Count == 0)
            return note;
        var refused = "These paths were not allowed and must stay unchanged: " + string.Join(", ", offer.Refused.Select(r => r.Path)) + ".";
        return string.IsNullOrWhiteSpace(note) ? refused : note.Trim() + "\n" + refused;
    }

    private static (string? Path, string? Code) One(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return (null, OutsideRepository);
        var trimmed = raw.Trim();
        if (trimmed.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
            return (null, UnsafeName);
        if (trimmed.Contains('*', StringComparison.Ordinal) || trimmed.EndsWith('/') || trimmed.EndsWith('\\'))
            return (null, NotOneFile);
        var normalized = PathRules.Normalize(trimmed, windows: true);
        if (!normalized.TryGetValue(out var path))
            return (null, OutsideRepository);
        if (path == ".")
            return (null, NotOneFile);
        if (!string.Equals(path, Canonical(trimmed), StringComparison.Ordinal))
            return (null, UnsafeName); // Windows would write another name (`a.md.` is `a.md`)
        if (PathRules.HasGitComponent(path) || PathFacts.ProtectedEntry(path.Split('/'), windows: true) is not null)
            return (null, ProtectedPath);
        return (path, null);
    }
}
