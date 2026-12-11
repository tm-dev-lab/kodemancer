using Kodemancer.Core.Delivery;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Session;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Review;

/// <summary>How Open in editor hands a file to Windows: its default app, or the edit verb for a file that would run as code.</summary>
public enum OpenVerb
{
    Open,
    Edit,
}

/// <summary>
/// M3-12: opens a changed file with an app (Open in editor). False when Windows could not open it (no app for it, or the edit
/// verb is not registered); the page then says so. The tests use a fake: nothing is opened.
/// </summary>
public interface IFileOpener
{
    bool Open(string path, OpenVerb verb);
}

/// <summary>
/// M3-12: which verb Open in editor uses. A file the AI wrote must never run by being opened, so this is an allowlist: only
/// passive types (plain text, source and data that no interpreter registers to run on "open", and images) open with their
/// default app. Everything else, a file with no extension included, uses the edit verb, which opens it in an editor
/// (Notepad by default) or fails; it never falls back to "open". The name is read as Windows reads it: trailing dots and
/// spaces are dropped (<c>x.cmd.</c> is <c>x.cmd</c>), and a name with a stream (<c>a.txt:b</c>) is never opened.
/// </summary>
public static class EditorRule
{
    private static readonly HashSet<string> Passive = new(StringComparer.OrdinalIgnoreCase)
    {
        // Text and docs.
        ".txt", ".md", ".markdown", ".rst", ".adoc", ".log", ".csv", ".tsv",
        // Data and settings.
        ".json", ".jsonc", ".json5", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf", ".editorconfig", ".gitignore",
        ".gitattributes", ".lock", ".xml", ".sql", ".graphql", ".gql", ".proto", ".env",
        // Source that no interpreter runs on "open" (not .js, .jsx, .py, .rb, .pl, .php, .ps1, .sh: those can run; not
        // .html or .svg either: a browser runs their scripts).
        ".ts", ".tsx", ".mts", ".cts", ".cs", ".fs", ".vb", ".java", ".kt", ".kts", ".scala", ".go", ".rs", ".c", ".h",
        ".cc", ".cpp", ".cxx", ".hpp", ".hh", ".m", ".mm", ".swift", ".dart", ".css", ".scss", ".sass", ".less", ".vue", ".svelte",
        ".razor", ".cshtml",
        // Images.
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".tif", ".tiff",
    };

    /// <param name="path">The full path that is opened (the containment check's), so its name is the one Windows sees.</param>
    public static OpenVerb VerbFor(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var slash = path.LastIndexOfAny(['/', '\\']);
        var name = path[(slash + 1)..].TrimEnd('.', ' ');
        if (name.Contains(':', StringComparison.Ordinal))
            return OpenVerb.Edit;
        var ext = Path.GetExtension(name);
        return ext.Length > 0 && Passive.Contains(ext) ? OpenVerb.Open : OpenVerb.Edit;
    }
}

/// <summary>
/// M3-12: answers a Supervised acceptance wait with one of its code-generated options (<c>accept</c>, <c>retry</c>), as the
/// CLI's <c>unblock</c> does; null when saved, else the coded failure. A seam so the Linux tests need no runner.
/// </summary>
public delegate DeliveryError? ReviewAnswer(string root, string specId, string taskId, string option, string? note);

/// <summary>What the Review page uses from outside.</summary>
/// <param name="OpenBoard">The empty state's "Open the board".</param>
public sealed record ReviewDeps(IUiDispatcher Dispatcher, IClipboard Clipboard, IFileOpener Opener, ReviewAnswer Answer, TimeProvider Time,
    LabOf Labs, Action OpenBoard)
{
    /// <summary>The app's <see cref="ReviewAnswer"/>: Hosting's <c>unblock</c> under the feature's run lock; no model is called.</summary>
    public static DeliveryError? HostedAnswer(string root, string specId, string taskId, string option, string? note)
    {
        var done = DeliveryService.Unblock(Hosting.HostContext.System(), root, new DeliverySettings(specId), taskId, option, note);
        return done.IsSuccess ? null : new DeliveryError(done.Error.Code, done.Error.Message);
    }
}

/// <summary>An opener that opens nothing (the default until the app sets its own).</summary>
public sealed class NoFileOpener : IFileOpener
{
    public static NoFileOpener Instance { get; } = new();

    public bool Open(string path, OpenVerb verb) => false;
}
