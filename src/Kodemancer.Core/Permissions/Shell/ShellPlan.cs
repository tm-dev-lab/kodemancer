using Kodemancer.Core.Models;

namespace Kodemancer.Core.Permissions.Shell;

/// <summary>How a part runs: an external program, or a cmdlet/function/alias of the locked PowerShell session.</summary>
public enum ShellPartKind
{
    Native,
    Cmdlet,
}

/// <summary>How a pipeline joins the previous one inside a statement (PowerShell 7 pipeline chains).</summary>
public enum ChainOperator
{
    /// <summary>The first pipeline of a statement (statements are split by <c>;</c> or a newline).</summary>
    None,

    /// <summary><c>&amp;&amp;</c>: runs when the previous pipeline succeeded.</summary>
    And,

    /// <summary><c>||</c>: runs when the previous pipeline failed.</summary>
    Or,
}

/// <summary>A PowerShell output stream, as used by redirections.</summary>
public enum OutputChannel
{
    All,
    Output,
    Error,
    Warning,
    Verbose,
    Debug,
    Information,
}

/// <summary>What a redirection does.</summary>
public enum ShellRedirectKind
{
    /// <summary><c>&gt; file</c> or <c>&gt;&gt; file</c>: writes a file (checked like a write).</summary>
    File,

    /// <summary><c>&gt; $null</c>: discards the stream.</summary>
    Null,

    /// <summary><c>2&gt;&amp;1</c>: merges one stream into another.</summary>
    Merge,
}

/// <summary>A span of the original text (character offsets), shown to the human for unknown fragments.</summary>
public sealed record ShellExtent(int Start, int End, string Text);

/// <summary>
/// One constant command element after the name. <see cref="Value"/> is the resolved text (quotes removed,
/// backtick escapes applied). For a parameter (<c>-Recurse</c>, <c>-Path:x</c>, <c>--</c>), <see cref="Parameter"/>
/// is its name without the dash and <see cref="Value"/> is the written token with the dash normalized to <c>-</c>
/// (en/em dashes are parameter dashes in PowerShell); <see cref="Attached"/> is a <c>-Name:value</c> value.
/// </summary>
public sealed record ShellArgument(string Value, string Raw)
{
    public string? Parameter { get; init; }

    public string? Attached { get; init; }

    /// <summary>The value was written in quotes (single, double or here-string).</summary>
    public bool Quoted { get; init; }

    public bool IsParameter => Parameter is not null;

    /// <summary>
    /// M3-22a: a literal comma list of bare names (<c>Select-Object Name, Length</c>), only ever on a cmdlet; <see cref="Value"/>
    /// (or <see cref="Attached"/>) is the names joined by commas. The gate allows it only on a read-only cmdlet's non-path parameter.
    /// </summary>
    public IReadOnlyList<string>? Items { get; init; }

    public bool IsList => Items is not null;
}

/// <summary>A redirection of one part.</summary>
/// <param name="From">The redirected stream.</param>
/// <param name="Kind">File, <c>$null</c> or merge.</param>
/// <param name="Path">The constant target path for <see cref="ShellRedirectKind.File"/>.</param>
/// <param name="Append"><c>&gt;&gt;</c>.</param>
/// <param name="To">The stream merged into, for <see cref="ShellRedirectKind.Merge"/>.</param>
/// <param name="Extent">Where it was written.</param>
public sealed record ShellRedirect(OutputChannel From, ShellRedirectKind Kind, string? Path, bool Append, OutputChannel? To, ShellExtent Extent);

/// <summary>
/// One command of a pipeline. <see cref="Name"/> is the command as written (quotes removed);
/// <see cref="CanonicalName"/> resolves built-in aliases of the locked session (<c>rm</c> is <c>Remove-Item</c>,
/// <c>ls</c> is <c>Get-ChildItem</c>) and module qualification; for a native program it is the name as written.
/// </summary>
public sealed record ShellPart(
    ShellPartKind Kind, string Name, string CanonicalName, IReadOnlyList<ShellArgument> Arguments, IReadOnlyList<ShellRedirect> Redirects, ShellExtent Extent)
{
    /// <summary>Invoked with <c>&amp; 'name'</c> (a constant target).</summary>
    public bool CallOperator { get; init; }

    /// <summary>Index in its pipeline as written (an unknown element before it still counts).</summary>
    public int Position { get; init; }

    /// <summary>Some element of this part was an unknown fragment (it is listed in <see cref="ShellPlan.Unknowns"/>, not here).</summary>
    public bool HasUnknown { get; init; }

    /// <summary>The argument vector as a native program would see it: name, then each argument's <see cref="ShellArgument.Value"/>.</summary>
    public IReadOnlyList<string> Tokens => [Name, .. Arguments.Select(a => a.Value)];

    /// <summary>Same as <see cref="Tokens"/> with the canonical name: the form allow, deny and "always" use.</summary>
    public IReadOnlyList<string> CanonicalTokens => [CanonicalName, .. Arguments.Select(a => a.Value)];

    /// <summary>The canonical command as one line (what "always" saves for this part).</summary>
    public string CanonicalText => string.Join(' ', CanonicalTokens);
}

/// <summary>A pipeline: parts joined by <c>|</c>.</summary>
public sealed record ShellPipeline(IReadOnlyList<ShellPart> Parts);

/// <summary>One pipeline of a statement and how it joins the previous one.</summary>
public sealed record ShellChainLink(ChainOperator Operator, ShellPipeline Pipeline);

/// <summary>A statement: pipelines joined by <c>&amp;&amp;</c> / <c>||</c>.</summary>
public sealed record ShellStatement(IReadOnlyList<ShellChainLink> Links)
{
    /// <summary>
    /// M3-22a: the control flow this pipeline sits in (<c>if</c>: a condition or a body of an <c>if</c> around read-only cmdlets
    /// only); null for a plain statement. Each part is still checked as if it always ran.
    /// </summary>
    public string? ControlFlow { get; init; }
}

/// <summary>
/// Text the parser does not understand (variables, subexpressions, script blocks, control flow, <c>--%</c>...).
/// It is never auto-run: the human is asked once with the fragment highlighted.
/// <see cref="Nested"/> holds the commands found inside it (canonical name and constant arguments), only so that
/// hard denials (privilege, denylist, encoded commands) still apply to them.
/// </summary>
public sealed record ShellUnknown(ShellExtent Extent, string Reason)
{
    public IReadOnlyList<IReadOnlyList<string>> Nested { get; init; } = [];
}

/// <summary>
/// The parsed form of a shell line (M1-18b): plain records with no PowerShell types. Statements (split by
/// <c>;</c> or newlines) of chains (<c>&amp;&amp;</c>, <c>||</c>) of pipelines of parts, plus every fragment the parser
/// did not understand. The grammar is a whitelist: anything not understood is an <see cref="Unknowns"/> entry.
/// </summary>
public sealed record ShellPlan(string Text, IReadOnlyList<ShellStatement> Statements, IReadOnlyList<ShellUnknown> Unknowns)
{
    /// <summary>Every part, in order.</summary>
    public IEnumerable<ShellPart> Parts => Statements.SelectMany(s => s.Links).SelectMany(l => l.Pipeline.Parts);
}

/// <summary>The text could not be parsed; nothing runs (M1-18b).</summary>
/// <param name="Message">Model-facing summary.</param>
/// <param name="Errors">Each parser error with its offset.</param>
public sealed record ShellParseError(string Message, IReadOnlyList<string> Errors);

/// <summary>Turns shell text into a <see cref="ShellPlan"/> without running anything (no runspace).</summary>
public interface IShellParser
{
    Result<ShellPlan, ShellParseError> Parse(string text);
}
