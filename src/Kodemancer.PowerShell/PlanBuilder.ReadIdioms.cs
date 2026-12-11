using System.Management.Automation.Language;
using Kodemancer.Core.Permissions.Shell;

namespace Kodemancer.PowerShell;

/// <summary>
/// M3-22a: the two pure-read idioms the owner's agents wrote, understood narrowly (LTP-067 note): an <c>if</c> around reads only,
/// and a comma list of bare property names (<c>Select-Object Name, Length</c>). Anything in doubt stays an unknown fragment.
/// </summary>
internal sealed partial class PlanBuilder
{
    /// <summary>
    /// M3-22a: <c>if (Test-Path x) { Get-Content x }</c>. An <c>if</c> whose conditions and bodies are only plain pipelines of
    /// read-only cmdlets (no redirect, no nested statement, no expression) runs at most those reads, so each condition and body
    /// pipeline becomes a statement of the plan, marked <see cref="ShellStatement.ControlFlow"/>, and each part is checked as if it
    /// always ran. Anything else in or around it keeps the whole <c>if</c> an unknown fragment, as before.
    /// </summary>
    private void IfStatement(IfStatementAst ifs, List<ShellStatement> statements)
    {
        _seen.Add(ifs);
        foreach (var (condition, body) in ifs.Clauses)
        {
            statements.Add(new ShellStatement([new ShellChainLink(ChainOperator.None, Pipeline((PipelineAst)condition))]) { ControlFlow = "if" });
            Body(body, statements);
        }
        if (ifs.ElseClause is { } otherwise)
        {
            Body(otherwise, statements);
        }
    }

    private void Body(StatementBlockAst block, List<ShellStatement> statements)
    {
        _seen.Add(block);
        foreach (var st in block.Statements)
        {
            statements.Add(new ShellStatement([new ShellChainLink(ChainOperator.None, Pipeline((PipelineAst)st))]) { ControlFlow = "if" });
        }
    }

    /// <summary>Only pipelines of read-only cmdlets with no redirect, in every condition and body (M3-22a).</summary>
    private static bool ReadsOnly(IfStatementAst ifs)
    {
        var blocks = ifs.Clauses.Select(c => c.Item2).Concat(ifs.ElseClause is { } e ? [e] : []).ToList();
        if (blocks.Any(b => b.Traps is { Count: > 0 }))
        {
            return false;
        }
        var pipelines = ifs.Clauses.Select(c => c.Item1).Concat(blocks.SelectMany(b => b.Statements)).ToList();
        return pipelines.Count > 0 && pipelines.All(p => p is PipelineAst { Background: false } pipe
            && pipe.PipelineElements.All(el => el is CommandAst c && ReadOnlyCommand(c)));
    }

    private static bool ReadOnlyCommand(CommandAst c)
    {
        if (c.InvocationOperator != TokenKind.Unknown || c.Redirections.Count > 0 || c.CommandElements[0] is not StringConstantExpressionAst name)
        {
            return false;
        }
        var (kind, canonical) = BuiltInCommands.Resolve(name.Value);
        return kind == ShellPartKind.Cmdlet && CmdletTable.ClassOf(canonical) == CmdletClass.ReadOnly;
    }

    /// <summary>M3-22a: the names of a comma list of bare words shaped like property names (letters, digits, underscore), or null.</summary>
    private static List<string>? NameList(ArrayLiteralAst list)
    {
        var names = new List<string>();
        foreach (var e in list.Elements)
        {
            if (e is not StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } word || !PropertyName(word.Value))
            {
                return null;
            }
            names.Add(word.Value);
        }
        return names.Count > 1 ? names : null;
    }

    private static bool PropertyName(string s) =>
        s.Length > 0 && (char.IsAsciiLetter(s[0]) || s[0] == '_') && s.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_');
}
