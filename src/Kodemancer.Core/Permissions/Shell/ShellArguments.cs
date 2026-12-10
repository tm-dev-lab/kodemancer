using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Permissions.Shell;

/// <summary>Argument views of a part for the composite gate's hard checks and path checks (M1-18b review F-02..F-04).</summary>
public static class ShellArguments
{
    /// <summary>
    /// The token lists a part's hard checks run over: the canonical and written forms and, for <c>Start-Process</c>,
    /// the command it starts (<see cref="StartedCommand"/>), so <c>Start-Process -FilePath git -ArgumentList 'push --force'</c>
    /// is matched as <c>git push --force</c> (LTP-068, LTP-058).
    /// </summary>
    public static IEnumerable<IReadOnlyList<string>> HardForms(IReadOnlyList<string> canonical, IReadOnlyList<string> written)
    {
        yield return canonical;
        yield return written;
        if (BoundStartedCommand(canonical) is { } bound)
        {
            yield return bound;
        }
        if (StartedCommand(canonical) is { } started)
        {
            yield return started;
        }
    }

    /// <summary>Start-Process parameters (name, takes a value, aliases); the started command is FilePath then ArgumentList.</summary>
    private static readonly (string Name, bool Value, string[] Aliases)[] StartProcessParameters =
    [
        ("FilePath", true, ["Path", "PSPath"]), ("ArgumentList", true, ["Args"]), ("Credential", true, ["RunAs"]),
        ("WorkingDirectory", true, []), ("RedirectStandardError", true, ["RSE"]), ("RedirectStandardInput", true, ["RSI"]),
        ("RedirectStandardOutput", true, ["RSO"]), ("Verb", true, []), ("WindowStyle", true, []), ("Environment", true, []),
        ("LoadUserProfile", false, ["Lup"]), ("NoNewWindow", false, ["nnw"]), ("PassThru", false, []), ("Wait", false, []),
        ("UseNewEnvironment", false, []),
        ("ErrorAction", true, ["ea"]), ("WarningAction", true, ["wa"]), ("InformationAction", true, ["infa"]), ("ProgressAction", true, ["proga"]),
        ("ErrorVariable", true, ["ev"]), ("WarningVariable", true, ["wv"]), ("InformationVariable", true, ["iv"]), ("OutVariable", true, ["ov"]),
        ("OutBuffer", true, ["ob"]), ("PipelineVariable", true, ["pv"]), ("Verbose", false, ["vb"]), ("Debug", false, ["db"]),
        ("WhatIf", false, ["wi"]), ("Confirm", false, ["cf"]),
    ];

    /// <summary>
    /// Review F-03: <c>Start-Process</c> bound by parameter name, in any order (<c>-ArgumentList 'push --force' -FilePath git</c>):
    /// <c>Start-Process FilePath ..words(ArgumentList)</c>. Null when it is not Start-Process or does not bind; the
    /// order-based <see cref="StartedCommand"/> form is always checked too.
    /// </summary>
    public static IReadOnlyList<string>? BoundStartedCommand(IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        if (tokens.Count < 2 || CommandShape.PlainName(tokens[0]) != "start-process")
        {
            return null;
        }
        string? file = null;
        string? args = null;
        var positional = new List<string>();
        for (var i = 1; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (!IsParameterName(t))
            {
                positional.Add(t);
                continue;
            }
            var colon = t.IndexOf(':', StringComparison.Ordinal);
            var name = colon < 0 ? t[1..] : t[1..colon];
            var matches = StartProcessParameters
                .Where(p => p.Aliases.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase)) || p.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var exact = matches.Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || p.Aliases.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase))).ToList();
            var spec = exact.Count == 1 ? exact[0] : matches.Count == 1 ? matches[0] : default;
            if (spec.Name is null)
            {
                return null;
            }
            if (!spec.Value)
            {
                continue;
            }
            string value;
            if (colon >= 0)
            {
                value = t[(colon + 1)..];
            }
            else if (i + 1 < tokens.Count)
            {
                value = tokens[++i];
            }
            else
            {
                return null;
            }
            if (spec.Name == "FilePath")
            {
                file = value;
            }
            else if (spec.Name == "ArgumentList")
            {
                args = value;
            }
        }
        foreach (var value in positional)
        {
            if (file is null)
            {
                file = value;
            }
            else if (args is null)
            {
                args = value;
            }
            else
            {
                return null;
            }
        }
        return file is null ? null : [tokens[0], file, .. args is null ? [] : Words(args)];
    }

    /// <summary>
    /// For a <c>Start-Process</c> token list: <c>Start-Process</c> followed by its values with parameter names dropped
    /// (attached values kept) and each value split into words as the started program would see it. Null otherwise.
    /// The wrapper expansion of <see cref="CommandShape.Expand"/> then walks every suffix.
    /// </summary>
    public static IReadOnlyList<string>? StartedCommand(IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        if (tokens.Count < 2 || CommandShape.PlainName(tokens[0]) != "start-process")
        {
            return null;
        }
        var result = new List<string> { tokens[0] };
        foreach (var t in tokens.Skip(1))
        {
            var value = t;
            if (IsParameterName(t))
            {
                var colon = t.IndexOf(':', StringComparison.Ordinal);
                if (colon < 0)
                {
                    continue;
                }
                value = t[(colon + 1)..];
            }
            result.AddRange(Words(value));
        }
        return result;
    }

    /// <summary>
    /// Constant values (positional values and attached parameter values) that look like a path: a separator, a leading
    /// <c>.</c> or <c>~</c>, a drive or provider prefix, or a file extension (<c>a.zip</c>).
    /// </summary>
    public static IEnumerable<string> PathLike(ShellPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        foreach (var a in part.Arguments)
        {
            var value = a.IsParameter ? a.Attached : a.Value;
            if (value is { Length: > 0 } && LooksLikePath(value))
            {
                yield return value;
            }
        }
    }

    public static bool LooksLikePath(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            // A web address is not a file path; network cmdlets are never-auto on their own (LTP-070).
            return false;
        }
        if (value.IndexOfAny(['/', '\\']) >= 0 || value[0] is '.' or '~' || value.Contains(':', StringComparison.Ordinal))
        {
            return true;
        }
        var dot = value.LastIndexOf('.');
        var ext = dot > 0 ? value[(dot + 1)..] : string.Empty;
        return ext.Length is > 0 and <= 10 && ext.All(char.IsAsciiLetterOrDigit) && ext.Any(char.IsAsciiLetter);
    }

    /// <summary>
    /// Review F-02: <c>New-Item -Name</c> is created under each <c>-Path</c> (or the working directory), so the write
    /// targets are the joined paths; a rooted name is also checked as written (fail-closed).
    /// </summary>
    public static List<BoundValue> ChildTargets(List<BoundValue> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var names = paths.Where(p => p.Parameter.Path == PathUse.Child).ToList();
        if (names.Count == 0)
        {
            return paths;
        }
        var parents = paths.Where(p => p.Parameter.Path == PathUse.Write).ToList();
        if (parents.Count == 0)
        {
            parents.Add(new BoundValue(new CmdletParameter("Path", Path: PathUse.Write), "."));
        }
        var targets = paths.Where(p => p.Parameter.Path is not (PathUse.Write or PathUse.Child)).ToList();
        foreach (var name in names)
        {
            var rooted = Path.IsPathRooted(name.Value) || name.Value.StartsWith('\\') || name.Value.Contains(':', StringComparison.Ordinal)
                || ShellPaths.Unplaceable(name.Value) is not null;
            if (rooted)
            {
                targets.Add(new BoundValue(new CmdletParameter("Name", Path: PathUse.Write, Literal: true), name.Value));
            }
            foreach (var parent in parents)
            {
                var joined = parent.Value.TrimEnd('/', '\\') + "/" + name.Value.TrimStart('/', '\\');
                targets.Add(new BoundValue(parent.Parameter with { Path = PathUse.Write }, joined));
            }
        }
        return targets;
    }

    /// <summary><c>-Name</c> or <c>-Name:value</c> with a letter-only name (a quoted <c>'-enc x'</c> value is not one).</summary>
    private static bool IsParameterName(string token)
    {
        if (token.Length < 2 || token[0] != '-')
        {
            return false;
        }
        var colon = token.IndexOf(':', StringComparison.Ordinal);
        var name = colon < 0 ? token[1..] : token[1..colon];
        return name.Length > 0 && name.All(char.IsAsciiLetter);
    }

    private static IEnumerable<string> Words(string value)
    {
        var tokens = CommandTokenizer.Tokenize(value);
        return tokens.TryGetValue(out var list) ? list : value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }
}
