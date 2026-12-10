using System.Text;
using System.Text.RegularExpressions;

namespace Kodemancer.Core.Tools.Files;

/// <summary>
/// One gitignore rule (gitignore(5) semantics, M1-17 / market audit Q8): <c>!</c> negates, a trailing
/// <c>/</c> matches directories only, a <c>/</c> at the start or middle anchors the pattern to the
/// directory of its file, <c>*</c> and <c>?</c> never cross <c>/</c>, <c>[...]</c> is a class, and
/// <c>**</c> as a whole segment is zero or more directories.
/// </summary>
public sealed class GitIgnoreRule
{
    private readonly Regex _regex;

    private GitIgnoreRule(Regex regex, bool negated, bool directoryOnly)
    {
        _regex = regex;
        Negated = negated;
        DirectoryOnly = directoryOnly;
    }

    public bool Negated { get; }

    public bool DirectoryOnly { get; }

    /// <summary>Parses one line; null for blanks, comments and patterns that cannot be compiled.</summary>
    public static GitIgnoreRule? Parse(string line, bool ignoreCase)
    {
        ArgumentNullException.ThrowIfNull(line);
        var text = TrimTrailingSpaces(line.TrimEnd('\r'));
        if (text.Length == 0 || text[0] == '#')
        {
            return null;
        }
        var negated = false;
        if (text[0] == '!')
        {
            negated = true;
            text = text[1..];
        }
        else if (text.StartsWith("\\!", StringComparison.Ordinal) || text.StartsWith("\\#", StringComparison.Ordinal))
        {
            text = text[1..];
        }
        var directoryOnly = text.EndsWith('/');
        text = text.TrimEnd('/');
        if (text.Length == 0)
        {
            return null;
        }
        var anchored = text.Contains('/', StringComparison.Ordinal);
        text = text.TrimStart('/');
        var body = Translate(text);
        var pattern = "^" + (anchored ? string.Empty : "(?:.*/)?") + body + "$";
        // Rules come from repository content, not from the model: NonBacktracking matches in linear time,
        // so a pathological pattern cannot stall or throw out of a walk (M1-17 F-02). The translation
        // uses only classes, (?:...), .*, ^ and $, all supported by that engine; with linear time and
        // inputs bounded by path length no match timeout is needed.
        var options = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking
            | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
        try
        {
            return new GitIgnoreRule(new Regex(pattern, options, Regex.InfiniteMatchTimeout), negated, directoryOnly);
        }
        catch (ArgumentException)
        {
            return null; // git ignores a pattern it cannot read; so do we
        }
        catch (NotSupportedException)
        {
            return null; // a construct the linear engine cannot run: skip the rule rather than risk backtracking
        }
    }

    /// <summary>Whether the rule matches <paramref name="relativePath"/> (relative to the rule's directory, '/'-joined).</summary>
    public bool IsMatch(string relativePath, bool isDirectory) =>
        (!DirectoryOnly || isDirectory) && _regex.IsMatch(relativePath);

    private static string TrimTrailingSpaces(string s)
    {
        var end = s.Length;
        while (end > 0 && s[end - 1] == ' ' && !(end > 1 && s[end - 2] == '\\'))
        {
            end--;
        }
        return s[..end];
    }

    private static string Translate(string p)
    {
        var sb = new StringBuilder();
        var i = 0;
        while (i < p.Length)
        {
            var c = p[i];
            if (c == '*' && i + 1 < p.Length && p[i + 1] == '*'
                && (i == 0 || p[i - 1] == '/') && (i + 2 == p.Length || p[i + 2] == '/'))
            {
                if (i + 2 == p.Length)
                {
                    sb.Append(".*"); // trailing "/**": everything inside
                    i += 2;
                }
                else
                {
                    sb.Append("(?:.*/)?"); // "**/": zero or more directories
                    i += 3;
                }
                continue;
            }
            switch (c)
            {
                case '*':
                    sb.Append("[^/]*");
                    break;
                case '?':
                    sb.Append("[^/]");
                    break;
                case '\\' when i + 1 < p.Length:
                    sb.Append(Regex.Escape(p[++i].ToString()));
                    break;
                case '[':
                    var close = p.IndexOf(']', Math.Min(i + 2, p.Length));
                    if (close < 0)
                    {
                        sb.Append("\\[");
                        break;
                    }
                    var inner = p[(i + 1)..close];
                    var negate = inner.StartsWith('!') || inner.StartsWith('^');
                    if (negate)
                    {
                        inner = inner[1..];
                    }
                    sb.Append('[').Append(negate ? "^/" : string.Empty).Append(inner.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("[", "\\[", StringComparison.Ordinal)).Append(']');
                    i = close;
                    break;
                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    break;
            }
            i++;
        }
        return sb.ToString();
    }
}

/// <summary>
/// The ignore rules of one workspace (M1-17, market audit Q8; replaces the fixed skip list of LTP-034's era):
/// <c>.git/info/exclude</c>, then the root <c>.gitignore</c>, then each nested <c>.gitignore</c> on the way
/// down; the last matching rule wins, so deeper files override their parents. A path inside an ignored
/// directory is ignored (git cannot re-include it either). <c>.git</c> and Kodemancer's spill folder are
/// always skipped. Files are read lazily and cached for the life of the instance (one tool call).
/// An ignore file is read only through real directories: never through a link, and never a link itself,
/// so content outside the workspace cannot decide what is hidden (M1-17 F-03).
/// </summary>
public sealed class WorkspaceIgnore
{
    private readonly string _root;
    private readonly bool _ignoreCase;
    private readonly Dictionary<string, IReadOnlyList<GitIgnoreRule>> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _realDirs = new(StringComparer.Ordinal);
    private readonly IReadOnlyList<GitIgnoreRule> _exclude;

    public WorkspaceIgnore(string root, bool ignoreCase)
    {
        ArgumentNullException.ThrowIfNull(root);
        _root = root;
        _ignoreCase = ignoreCase;
        _exclude = IsRealDirectory(".git") && IsRealDirectory(".git/info")
            ? Load(Path.Combine(root, ".git", "info", "exclude"))
            : [];
    }

    /// <summary>Names skipped at any depth whatever the rules say.</summary>
    public static bool IsAlwaysSkipped(string name) =>
        string.Equals(name, ".git", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, OutputCap.SpillDirectoryName, StringComparison.OrdinalIgnoreCase); // LTP-034

    /// <summary>
    /// Whether <paramref name="relativePath"/> ('/'-joined, relative to the root) is ignored. With
    /// <paramref name="under"/> (the path the caller named, relative to the root), that path and its
    /// ancestors are judged as not ignored, like ripgrep: a named path is searched and listed, and the
    /// rules filter only entries found below it. .git and the spill folder stay skipped at any depth.
    /// </summary>
    public bool IsIgnored(string relativePath, bool isDirectory, string? under = null)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        var parts = Segments(relativePath);
        var named = under is null ? 0 : Segments(under).Length;
        for (var n = 1; n <= parts.Length; n++)
        {
            var last = n == parts.Length;
            if (IsAlwaysSkipped(parts[n - 1]) || (n > named && Matches(parts, n, last ? isDirectory : true)))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Whether the first <paramref name="count"/> segments, judged alone (parents not checked), are ignored.</summary>
    private bool Matches(string[] parts, int count, bool isDirectory)
    {
        bool? ignored = null;
        var full = string.Join('/', parts, 0, count);
        Apply(_exclude, full, isDirectory, ref ignored);
        for (var d = 0; d < count; d++)
        {
            var dir = string.Join('/', parts, 0, d);
            var rel = string.Join('/', parts, d, count - d);
            Apply(RulesOf(dir), rel, isDirectory, ref ignored);
        }
        return ignored == true;
    }

    private static void Apply(IReadOnlyList<GitIgnoreRule> rules, string rel, bool isDirectory, ref bool? ignored)
    {
        foreach (var rule in rules)
        {
            if (rule.IsMatch(rel, isDirectory))
            {
                ignored = !rule.Negated;
            }
        }
    }

    private static string[] Segments(string relativePath) =>
        relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(s => s != ".")
            .ToArray();

    private string Full(string dir) =>
        dir.Length == 0 ? _root : Path.Combine(_root, dir.Replace('/', Path.DirectorySeparatorChar));

    private IReadOnlyList<GitIgnoreRule> RulesOf(string dir)
    {
        if (!_cache.TryGetValue(dir, out var rules))
        {
            rules = IsRealDirectory(dir) ? Load(Path.Combine(Full(dir), ".gitignore")) : [];
            _cache[dir] = rules;
        }
        return rules;
    }

    /// <summary>Whether every segment of <paramref name="dir"/> (from the root) is a directory, not a link (M1-17 F-03).</summary>
    private bool IsRealDirectory(string dir)
    {
        if (dir.Length == 0)
        {
            return true;
        }
        if (!_realDirs.TryGetValue(dir, out var real))
        {
            var cut = dir.LastIndexOf('/');
            real = IsRealDirectory(cut < 0 ? string.Empty : dir[..cut]) && FileKind.Of(Full(dir)) == EntryKind.Directory;
            _realDirs[dir] = real;
        }
        return real;
    }

    private List<GitIgnoreRule> Load(string file)
    {
        if (FileKind.Of(file) != EntryKind.Regular || new FileInfo(file).Length > TextFile.WholeFileCap)
        {
            return [];
        }
        var text = TextFile.DecodeStrict(TextFile.ReadAllBytes(file));
        if (text is null)
        {
            return [];
        }
        return text.TrimStart('﻿').Split('\n')
            .Select(l => GitIgnoreRule.Parse(l, _ignoreCase))
            .OfType<GitIgnoreRule>()
            .ToList();
    }
}
