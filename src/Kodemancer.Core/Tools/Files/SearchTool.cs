using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tools.Files;

/// <summary>
/// search (LTP-049, named search_code there): literal by default, regex on request, glob filter,
/// bounded results. Links are never followed; big and non-UTF-8 files are skipped (LTP-043).
/// M1-17 (market audit Q8, like Claude Code's Grep over ripgrep): the workspace's .gitignore files decide
/// what is skipped (<see cref="WorkspaceIgnore"/>); there is no fixed list of toolchain folders.
/// </summary>
public sealed class SearchTool : ITool
{
    public const int MaxResults = 200;
    private const int MaxSummaryFiles = 20;

    /// <summary>Per-line regex match timeout; a pattern that exceeds it fails the call with a clear error.</summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    public string Name => "search";

    public bool IsReadOnly => true;

    public ToolDefinition Definition { get; } = new(
        "search",
        "Search workspace files line by line. The pattern is a literal substring unless regex is true. Results are "
        + "'<path>:<line>: <text>', capped at max_results (at most 200). Regex is .NET syntax (like ripgrep: \\b, \\s, "
        + "(a|b)...). Files ignored by the workspace's .gitignore files (and .git/info/exclude) are skipped, as are .git, "
        + "symbolic links, files over 1 MiB and non-UTF-8 files; filter paths with glob.",
        ToolArgs.Schema("""
        {"type":"object","additionalProperties":false,"required":["pattern"],"properties":{
          "pattern":{"type":"string","minLength":1,"description":"Text to find (literal unless regex is true)."},
          "regex":{"type":"boolean","default":false,"description":"Treat pattern as a .NET regular expression."},
          "ignore_case":{"type":"boolean","default":false,"description":"Case-insensitive matching."},
          "path":{"type":"string","description":"File or directory to search, relative to the workspace root. Defaults to '.'."},
          "glob":{"type":"string","description":"Only files matching this glob, e.g. '*.py' or 'src/**/*.cs'."},
          "max_results":{"type":"integer","minimum":1,"maximum":200,"default":200,"description":"Maximum number of hits."}}}
        """));

    public Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var pattern = ToolArgs.Text(args, "pattern", required: true, out var err);
        var isRegex = err is null && ToolArgs.Bool(args, "regex", false, out err);
        var ignoreCase = err is null && ToolArgs.Bool(args, "ignore_case", false, out err);
        var raw = err is null ? ToolArgs.Text(args, "path", required: false, out err) ?? "." : ".";
        var glob = err is null ? ToolArgs.Text(args, "glob", required: false, out err) : null;
        var max = err is null ? ToolArgs.PositiveInt(args, "max_results", out err) : null;
        if (err is not null || string.IsNullOrEmpty(pattern))
        {
            return Task.FromResult(ToolOutput.Error(err ?? "`pattern` must not be empty"));
        }
        Func<string, bool> matches;
        if (isRegex)
        {
            try
            {
                var options = RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
                var regex = new Regex(pattern, options, RegexTimeout);
                matches = regex.IsMatch;
            }
            catch (ArgumentException ex)
            {
                return Task.FromResult(ToolOutput.Error("invalid regex: " + ex.Message));
            }
        }
        else
        {
            var cmp = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            matches = line => line.Contains(pattern, cmp);
        }
        var resolved = ctx.Sandbox.Resolve(raw);
        if (!resolved.TryGetValue(out var p))
        {
            return Task.FromResult(ToolOutput.Error(resolved.Error));
        }
        var limit = Math.Min(max ?? MaxResults, MaxResults);
        var files = FileKind.Of(p.Real) switch
        {
            EntryKind.Regular => [p.Real],
            EntryKind.Directory => Walk(ctx.Sandbox, p.Real, ct),
            _ => null,
        };
        if (files is null)
        {
            return Task.FromResult(ToolOutput.Error($"`{p.Relative}` is not a file or directory in the workspace"));
        }
        try
        {
            return Task.FromResult(ToolOutput.Ok(Scan(ctx.Sandbox, files, glob, matches, limit, ct)));
        }
        catch (RegexMatchTimeoutException)
        {
            return Task.FromResult(ToolOutput.Error(
                "regex timed out (over 1 s on one line); simplify the pattern (avoid nested quantifiers)"));
        }
    }

    private static string Scan(PathSandbox sandbox, IEnumerable<string> files, string? glob, Func<string, bool> matches, int limit, CancellationToken ct)
    {
        var hits = new List<string>();
        var perFile = new List<(string File, int Count)>();
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var rel = sandbox.ToRelative(file);
            if (glob is not null && !Glob.IsMatch(glob, rel, PathSandbox.IgnoreCase))
            {
                continue;
            }
            var lines = ReadSearchable(file);
            if (lines is null)
            {
                continue;
            }
            var count = 0;
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd('\r');
                if (!matches(line))
                {
                    continue;
                }
                count++;
                if (hits.Count < limit)
                {
                    hits.Add($"{rel}:{i + 1}: {line.Trim()}");
                }
            }
            if (count > 0)
            {
                perFile.Add((rel, count));
            }
        }
        if (hits.Count == 0)
        {
            return "no results";
        }
        var total = perFile.Sum(f => f.Count);
        if (total <= limit)
        {
            return string.Join('\n', hits);
        }
        var summary = string.Join(", ", perFile.Take(MaxSummaryFiles).Select(f => $"{f.File}: {f.Count}"));
        var rest = perFile.Count > MaxSummaryFiles ? $" (+{perFile.Count - MaxSummaryFiles} files)" : string.Empty;
        return string.Join('\n', hits) + $"\n[limit of {limit} results reached]\n[per file: {summary}{rest}]";
    }

    /// <summary>Lines of a regular, ≤1 MiB, valid UTF-8 file; null when the file is skipped.</summary>
    private static string[]? ReadSearchable(string file)
    {
        if (FileKind.Of(file) != EntryKind.Regular || new FileInfo(file).Length > TextFile.WholeFileCap)
        {
            return null;
        }
        var text = TextFile.DecodeStrict(TextFile.ReadAllBytes(file));
        return text?.TrimStart('﻿').Split('\n');
    }

    /// <summary>Regular files under <paramref name="dir"/>, sorted, skipping every link and the gitignored entries below <paramref name="dir"/> (M1-17).</summary>
    private static List<string> Walk(PathSandbox sandbox, string dir, CancellationToken ct)
    {
        var ignore = new WorkspaceIgnore(sandbox.Root, PathSandbox.IgnoreCase);
        var named = sandbox.ToRelative(dir); // the requested path itself is searched even when ignored (M1-17 F-01)
        var files = new List<string>();
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var current = stack.Pop();
            foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos("*", options))
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 || entry.LinkTarget is not null)
                {
                    continue;
                }
                var isDir = entry is DirectoryInfo;
                if (ignore.IsIgnored(sandbox.ToRelative(entry.FullName), isDir, named))
                {
                    continue;
                }
                if (isDir)
                {
                    stack.Push(entry.FullName);
                }
                else
                {
                    files.Add(entry.FullName);
                }
            }
        }
        files.Sort(StringComparer.Ordinal);
        return files;
    }
}
