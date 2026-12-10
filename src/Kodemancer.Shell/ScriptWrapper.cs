using System.Management.Automation.Language;
using Kodemancer.Core.Models;

namespace Kodemancer.Shell;

/// <summary>
/// The script the session runs: the approved text unchanged, then one statement of ours that records <c>$?</c> of the
/// last statement (<see cref="Kodemancer.Core.Tools.Commands.Helper.ShellExitStatus"/>). <c>$?</c> must be read inside
/// the same invocation, so the line is appended. The joint is <c>\n;\n</c>: a trailing backtick continuation would
/// swallow the newline, and the <c>;</c> still ends the user's statement. The result is re-parsed and must be exactly
/// the user's statements plus ours; anything else is refused and nothing runs.
/// </summary>
public static class ScriptWrapper
{
    public const string StatusVariable = "__km_ok";

    public const string Suffix = "\n;\n$global:" + StatusVariable + " = $?";

    public static Result<string, string> Wrap(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var original = Parser.ParseInput(text, out _, out var originalErrors);
        var wrapped = text + Suffix;
        var ast = Parser.ParseInput(wrapped, out _, out var errors);
        if (originalErrors.Length > 0 || errors.Length > 0)
        {
            return Result.Fail<string, string>("the command cannot be wrapped for its exit status: it does not parse");
        }
        var before = original.EndBlock?.Statements.Count ?? 0;
        if (original.BeginBlock is not null || original.ProcessBlock is not null || original.DynamicParamBlock is not null
            || ast.EndBlock is not { } end || end.Statements.Count != before + 1
            || end.Statements[^1] is not AssignmentStatementAst last || last.Extent.StartOffset < text.Length
            || last.Extent.Text != Suffix.TrimStart('\n', ';'))
        {
            return Result.Fail<string, string>("the command cannot be wrapped for its exit status (named script blocks or an unfinished line); nothing ran");
        }
        return Result.Ok<string, string>(wrapped);
    }
}
