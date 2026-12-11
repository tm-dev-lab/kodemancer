using System.Globalization;
using System.Management.Automation.Language;
using Kodemancer.Core.Permissions.Shell;

namespace Kodemancer.PowerShell;

/// <summary>
/// Recursive descent over the AST (M1-18b). Each understood node is recorded as consumed; every other node becomes an
/// unknown fragment with a reason. A final sweep turns any node neither consumed nor inside an unknown fragment into
/// an unknown fragment too, so a shape the descent does not expect can never pass silently.
/// </summary>
internal sealed partial class PlanBuilder(string text)
{
    private readonly HashSet<Ast> _seen = new(ReferenceEqualityComparer.Instance);
    private readonly List<ShellUnknown> _unknowns = [];

    public ShellPlan Build(ScriptBlockAst ast)
    {
        _seen.Add(ast);
        if (ast.ScriptRequirements is not null)
        {
            Unknown(ast, "a #requires line loads modules or checks the host");
        }
        if (ast.ParamBlock is { } param)
        {
            Unknown(param, AstCatalog.Types["System.Management.Automation.Language.ParamBlockAst"]);
        }
        foreach (var u in ast.UsingStatements)
        {
            Unknown(u, AstCatalog.UnknownReason(u.GetType())!);
        }
        foreach (var block in new[] { ast.DynamicParamBlock, ast.BeginBlock, ast.ProcessBlock, ast.CleanBlock })
        {
            if (block is not null)
            {
                Unknown(block, "a named script block (begin/process/clean) runs code");
            }
        }
        var statements = new List<ShellStatement>();
        if (ast.EndBlock is { } end)
        {
            if (!end.Unnamed)
            {
                Unknown(end, "a named script block (end) runs code");
            }
            else
            {
                _seen.Add(end);
                foreach (var trap in end.Traps ?? [])
                {
                    Unknown(trap, AstCatalog.UnknownReason(trap.GetType())!);
                }
                foreach (var st in end.Statements)
                {
                    if (st is IfStatementAst ifs && ReadsOnly(ifs))
                    {
                        IfStatement(ifs, statements); // M3-22a: control flow around pure reads only
                    }
                    else if (Statement(st) is { } s)
                    {
                        statements.Add(s);
                    }
                }
            }
        }
        Sweep(ast);
        return new ShellPlan(text, statements, _unknowns.OrderBy(u => u.Extent.Start).ToList());
    }

    private ShellStatement? Statement(StatementAst st)
    {
        switch (st)
        {
            case PipelineChainAst { Background: true }:
            case PipelineAst { Background: true }:
                Unknown(st, "a background job (&) keeps running after the command returns");
                return null;
            case PipelineChainAst chain:
                var links = new List<ShellChainLink>();
                Chain(chain, links);
                return new ShellStatement(links);
            case PipelineAst pipe:
                return new ShellStatement([new ShellChainLink(ChainOperator.None, Pipeline(pipe))]);
            default:
                Unknown(st, AstCatalog.UnknownReason(st.GetType()) ?? "a statement that is not a pipeline");
                return null;
        }
    }

    private void Chain(PipelineChainAst chain, List<ShellChainLink> links)
    {
        _seen.Add(chain);
        switch (chain.LhsPipelineChain)
        {
            case PipelineChainAst inner:
                Chain(inner, links);
                break;
            case PipelineAst first:
                links.Add(new ShellChainLink(ChainOperator.None, Pipeline(first)));
                break;
            default:
                Unknown(chain.LhsPipelineChain, AstCatalog.UnknownReason(chain.LhsPipelineChain.GetType()) ?? "an unexpected chain element");
                break;
        }
        var op = chain.Operator == TokenKind.AndAnd ? ChainOperator.And : ChainOperator.Or;
        links.Add(new ShellChainLink(op, Pipeline(chain.RhsPipeline)));
    }

    private ShellPipeline Pipeline(PipelineAst pipe)
    {
        var parts = new List<ShellPart>();
        if (pipe.Background)
        {
            Unknown(pipe, "a background job (&) keeps running after the command returns");
            return new ShellPipeline(parts);
        }
        _seen.Add(pipe);
        for (var i = 0; i < pipe.PipelineElements.Count; i++)
        {
            var element = pipe.PipelineElements[i];
            if (element is CommandAst command)
            {
                if (Command(command, i) is { } part)
                {
                    parts.Add(part);
                }
                continue;
            }
            var inner = element is CommandExpressionAst expression ? expression.Expression.GetType() : element.GetType();
            Unknown(element, AstCatalog.UnknownReason(inner) ?? "an expression in a pipeline is computed at run time");
        }
        return new ShellPipeline(parts);
    }

    private ShellPart? Command(CommandAst c, int position)
    {
        if (c.InvocationOperator == TokenKind.Dot)
        {
            Unknown(c, "dot-sourcing runs a script inside the session");
            return null;
        }
        var call = c.InvocationOperator == TokenKind.Ampersand;
        if ((!call && c.InvocationOperator != TokenKind.Unknown) || c.CommandElements[0] is not StringConstantExpressionAst nameAst)
        {
            Unknown(c, call ? "& with a target computed at run time" : "the command name is computed at run time");
            return null;
        }
        _seen.Add(c);
        _seen.Add(nameAst);
        var name = nameAst.Value;
        var (kind, canonical) = BuiltInCommands.Resolve(name);
        var args = new List<ShellArgument>();
        var hasUnknown = false;
        for (var i = 1; i < c.CommandElements.Count; i++)
        {
            var element = c.CommandElements[i];
            if (element is StringConstantExpressionAst { StringConstantType: StringConstantType.BareWord } stop && stop.Extent.Text == "--%")
            {
                // The spike: `--%` parses as a literal plus one verbatim string, passed to the program as is.
                var last = c.CommandElements[^1].Extent;
                UnknownRange(stop.Extent.StartOffset, last.EndOffset, "--% passes the rest of the line to the program verbatim");
                hasUnknown = true;
                break;
            }
            if (Argument(element, kind) is { } arg)
            {
                args.Add(arg);
            }
            else
            {
                hasUnknown = true;
            }
        }
        var redirects = new List<ShellRedirect>();
        foreach (var r in c.Redirections)
        {
            if (Redirect(r) is { } redirect)
            {
                redirects.Add(redirect);
            }
            else
            {
                hasUnknown = true;
            }
        }
        return new ShellPart(kind, name, canonical, args, redirects, Extent(c))
        {
            CallOperator = call,
            HasUnknown = hasUnknown,
            Position = position,
        };
    }

    private ShellArgument? Argument(CommandElementAst element, ShellPartKind kind)
    {
        switch (element)
        {
            case StringConstantExpressionAst s:
                _seen.Add(s);
                return new ShellArgument(s.Value, s.Extent.Text) { Quoted = s.StringConstantType != StringConstantType.BareWord };
            case ConstantExpressionAst k when Decimal(k.Extent.Text):
                _seen.Add(k);
                return new ShellArgument(k.Extent.Text, k.Extent.Text);
            case ConstantExpressionAst k:
                Unknown(k, "a number in a non-decimal form is converted at run time");
                return null;
            case CommandParameterAst p:
                return Parameter(p, kind);
            case VariableExpressionAst v:
                Unknown(v, v.Splatted ? "splatting passes a variable's contents as arguments" : "a variable is read at run time");
                return null;
            case ArrayLiteralAst list when kind == ShellPartKind.Cmdlet && NameList(list) is { } names:
                // M3-22a: `Select-Object Name, Length`, a literal list of bare property names; the gate allows it only on a
                // read-only cmdlet's non-path parameter (ShellPartRules), and never on a native program.
                _seen.Add(list);
                foreach (var e in list.Elements)
                {
                    _seen.Add(e);
                }
                return new ShellArgument(string.Join(',', names), list.Extent.Text) { Items = names };
            default:
                Unknown(element, AstCatalog.UnknownReason(element.GetType()) ?? "an argument computed at run time");
                return null;
        }
    }

    private ShellArgument? Parameter(CommandParameterAst p, ShellPartKind kind)
    {
        string? attached = null;
        IReadOnlyList<string>? items = null;
        switch (p.Argument)
        {
            case null:
                break;
            case StringConstantExpressionAst s when kind == ShellPartKind.Cmdlet || s.StringConstantType == StringConstantType.BareWord:
                _seen.Add(s);
                attached = s.Value;
                break;
            case StringConstantExpressionAst:
                Unknown(p, "a quoted value attached to a program's parameter is passed in a form that cannot be checked");
                return null;
            case ConstantExpressionAst k when Decimal(k.Extent.Text):
                _seen.Add(k);
                attached = k.Extent.Text;
                break;
            case ArrayLiteralAst list when kind == ShellPartKind.Cmdlet && NameList(list) is { } names:
                _seen.Add(list);
                foreach (var e in list.Elements)
                {
                    _seen.Add(e);
                }
                items = names;
                attached = string.Join(',', names);
                break;
            default:
                Unknown(p, "the parameter value is computed at run time");
                return null;
        }
        _seen.Add(p);
        // En and em dashes are parameter dashes in PowerShell; the gate sees the plain form.
        var token = "-" + p.ParameterName + (attached is not null ? ":" + attached : p.Extent.Text.EndsWith(':') ? ":" : string.Empty);
        return new ShellArgument(token, p.Extent.Text) { Parameter = p.ParameterName, Attached = attached, Items = items };
    }

    private ShellRedirect? Redirect(RedirectionAst r)
    {
        switch (r)
        {
            case MergingRedirectionAst m:
                _seen.Add(m);
                return new ShellRedirect(Stream(m.FromStream), ShellRedirectKind.Merge, null, false, Stream(m.ToStream), Extent(m));
            case FileRedirectionAst { Location: StringConstantExpressionAst s } f:
                _seen.Add(f);
                _seen.Add(s);
                return new ShellRedirect(Stream(f.FromStream), ShellRedirectKind.File, s.Value, f.Append, null, Extent(f));
            case FileRedirectionAst { Location: VariableExpressionAst { Splatted: false } v } f
                when v.VariablePath.UserPath.Equals("null", StringComparison.OrdinalIgnoreCase):
                _seen.Add(f);
                _seen.Add(v);
                return new ShellRedirect(Stream(f.FromStream), ShellRedirectKind.Null, null, f.Append, null, Extent(f));
            default:
                Unknown(r, "the redirect target is computed at run time");
                return null;
        }
    }

    /// <summary>Fail-closed sweep: every node neither consumed nor inside an unknown fragment becomes one.</summary>
    private void Sweep(ScriptBlockAst ast)
    {
        foreach (var node in ast.FindAll(_ => true, searchNestedScriptBlocks: true).ToList())
        {
            if (_seen.Contains(node) || _unknowns.Any(u => node.Extent.StartOffset >= u.Extent.Start && node.Extent.EndOffset <= u.Extent.End))
            {
                continue;
            }
            Unknown(node, AstCatalog.UnknownReason(node.GetType()) ?? $"{node.GetType().Name} in a position the gate does not understand");
        }
    }

    private void Unknown(Ast node, string reason) =>
        _unknowns.Add(new ShellUnknown(Extent(node), reason) { Nested = Nested(node) });

    private void UnknownRange(int start, int end, string reason) =>
        _unknowns.Add(new ShellUnknown(new ShellExtent(start, end, text[start..end]), reason));

    /// <summary>Commands inside an unknown fragment, with their constant elements, for the hard denials only.</summary>
    private static List<IReadOnlyList<string>> Nested(Ast node)
    {
        var result = new List<IReadOnlyList<string>>();
        foreach (var c in node.FindAll(a => a is CommandAst, searchNestedScriptBlocks: true).Cast<CommandAst>())
        {
            if (c.CommandElements[0] is not StringConstantExpressionAst name)
            {
                continue;
            }
            var tokens = new List<string> { BuiltInCommands.Resolve(name.Value).Canonical };
            foreach (var e in c.CommandElements.Skip(1))
            {
                switch (e)
                {
                    case StringConstantExpressionAst s:
                        tokens.Add(s.Value);
                        break;
                    case ConstantExpressionAst k:
                        tokens.Add(k.Extent.Text);
                        break;
                    case CommandParameterAst p:
                        tokens.Add("-" + p.ParameterName + (p.Argument is StringConstantExpressionAst a ? ":" + a.Value : string.Empty));
                        break;
                }
            }
            result.Add(tokens);
        }
        return result;
    }

    private static bool Decimal(string s) =>
        s.Length > 0 && decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _)
        && s.All(ch => char.IsAsciiDigit(ch) || ch is '.' or '-' or '+');

    private static OutputChannel Stream(RedirectionStream s) => s switch
    {
        RedirectionStream.All => OutputChannel.All,
        RedirectionStream.Output => OutputChannel.Output,
        RedirectionStream.Error => OutputChannel.Error,
        RedirectionStream.Warning => OutputChannel.Warning,
        RedirectionStream.Verbose => OutputChannel.Verbose,
        RedirectionStream.Debug => OutputChannel.Debug,
        _ => OutputChannel.Information,
    };

    private static ShellExtent Extent(Ast node) => new(node.Extent.StartOffset, node.Extent.EndOffset, node.Extent.Text);
}
