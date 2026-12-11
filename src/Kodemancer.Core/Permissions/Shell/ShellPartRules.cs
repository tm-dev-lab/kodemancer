using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Permissions.Shell;

/// <summary>Where and how a shell line is checked.</summary>
internal sealed record ShellScope(CommandPolicy Policy, AgentRole Role, string Root, string WorkingDirectory, bool Windows)
{
    public string AbsoluteWorkingDirectory => Path.GetFullPath(Path.Combine(Root, WorkingDirectory));
}

/// <summary>
/// Cmdlet and redirect rules of the composite gate (M1-18b). Cmdlets fall in the classes of <see cref="CmdletTable"/>;
/// path arguments go through <see cref="ShellPaths"/> (read sandbox for reads, write sandbox and protected paths for
/// writes); file redirects are writes. Hard denials (control characters, privilege, denylist) come first.
/// </summary>
internal static class ShellPartRules
{
    /// <summary>Writers that take their content, not their paths, from the pipeline.</summary>
    private static readonly HashSet<string> PipeContentWriters = new(StringComparer.OrdinalIgnoreCase)
    {
        "Out-File", "Tee-Object", "Set-Content", "Add-Content", "Export-Csv", "Export-Clixml", "Export-FormatData",
    };

    public static ShellFinding Cmdlet(ShellPart part, ShellScope scope)
    {
        var subject = part.CanonicalText;
        if (Hard(part, scope) is { } hard)
        {
            return hard;
        }
        var cls = CmdletTable.ClassOf(part.CanonicalName);
        // M3-22a: a comma list is read only by a read-only cmdlet (never as a path, below); anywhere else it stays computed.
        if (cls != CmdletClass.ReadOnly && part.Arguments.Any(a => a.IsList))
        {
            return ShellFinding.HumanOnly(subject, "a comma list is a computed value");
        }
        if (scope.Role == AgentRole.Architect && cls != CmdletClass.ReadOnly)
        {
            return ShellFinding.Deny(subject,
                $"`{part.CanonicalName}` is not permitted for the Architect; it may run only read-only commands (LTP-055)");
        }
        return cls switch
        {
            CmdletClass.Location => ShellFinding.HumanOnly(subject,
                $"`{part.CanonicalName}` changes the location, so later relative paths cannot be checked; pass the folder in the `cwd` argument instead"),
            CmdletClass.NeverAuto => PathLikeWrites(part, scope) ?? ShellFinding.Ask(subject,
                $"`{part.CanonicalName}` runs code, starts processes or reaches the network; it is never auto-allowed (LTP-070)")
                with { NotAlways = AlwaysDeniedReason.Arbitrary },
            CmdletClass.ReadOnly => ReadOnly(part, scope),
            CmdletClass.Writer => Writer(part, scope),
            _ => Other(part, scope),
        };
    }

    /// <summary>File redirects are writes: <c>$null</c>/<c>NUL</c> and merges are fine; the Architect may not write.</summary>
    public static IEnumerable<ShellFinding> Redirects(ShellPart part, ShellScope scope)
    {
        foreach (var r in part.Redirects)
        {
            if (r.Kind != ShellRedirectKind.File || r.Path is null || r.Path.Equals("NUL", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var subject = r.Extent.Text;
            if (scope.Role == AgentRole.Architect)
            {
                yield return ShellFinding.Deny(subject, "file redirects are not permitted for the Architect (LTP-055)");
                continue;
            }
            if (Place(ShellPaths.Write(r.Path, literal: false, scope.Root, scope.WorkingDirectory), subject) is { } finding)
            {
                yield return finding;
            }
        }
    }

    /// <summary>"Always" can only save a part whose every token reads the same once joined (LTP-072): plain, no spaces.</summary>
    public static bool IsAlwaysCandidate(IReadOnlyList<string> tokens) =>
        tokens.All(t => t.Length > 0 && t.All(c => char.IsAsciiLetterOrDigit(c) || "_./:=@%+,~-".Contains(c, StringComparison.Ordinal)));

    /// <summary>LTP-069 control characters, LTP-058 privilege and LTP-068 denied patterns on the canonical and written forms.</summary>
    private static ShellFinding? Hard(ShellPart part, ShellScope scope)
    {
        var subject = part.CanonicalText;
        if (part.CanonicalTokens.Any(t => t.Any(char.IsControl)))
        {
            return ShellFinding.Deny(subject, "the command contains a control character (newline, tab or similar) (LTP-069)");
        }
        // Review F-03: the same wrapper expansion as a native command (`Start-Process gsudo pwsh`, `saps curl x`).
        return HardTokens(ShellArguments.HardForms(part.CanonicalTokens, part.Tokens), scope.Policy, subject);
    }

    /// <summary>Privilege (guidance), encoded commands and denied patterns over every form; the first hit wins.</summary>
    public static ShellFinding? HardTokens(IEnumerable<IReadOnlyList<string>> forms, CommandPolicy policy, string subject)
    {
        foreach (var form in forms)
        {
            if (CommandEvaluator.HardCheck(form, policy) is { } hit)
            {
                return new ShellFinding(FindingKind.Deny, subject, hit.Reason ?? "the command is not permitted") { IsDenial = hit.IsDenial };
            }
        }
        return null;
    }

    /// <summary>
    /// Review F-04 (fail-closed): a cmdlet outside the writer table may still write its path-like arguments, so each is
    /// checked as a write: <c>.git</c> is refused, protected or unplaceable paths ask once. Null when all are inside.
    /// </summary>
    private static ShellFinding? PathLikeWrites(ShellPart part, ShellScope scope)
    {
        var reasons = new List<string>();
        foreach (var value in ShellArguments.PathLike(part))
        {
            var check = ShellPaths.Write(value, literal: false, scope.Root, scope.WorkingDirectory);
            if (check.Placement == Placement.Git)
            {
                return ShellFinding.Refuse(part.CanonicalText, check.Reason!);
            }
            if (check.Placement != Placement.Inside)
            {
                reasons.Add(check.Reason!);
            }
        }
        return reasons.Count > 0 ? ShellFinding.HumanOnly(part.CanonicalText, string.Join("; ", reasons)) : null;
    }

    private static ShellFinding ReadOnly(ShellPart part, ShellScope scope)
    {
        var subject = part.CanonicalText;
        var spec = CmdletTable.Find(part.CanonicalName)!;
        var binding = CmdletBinder.Bind(spec, part.Arguments);
        if (binding.Error is { } error)
        {
            return ShellFinding.HumanOnly(subject, error);
        }
        if (part.HasUnknown)
        {
            return ShellFinding.HumanOnly(subject, "some of its arguments are computed at run time");
        }
        if (binding.Values.Any(v => v.FromList && v.Parameter.Path != PathUse.None))
        {
            return ShellFinding.HumanOnly(subject, "a comma list of paths cannot be checked path by path");
        }
        if (part.Position > 0 && spec.TakesPaths && !spec.Name.Equals("Select-String", StringComparison.OrdinalIgnoreCase))
        {
            return ShellFinding.Ask(subject, $"`{spec.Name}` after a pipe may take paths from its input, which cannot be checked before it runs");
        }
        foreach (var path in binding.Paths)
        {
            var check = ShellPaths.Read(path.Value, path.Parameter.Literal, scope.Root, scope.WorkingDirectory);
            if (check.Placement != Placement.Inside)
            {
                return ShellFinding.HumanOnly(subject, check.Reason ?? "the path cannot be placed in the workspace");
            }
        }
        return scope.Policy.Mode == PermissionMode.Ask ? ShellFinding.Ask(subject, "the Ask mode asks for every command") : ShellFinding.Allow(subject);
    }

    private static ShellFinding Writer(ShellPart part, ShellScope scope)
    {
        var subject = part.CanonicalText;
        var spec = CmdletTable.Find(part.CanonicalName)!;
        var binding = CmdletBinder.Bind(spec, part.Arguments);
        var reasons = new List<string>();
        // Fail-closed: when binding fails, every value may be a path (`rm -rf .git` must still be refused).
        var paths = binding.Error is null
            ? ShellArguments.ChildTargets(binding.Paths.ToList())
            : part.Arguments.Select(a => a.Attached ?? (a.IsParameter ? null : a.Value)).OfType<string>()
                .Select(v => new BoundValue(new CmdletParameter("Path", Path: PathUse.Write), v)).ToList();
        foreach (var path in paths)
        {
            var check = path.Parameter.Path switch
            {
                PathUse.Read => ShellPaths.Read(path.Value, path.Parameter.Literal, scope.Root, scope.WorkingDirectory),
                PathUse.NewName => NewName(path.Value, binding, scope),
                _ => ShellPaths.Write(path.Value, path.Parameter.Literal, scope.Root, scope.WorkingDirectory),
            };
            if (check.Placement == Placement.Git)
            {
                return ShellFinding.Refuse(subject, check.Reason!);
            }
            if (check.Placement != Placement.Inside)
            {
                reasons.Add(check.Reason!);
            }
        }
        if (binding.Error is { } error)
        {
            reasons.Add(error);
        }
        if (part.HasUnknown)
        {
            reasons.Add("some of its arguments are computed at run time");
        }
        // A content writer still binds its path from the pipeline's objects when no path is written (`Get-Item .git/x | Set-Content -Value y`).
        if (part.Position > 0 && (!PipeContentWriters.Contains(spec.Name) || binding.Error is not null || !binding.Paths.Any()))
        {
            reasons.Add($"`{spec.Name}` after a pipe may take paths from its input, which cannot be checked before it runs");
        }
        if (binding.ValueOf("ItemType") is { } type && !IsPlainItemType(type))
        {
            reasons.Add($"item type `{type}` creates a link or a special item");
        }
        return reasons.Count > 0
            ? ShellFinding.HumanOnly(subject, string.Join("; ", reasons))
            : ShellFinding.Ask(subject, $"`{spec.Name}` changes files; file-changing commands ask");
    }

    private static ShellFinding Other(ShellPart part, ShellScope scope)
    {
        var subject = part.CanonicalText;
        // A `.git` write is refused whatever else asks (an out-of-root or computed argument must not mask it).
        var pathFinding = PathLikeWrites(part, scope);
        if (pathFinding is { Kind: FindingKind.Deny })
        {
            return pathFinding;
        }
        var values = part.Arguments.Select(a => a.Value).ToList();
        var check = ArgumentRules.Inspect(values, scope.Root, scope.AbsoluteWorkingDirectory, scope.Windows);
        if ((check.Error ?? check.OutsideRoot) is { } problem)
        {
            return ShellFinding.HumanOnly(subject, problem);
        }
        if (part.HasUnknown)
        {
            return ShellFinding.HumanOnly(subject, "some of its arguments are computed at run time");
        }
        if (pathFinding is not null)
        {
            return pathFinding;
        }
        if (scope.Policy.Mode != PermissionMode.Ask && CommandEvaluator.IsAllowlisted(part.CanonicalTokens, scope.Policy.Allowed, scope.Windows))
        {
            return ShellFinding.Allow(subject);
        }
        // Review F-04: a cmdlet that is given a path may write it; "always" is never offered for it.
        var hasPath = ShellArguments.PathLike(part).Any();
        return ShellFinding.Ask(subject, $"`{part.CanonicalName}` is not on the allowlist") with
        {
            AlwaysCandidate = !hasPath && IsAlwaysCandidate(part.CanonicalTokens),
            NotAlways = hasPath ? AlwaysDeniedReason.Generic : AlwaysDeniedReason.Operators,
        };
    }

    /// <summary><c>Rename-Item -NewName</c>: a bare name next to the renamed item.</summary>
    private static PathCheck NewName(string name, CmdletBinding binding, ShellScope scope)
    {
        if (name.IndexOfAny(['/', '\\']) >= 0)
        {
            return new(Placement.Unplaced, $"new name `{name}` must be a name, not a path");
        }
        var source = binding.ValueOf("Path") ?? binding.ValueOf("LiteralPath") ?? ".";
        var cut = source.LastIndexOfAny(['/', '\\']);
        var target = cut < 0 ? name : source[..(cut + 1)] + name;
        return ShellPaths.Write(target, literal: true, scope.Root, scope.WorkingDirectory);
    }

    private static bool IsPlainItemType(string type) =>
        type.Length > 0 && ("File".StartsWith(type, StringComparison.OrdinalIgnoreCase) || "Directory".StartsWith(type, StringComparison.OrdinalIgnoreCase));

    private static ShellFinding? Place(PathCheck check, string subject) => check.Placement switch
    {
        Placement.Inside => null,
        Placement.Git => ShellFinding.Refuse(subject, check.Reason!),
        _ => ShellFinding.HumanOnly(subject, check.Reason!),
    };
}
