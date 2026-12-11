using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Delivery.Plan;

/// <summary>
/// RPL-030 scope check with RPL-031's conservative path tokens: an objective or criterion citing a path no scope glob covers is
/// a warning, never an error. A token is a path only when it ends in <c>/</c> or has a short lowercase extension; URLs, globs,
/// package coordinates, MIME types and tool names never count. M3-22c (owner run 2026-12-11) adds: a rooted token
/// (<c>/api/</c>) is a route, not a repository path; a folder counts as covered when the scope lists something inside it
/// (<c>src/</c> beside <c>src/app.ts</c>); build and package output (<see cref="IgnoredPaths"/>) is never counted; and in a
/// sentence that names <c>.gitignore</c>, the other paths are what it ignores, not files the task changes.
/// </summary>
public static class ScopeCiteCheck
{
    public static IEnumerable<PlanIssue> Run(TaskDocument task, IgnoredPaths ignored)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(ignored);
        var cited = new[] { task.Objective }.Concat(task.Criteria).SelectMany(Cited).Distinct(StringComparer.Ordinal);
        foreach (var path in cited)
        {
            if (!ignored.Contains(path) && !Covered(task.Scope, path))
                yield return new(PlanCodes.ScopeCite, $"{task.Id} cites `{path}`, outside its scope (RPL-030)", task.Id) { Path = path };
        }
    }

    private static bool Covered(IReadOnlyList<string> scope, string path)
    {
        var ignoreCase = OperatingSystem.IsWindows();
        var probe = path.EndsWith('/') ? path + "x" : path;
        if (scope.Any(s => Glob.IsMatch(s, probe, ignoreCase)))
            return true;
        if (!path.EndsWith('/'))
            return false;
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return scope.Any(s => Normalized(s).StartsWith(path, comparison));
    }

    private static string Normalized(string glob)
    {
        var g = glob.Replace('\\', '/');
        while (g.StartsWith("./", StringComparison.Ordinal))
            g = g[2..];
        return g;
    }

    /// <summary>The paths one sentence cites; a sentence naming <c>.gitignore</c> cites none (RPL-031: an exclusion sentence).</summary>
    private static IEnumerable<string> Cited(string text) =>
        text.Contains(".gitignore", StringComparison.OrdinalIgnoreCase) ? [] : PathTokens(text);

    private static IEnumerable<string> PathTokens(string text)
    {
        foreach (var raw in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = raw.Trim('`', '"', '\'', '(', ')', '[', ']', ',', ';', ':', '!', '?').TrimEnd('.').Replace('\\', '/');
            if (t.StartsWith('/'))
                continue; // a route such as /api/ or an absolute path, never a repository-relative file
            while (t.StartsWith("./", StringComparison.Ordinal))
                t = t[2..];
            if (t.Length == 0 || t.Contains("://", StringComparison.Ordinal) || t.IndexOfAny(['*', '?', '@', ':', '<', '>', '{', '=']) >= 0)
                continue;
            if (t.EndsWith('/') ? t.Length > 1 : HasExtension(t) && !IsProductName(t))
                yield return t;
        }
    }

    /// <summary>
    /// M3-25: a bare word that names a tool or library (`Node.js`, `Vue.js`, `socket.io`), not a file. Without a slash, a
    /// well-known library name or a capitalized <c>Name.js</c> is a product; bare files such as <c>Program.cs</c> or
    /// <c>README.md</c> and any path with a folder still count.
    /// </summary>
    private static bool IsProductName(string token) =>
        !token.Contains('/', StringComparison.Ordinal)
        && (ProductNames.Contains(token) || (char.IsAsciiLetterUpper(token[0]) && token.EndsWith(".js", StringComparison.Ordinal)));

    private static readonly HashSet<string> ProductNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "node.js", "vue.js", "next.js", "nuxt.js", "nest.js", "express.js", "react.js", "three.js", "d3.js", "chart.js",
        "ember.js", "backbone.js", "alpine.js", "solid.js", "svelte.js", "deno.js", "bun.js", "socket.io",
    };

    private static bool HasExtension(string token)
    {
        var name = token[(token.LastIndexOf('/') + 1)..];
        var dot = name.LastIndexOf('.');
        if (dot <= 0 || dot == name.Length - 1)
            return false;
        var ext = name[(dot + 1)..];
        return ext.Length <= 5 && ext.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c)) && ext.Any(char.IsAsciiLetterLower);
    }
}
