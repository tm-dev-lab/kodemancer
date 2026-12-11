using System.Text;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Delivery.Intake;

/// <summary>
/// Notes another AI tool keeps in the repository: one file, or a folder of rule files (<see cref="Files"/> &gt; 1). The
/// paths are repository-relative with <c>/</c>.
/// </summary>
public sealed record AgentNote(string Path, IReadOnlyList<string> Files)
{
    public bool IsFolder => Files.Count != 1 || Files[0] != Path;
}

/// <summary>The notes found (only what can be read inside the repository) and the paths skipped because they lead outside it.</summary>
public sealed record NotesScan(IReadOnlyList<AgentNote> Notes, IReadOnlyList<string> Skipped);

/// <summary>
/// M3-23: the instruction files other AI coding tools keep in a repository (a single instructions file at the root, a
/// rules folder, an editor's instructions file). They are read as context and listed as read; the app never writes,
/// moves or copies them (no write path exists here). Only the repository root and the analysed part's root are looked
/// at: these files are conventions about where they live, not a stack list (principle 8). Review F-02: the same
/// containment as <c>read_file</c> (<see cref="PathSandbox"/>, LTP-040): a link or reparse point whose target is outside
/// the repository is skipped and named, a linked folder is never walked, and each file is read through a bounded stream.
/// </summary>
public static class AgentNotes
{
    public const int MaxBytesEach = 8 * 1024;
    public const int MaxBytesTotal = 32 * 1024;

    /// <summary>How deep a rules folder is walked (its own files and four levels of subfolders).</summary>
    private const int MaxDepth = 4;

    /// <summary>Single files, relative to a root.</summary>
    private static readonly string[] SingleFiles =
    [
        "AGENTS.md", "CLAUDE.md", "GEMINI.md", "CONVENTIONS.md", ".cursorrules", ".windsurfrules", ".clinerules",
        ".github/copilot-instructions.md",
    ];

    /// <summary>Folders whose Markdown files are rules (each folder is one entry).</summary>
    private static readonly string[] RuleFolders = [".cursor/rules", ".clinerules", ".github/instructions", ".windsurf/rules"];

    /// <summary>The notes at the repository root and, when given, at <paramref name="focus"/>'s root; sorted, no duplicates.</summary>
    public static IReadOnlyList<AgentNote> Find(string repoRoot, string? focus = null) => Scan(repoRoot, focus).Notes;

    /// <summary><see cref="Find"/>, with the paths skipped because they lead outside the repository.</summary>
    public static NotesScan Scan(string repoRoot, string? focus = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(repoRoot);
        var sandbox = new PathSandbox(Path.GetFullPath(repoRoot));
        var found = new List<AgentNote>();
        var skipped = new List<string>();
        foreach (var prefix in focus is { Length: > 0 } f ? new[] { "", f.Trim('/') + "/" } : [""])
        {
            foreach (var rel in SingleFiles.Select(name => prefix + name))
            {
                if (Inside(sandbox, rel, skipped) is { } real && File.Exists(real))
                    found.Add(new AgentNote(rel, [rel]));
            }
            foreach (var rel in RuleFolders.Select(folder => prefix + folder))
            {
                if (Inside(sandbox, rel, skipped) is not { } real || !Directory.Exists(real))
                    continue;
                var files = new List<string>();
                Walk(sandbox, rel, 0, files, skipped);
                if (files.Count > 0)
                    found.Add(new AgentNote(rel, files.Order(StringComparer.Ordinal).ToList()));
            }
        }
        return new NotesScan(found.DistinctBy(n => n.Path, StringComparer.Ordinal).OrderBy(n => n.Path, StringComparer.Ordinal).ToList(),
            skipped.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// The notes' text for the analysis' opening message, each file cut at <see cref="MaxBytesEach"/> bytes and all of them at
    /// <see cref="MaxBytesTotal"/> (a cut is said). A file that cannot be read, or now leads outside the repository, is named
    /// with the reason, never skipped silently.
    /// </summary>
    public static string Contents(string repoRoot, IReadOnlyList<AgentNote> notes)
    {
        ArgumentNullException.ThrowIfNull(notes);
        var sandbox = new PathSandbox(Path.GetFullPath(repoRoot));
        var b = new StringBuilder();
        var total = 0;
        foreach (var file in notes.SelectMany(n => n.Files))
        {
            if (total >= MaxBytesTotal)
            {
                b.Append("### ").Append(file).Append("\n(not included: the notes are long; read it with read_file if needed)\n\n");
                continue;
            }
            b.Append("### ").Append(file).Append('\n');
            var resolved = sandbox.Resolve(file);
            if (!resolved.TryGetValue(out var path))
            {
                b.Append("(not read: ").Append(resolved.Error).Append(")\n\n");
                continue;
            }
            var read = ReadBounded(path.Real, Math.Min(MaxBytesEach, MaxBytesTotal - total));
            if (!read.TryGetValue(out var text))
            {
                b.Append("(could not be read: ").Append(read.Error).Append(")\n\n");
                continue;
            }
            total += text.Bytes;
            b.Append(text.Text).Append(text.Cut ? "\n(cut here; read the rest with read_file)" : "").Append("\n\n");
        }
        return b.ToString();
    }

    /// <summary>The real path of <paramref name="rel"/> when it stays inside the repository; otherwise null, named in <paramref name="skipped"/> when it exists.</summary>
    private static string? Inside(PathSandbox sandbox, string rel, List<string> skipped)
    {
        var resolved = sandbox.Resolve(rel);
        if (resolved.TryGetValue(out var path))
            return path.Real;
        var lexical = Path.Combine(sandbox.Root, rel.Replace('/', Path.DirectorySeparatorChar));
        if (IsLink(lexical) || File.Exists(lexical) || Directory.Exists(lexical))
            skipped.Add(rel);
        return null;
    }

    /// <summary>A rules folder, walked by hand: a linked subfolder is never entered, a linked file must resolve inside the repository.</summary>
    private static void Walk(PathSandbox sandbox, string rel, int depth, List<string> files, List<string> skipped)
    {
        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = new DirectoryInfo(Path.Combine(sandbox.Root, rel.Replace('/', Path.DirectorySeparatorChar))).EnumerateFileSystemInfos().ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            skipped.Add(rel);
            return;
        }
        foreach (var entry in entries)
        {
            var child = rel + "/" + entry.Name;
            if (entry is DirectoryInfo)
            {
                if (IsLink(entry))
                    skipped.Add(child);
                else if (depth < MaxDepth)
                    Walk(sandbox, child, depth + 1, files, skipped);
                continue;
            }
            if (!entry.Name.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && !entry.Name.EndsWith(".mdc", StringComparison.OrdinalIgnoreCase))
                continue;
            if (Inside(sandbox, child, skipped) is { } real && File.Exists(real))
                files.Add(child);
        }
    }

    private static bool IsLink(string path)
    {
        try
        {
            return IsLink(new FileInfo(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static bool IsLink(FileSystemInfo entry) =>
        entry.Exists && (entry.LinkTarget is not null || entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
        || (!entry.Exists && entry.LinkTarget is not null);

    private sealed record Bounded(string Text, int Bytes, bool Cut);

    /// <summary>At most <paramref name="max"/> bytes, the length checked first; a character cut at the boundary is dropped.</summary>
    private static Result<Bounded, string> ReadBounded(string path, int max)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = stream.Length;
            var buffer = new byte[(int)Math.Min(Math.Max(max, 0), length)];
            var n = 0;
            while (n < buffer.Length && stream.Read(buffer, n, buffer.Length - n) is var got and > 0)
                n += got;
            var decoder = new UTF8Encoding(false, false).GetDecoder();
            var chars = new char[decoder.GetCharCount(buffer, 0, n, flush: false)];
            decoder.GetChars(buffer, 0, n, chars, 0, flush: false);
            var text = new string(chars);
            if (text.Length > 0 && text[0] == '\uFEFF')
                text = text[1..];
            return new Bounded(text, n, length > n);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }
}
