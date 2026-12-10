using System.Management.Automation.Language;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions.Shell;

namespace Kodemancer.PowerShell;

/// <summary>
/// Parses shell text with the PowerShell 7.6 parser (<c>Parser.ParseInput</c>, no runspace) into a Core
/// <see cref="ShellPlan"/> (M1-18b). The understood grammar is a whitelist (<see cref="AstCatalog"/>): statements of
/// <c>&amp;&amp;</c>/<c>||</c> chains of pipelines of commands with constant arguments and constant redirects. Everything
/// else is an unknown fragment, which the gate never auto-runs. Parse errors are a typed error: nothing runs.
/// </summary>
public sealed class ShellParser : IShellParser
{
    public static ShellParser Instance { get; } = new();

    Result<ShellPlan, ShellParseError> IShellParser.Parse(string text) => Parse(text);

    public static Result<ShellPlan, ShellParseError> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var ast = Parser.ParseInput(text, out _, out var errors);
        if (errors.Length > 0)
        {
            var list = errors.Select(e => $"{e.Message} (at character {e.Extent.StartOffset + 1})").ToList();
            return new ShellParseError($"the command is not valid PowerShell 7 syntax: {list[0]}", list);
        }
        var plan = new PlanBuilder(text).Build(ast);
        // `cmd || exit 1` parses, but `exit` there is looked up as a command and fails at run time (M1-18a spike).
        if (plan.Parts.FirstOrDefault(p => !p.CallOperator && Keywords.Contains(p.Name)) is { } keyword)
        {
            var message = $"`{keyword.Name}` is a PowerShell keyword, not a command, so it cannot follow && or || or a pipe; "
                + "run it as its own statement, e.g. `dotnet test; if (-not $?) { exit 1 }`";
            return new ShellParseError(message, [message]);
        }
        return plan;
    }

    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase) { "exit", "return", "throw", "break", "continue" };
}
