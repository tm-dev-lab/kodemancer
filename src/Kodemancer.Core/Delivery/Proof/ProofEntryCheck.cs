using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Delivery.Proof;

/// <summary>
/// Decision Log "Proof (principles 8/9)": one proof entry is one command, spawned directly with no shell. An unquoted
/// <c>;</c>, <c>|</c>, <c>&amp;</c>, <c>&lt;</c>, <c>&gt;</c>, backtick or line break would need a shell to mean what
/// the author meant, so the entry is a plan error (M2-05) and the runner refuses it. Quotes follow
/// <see cref="Tools.Commands.CommandTokenizer"/> (single and double, no escapes): <c>"a|b"</c> is an ordinary argument.
/// The token checks close what quoting leaves open (M2-06 review F-01): proof entries come from agent-written task files,
/// are self-approved in Autonomous mode and rerun by integration and final verification without a plan check, so the
/// runner enforces them itself. Pure; M2-05 reuses all four. M2-22: <c>wsl</c> without <c>--exec</c>, <c>conhost</c> and a
/// git <c>!</c> alias count as inline shell code; a command past the expansion caps is refused by every check.
/// </summary>
public static class ProofEntryCheck
{
    private static readonly char[] Operators = [';', '|', '&', '<', '>', '`', '\n', '\r'];

    /// <summary>
    /// The refusals of <see cref="ProofRunner"/> that need no program lookup, in its order: shell operator, tokens,
    /// expansion caps, hard denials (with <paramref name="policy"/>), inline shell code, then the program token. The
    /// tokens, or the refusal (a <see cref="ProofCodes"/> code and its detail, not yet redacted).
    /// </summary>
    public static Result<IReadOnlyList<string>, ProofEntryRefusal> Structural(string entry, CommandPolicy? policy, bool windows)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (ShellOperator(entry) is { } op)
            return Refuse(ProofCodes.ShellOperator, $"`{entry}` uses the shell operator `{op}`; one proof entry is one command");
        var tokenized = CommandTokenizer.Tokenize(entry);
        if (!tokenized.TryGetValue(out var tokens))
            return Refuse(ProofCodes.InvalidEntry, tokenized.Error);
        if (TooComplex(tokens) is { } complex)
            return Refuse(ProofCodes.TooComplex, $"`{entry}`: {complex}");
        if (DeniedCommand(tokens, policy) is { } denied)
            return Refuse(ProofCodes.DeniedCommand, $"`{entry}`: {denied}");
        if (ShellWrapper(tokens) is { } wrapper)
            return Refuse(ProofCodes.ShellWrapper, $"`{entry}`: {wrapper}; one proof entry is one program run directly");
        if (ProgramResolver.CheckToken(tokens[0], windows) is { } tokenError)
            return Refuse(ProofCodes.InvalidEntry, tokenError);
        return Result.Ok<IReadOnlyList<string>, ProofEntryRefusal>(tokens);
    }

    /// <summary>
    /// M2-15 review F-01: every refusal <see cref="ProofRunner"/> can give an entry whatever is installed, so a command
    /// checked here before its program exists (a host-setup verify) is not refused once it does: <see cref="Structural"/>
    /// plus the argument rules against <paramref name="root"/> (malformed option, path outside the workspace). Only the
    /// program lookup (<c>missing_program</c>) and the batch-file argument rules, which need the resolved file, are left.
    /// </summary>
    /// <param name="root">Canonical workspace root the entry will run in (its working directory too).</param>
    public static ProofEntryRefusal? Refusal(string entry, string root, CommandPolicy? policy, bool windows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var structural = Structural(entry, policy, windows);
        if (!structural.TryGetValue(out var tokens))
            return structural.Error;
        var args = ArgumentRules.Inspect(tokens.Skip(1).ToList(), root, root, windows);
        if (args.Error is { } argError)
            return new(ProofCodes.InvalidEntry, argError);
        return args.OutsideRoot is { } outside ? new(ProofCodes.OutsideWorkspace, outside) : null;
    }

    private static Result<IReadOnlyList<string>, ProofEntryRefusal> Refuse(string code, string detail) =>
        Result.Fail<IReadOnlyList<string>, ProofEntryRefusal>(new ProofEntryRefusal(code, detail));

    /// <summary>The first unquoted shell operator in <paramref name="entry"/> (<c>&amp;&amp;</c> and <c>||</c> whole), or null.</summary>
    public static string? ShellOperator(string entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        char? quote = null;
        for (var i = 0; i < entry.Length; i++)
        {
            var c = entry[i];
            if (quote is { } q)
            {
                if (c == q)
                {
                    quote = null;
                }
                continue;
            }
            if (c is '"' or '\'')
            {
                quote = c;
                continue;
            }
            if (Array.IndexOf(Operators, c) < 0)
            {
                continue;
            }
            if (c is '\n' or '\r')
            {
                return "line break";
            }
            return i + 1 < entry.Length && entry[i + 1] == c && c is '&' or '|' ? new string(c, 2) : c.ToString();
        }
        return null;
    }

    /// <summary>
    /// M2-22: the command passes the expansion caps of <see cref="CommandShape.Expand(IReadOnlyList{string}, out bool, out bool)"/>
    /// (<see cref="CommandShape.MaxWrapperChain"/>, <see cref="CommandShape.MaxExpansions"/>, the byte limit). The reason, or null.
    /// </summary>
    public static string? TooComplex(IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        CommandShape.Expand(tokens, out _, out var overCap);
        return overCap ? CommandShape.TooComplexReason : null;
    }

    /// <summary>
    /// The hard denials of the permission layer (M1-18b <see cref="CommandEvaluator.HardCheck"/>): privilege programs
    /// (LTP-058), encoded PowerShell (LTP-069) and the built-in plus <paramref name="policy"/> denied patterns (LTP-068),
    /// over every wrapper expansion. The reason, or null. Guidance (<c>sudo</c>) is a refusal here too.
    /// </summary>
    public static string? DeniedCommand(IReadOnlyList<string> tokens, CommandPolicy? policy = null) =>
        CommandEvaluator.HardCheck(tokens, policy ?? CommandPolicy.Empty) is { } hit ? hit.Reason ?? "the command is denied" : null;

    /// <summary>
    /// Inline shell code: a shell, cmd or PowerShell given code on its command line hides a whole script (operators
    /// included) inside one quoted argument, so it is refused, behind wrappers too (<c>env bash -c "a; b"</c>,
    /// <c>timeout 5 sh -c ...</c>). See <see cref="CommandShape.InlineCodeSwitch"/>. Decision: every PowerShell entry with
    /// any argument is refused as well, <c>pwsh -File script.ps1</c> and the positional forms included
    /// (<c>powershell "..."</c> is <c>-Command</c>, <c>pwsh x.ps1</c> is <c>-File</c>): PowerShell scripts run through
    /// <c>run_command</c> with a human, never as proof. Interpreters (<c>python -m pytest</c>, <c>npx</c>,
    /// <c>dotnet run</c>) and worktree scripts (<c>./scripts/test.sh</c>) are ordinary proofs and pass.
    /// </summary>
    public static string? ShellWrapper(IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var expanded = CommandShape.Expand(tokens, out _, out var overCap);
        if (overCap)
        {
            return CommandShape.TooComplexReason; // M2-22: fail closed even when called alone.
        }
        foreach (var cmd in expanded)
        {
            if (CommandShape.GitShellAlias(cmd) is { } alias)
            {
                return alias;
            }
            var program = CommandShape.PlainName(cmd[0]);
            var flag = CommandShape.InlineCodeSwitch(cmd);
            if (flag is null && program is "powershell" or "pwsh" && cmd.Count > 1)
            {
                flag = cmd[1]; // Any argument: a positional path (`pwsh /ws/x.ps1`) is `-File`, quoted text `-Command`.
            }
            if (flag is not null)
            {
                return $"`{program}` runs the code or script in `{flag}`";
            }
        }
        return null;
    }
}

/// <summary>Why one proof entry is refused: a <see cref="ProofCodes"/> code and its detail.</summary>
public sealed record ProofEntryRefusal(string Code, string Detail);
