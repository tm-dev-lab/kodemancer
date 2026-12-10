using System.Text;

namespace Kodemancer.Core.Permissions;

/// <summary>
/// LTP-066: a pure evaluator (no I/O, no execution) and defense in depth only. The real boundaries
/// are the worktree, the role matrix, the path sandbox, the Job Object limits and human approval.
/// When in doubt it never returns Allow. Input is the token list of LTP-053 (no shell grammar), so
/// "subcommands" are the command plus what it may run behind wrappers and inline shell code.
/// </summary>
public static class CommandEvaluator
{
    /// <summary>LTP-067 step 1.</summary>
    public const int MaxCommandBytes = 4096;

    /// <summary>
    /// LTP-067 order: size, emptiness, structural checks (LTP-069), privilege (LTP-058), program
    /// role rules (LTP-055), denied patterns in every form (LTP-068), whitelist misses as a human-only
    /// ask (LTP-056/LTP-057, market audit Q7), then Allow only when
    /// every subcommand is allowlisted and none is a wrapper (LTP-070); otherwise NeedsApproval.
    /// </summary>
    /// <param name="tokens">Tokens from <c>CommandTokenizer</c>.</param>
    /// <param name="policy">Project policy; built-in denies are always added.</param>
    /// <param name="role">The calling role (LTP-039, LTP-055).</param>
    /// <param name="windows">Program names compare case-insensitively without PATHEXT (LTP-071 Windows note).</param>
    /// <param name="isShellWrapper">The prepared command runs through cmd.exe or PowerShell (LTP-053, LTP-070).</param>
    public static Evaluation Evaluate(
        IReadOnlyList<string> tokens, CommandPolicy policy, AgentRole role, bool windows, bool isShellWrapper = false)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(policy);
        var text = string.Join(' ', tokens);
        if (Encoding.UTF8.GetByteCount(text) > MaxCommandBytes)
        {
            return Evaluation.Denied($"the command is longer than {MaxCommandBytes} bytes (LTP-067)");
        }
        if (tokens.Count == 0 || GlobPattern.NormalizeWhitespace(text).Length == 0)
        {
            return Evaluation.Denied("the command is empty (LTP-067)");
        }
        if (Structural(tokens) is { } structural)
        {
            return Evaluation.Denied(structural);
        }
        var expanded = CommandShape.Expand(tokens, out var opaque, out var overCap);
        if (overCap)
        {
            return TooComplex;
        }
        if (ProgramRules.CheckPrivilege(expanded) is { } privilege)
        {
            return Evaluation.Guidance(privilege);
        }
        string? ask = null;
        foreach (var cmd in expanded)
        {
            if (EncodedCommand(cmd))
            {
                return Evaluation.Denied("encoded PowerShell commands cannot be inspected and are not permitted (LTP-069)");
            }
            if (ProgramRules.Check(cmd, role) is { } programError)
            {
                return Evaluation.Denied(programError);
            }
            if (MatchDenied(cmd, policy.Denied) is { } pattern)
            {
                return Evaluation.Denied($"the command matches the denied pattern `{pattern}` (LTP-068)");
            }
            // Market audit Q7: a whitelist miss asks, but every later subcommand is still checked for denials.
            // M2-22: so does a git alias that runs shell code; never Allow, whatever the allowlist says.
            ask ??= CommandShape.GitShellAlias(cmd) ?? ProgramRules.CheckWhitelist(cmd, role);
        }
        if (ask is not null)
        {
            return Evaluation.HumanOnly(ask);
        }
        if (opaque || isShellWrapper || expanded.Count != 1 || CommandLists.IsWrapperCommand(tokens))
        {
            return Evaluation.Approval;
        }
        // LTP-054: a program given by path is Allow only inside a trusted system directory; agent-built
        // binaries (`/ws/bin/Debug/git`) always ask. The gate also refuses Allow for any program in the root.
        if (TrustedLocations.IsPathQualified(tokens[0]) && !TrustedLocations.IsTrustedProgram(tokens[0]))
        {
            return Evaluation.Approval;
        }
        return IsAllowlisted(tokens, policy.Allowed, windows) ? Evaluation.Allowed : Evaluation.Approval;
    }

    /// <summary>
    /// The hard steps of <see cref="Evaluate"/> alone, over every wrapper expansion (M1-18b review F-03): the expansion
    /// caps (M2-22, <see cref="TooComplex"/>), privilege (LTP-058, guidance), encoded PowerShell (LTP-069) and denied
    /// patterns (LTP-068). Null when none applies.
    /// </summary>
    public static Evaluation? HardCheck(IReadOnlyList<string> tokens, CommandPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(policy);
        if (tokens.Count == 0)
        {
            return null;
        }
        var expanded = CommandShape.Expand(tokens, out _, out var overCap);
        if (overCap)
        {
            return TooComplex;
        }
        if (ProgramRules.CheckPrivilege(expanded) is { } privilege)
        {
            return Evaluation.Guidance(privilege);
        }
        foreach (var cmd in expanded)
        {
            if (EncodedCommand(cmd))
            {
                return Evaluation.Denied("encoded PowerShell commands cannot be inspected and are not permitted (LTP-069)");
            }
            if (MatchDenied(cmd, policy.Denied) is { } pattern)
            {
                return Evaluation.Denied($"the command matches the denied pattern `{pattern}` (LTP-068)");
            }
        }
        return null;
    }

    /// <summary>M2-22: over the expansion caps the command cannot be checked, so it is denied, never approved (fail closed).</summary>
    public static Evaluation TooComplex { get; } = Evaluation.Denied(CommandShape.TooComplexReason) with { Code = CommandShape.TooComplexCode };

    /// <summary>LTP-071: every token is plain and the whole command matches an allowed glob (program token raw, see <see cref="CommandShape.ProgramForAllow"/>).</summary>
    public static bool IsAllowlisted(IReadOnlyList<string> tokens, IReadOnlyList<string> allowed, bool windows)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(allowed);
        if (tokens.Count == 0 || !tokens.All(IsPlainToken))
        {
            // Fail-closed (LTP-071 F08): a token with spaces, quotes or shell characters never matches.
            return false;
        }
        var subject = AllowForm(tokens, windows);
        return allowed.Any(p => GlobPattern.IsMatch(AllowForm(p.Split(' '), windows), subject));
    }

    /// <summary>A token that may take part in an allow match: non-empty, LTP-069 safe set, plus <c>*</c> and <c>\</c> in arguments.</summary>
    public static bool IsPlainToken(string token) =>
        token.Length > 0 && token.All(c => char.IsAsciiLetterOrDigit(c) || "_./:=@%+,~-*\\".Contains(c, StringComparison.Ordinal));

    /// <summary>LTP-068: the denied pattern hit by this subcommand in any of its forms, or null.</summary>
    public static string? MatchDenied(IReadOnlyList<string> cmd, IEnumerable<string> projectDenied)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentNullException.ThrowIfNull(projectDenied);
        var args = cmd.Skip(1).ToList();
        var forms = new[]
        {
            GlobPattern.NormalizeWhitespace(string.Join(' ', cmd)),
            GlobPattern.NormalizeWhitespace(string.Join(' ', args.Prepend(CommandShape.PlainName(cmd[0])))),
            GlobPattern.NormalizeWhitespace(string.Join(' ', args.Prepend(CommandShape.ProgramKey(cmd[0])))),
        };
        var codeRunner = CommandLists.IsWrapperCommand(cmd);
        foreach (var pattern in projectDenied.Concat(CommandLists.BuiltInDenied))
        {
            var words = pattern.Split(' ');
            var folded = string.Join(' ', words.Skip(1).Prepend(CommandShape.ProgramKey(words[0])));
            foreach (var form in forms)
            {
                if (GlobPattern.IsMatch(pattern, form, ignoreCase: true) || GlobPattern.IsMatch(folded, form, ignoreCase: true))
                {
                    return pattern;
                }
            }
            // Embedded code (`awk 'system("rm -rf x")'`): literal pieces in order inside a code argument (one with spaces) of a code runner.
            if (codeRunner && cmd.Skip(1).Any(t => t.Any(char.IsWhiteSpace) && GlobPattern.PiecesAppearInOrder(pattern, t)))
            {
                return pattern;
            }
        }
        return null;
    }

    /// <summary>
    /// LTP-069 adapted to direct spawn: control characters (newline, CR, tab, NUL...) and a token
    /// starting with <c>~</c> are refused. Other shell characters are literal here (no shell), so
    /// they only block Allow (<see cref="IsPlainToken"/>).
    /// </summary>
    private static string? Structural(IReadOnlyList<string> tokens)
    {
        foreach (var t in tokens)
        {
            if (t.Any(char.IsControl))
            {
                return "the command contains a control character (newline, tab or similar) (LTP-069)";
            }
            if (t.StartsWith('~'))
            {
                return $"`{t}` refers to a home directory (LTP-069)";
            }
        }
        return null;
    }

    private static bool EncodedCommand(IReadOnlyList<string> cmd)
    {
        var name = CommandShape.PlainName(cmd[0]);
        if (name is not ("powershell" or "pwsh"))
        {
            return false;
        }
        foreach (var raw in cmd.Skip(1))
        {
            var t = raw.ToLowerInvariant();
            if (t.Length < 2 || t[0] is not ('-' or '/'))
            {
                continue;
            }
            // M1-18b: `-enc:AAAA` is the same flag with its value attached; fail closed on the name before the colon.
            var colon = t.IndexOf(':', StringComparison.Ordinal);
            var flag = "-" + (colon > 0 ? t[1..colon] : t[1..]);
            if (flag is "-e" or "-ec" || (flag.Length >= 3 && "-encodedcommand".StartsWith(flag, StringComparison.Ordinal)))
            {
                return true;
            }
        }
        return false;
    }

    private static string AllowForm(IReadOnlyList<string> words, bool windows) =>
        string.Join(' ', words.Skip(1).Prepend(CommandShape.ProgramForAllow(words[0], windows)));
}
