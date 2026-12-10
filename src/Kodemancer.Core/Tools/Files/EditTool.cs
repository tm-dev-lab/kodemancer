using System.Globalization;
using System.Text;
using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tools.Files;

/// <summary>
/// str_replace and apply_patch: snippet edits through <see cref="PatchEngine"/> (LTP-046/047/048).
/// apply_patch follows the rulebook's old/new contract plus <c>replace_all</c>; str_replace is the
/// same edit with a unique match always required.
/// </summary>
public sealed class EditTool : ITool
{
    private const int ContextLines = 4;
    private const int MaxReportLines = 60;

    private readonly bool _allowReplaceAll;

    private EditTool(string name, bool allowReplaceAll, string description, string schema)
    {
        Name = name;
        _allowReplaceAll = allowReplaceAll;
        Definition = new ToolDefinition(name, description, ToolArgs.Schema(schema));
    }

    public string Name { get; }

    public bool IsReadOnly => false;

    public ToolDefinition Definition { get; }

    public static EditTool StrReplace() => new(
        "str_replace",
        allowReplaceAll: false,
        "Replace one unique occurrence of `old` with `new` in a file. If the exact text is not found, lines are matched ignoring "
        + "trailing whitespace and CRLF/LF differences. Fails when the snippet occurs more than once: include more context. "
        + "The file's line endings are preserved. Replies with the edited lines and 4 lines of context.",
        """
        {"type":"object","additionalProperties":false,"required":["path","old","new"],"properties":{
          "path":{"type":"string","description":"File path relative to the workspace root."},
          "old":{"type":"string","minLength":1,"description":"Exact text to replace; must occur once."},
          "new":{"type":"string","description":"Replacement text."}}}
        """);

    public static EditTool ApplyPatch() => new(
        "apply_patch",
        allowReplaceAll: true,
        "Patch a file by replacing the snippet `old` with `new`. Exact match first; without replace_all the snippet must be unique, "
        + "and when not found exactly, lines are matched ignoring trailing whitespace and CRLF/LF differences. With replace_all "
        + "every exact occurrence is replaced. The file's line endings and BOM are preserved. Replies with the edited lines and context.",
        """
        {"type":"object","additionalProperties":false,"required":["path","old","new"],"properties":{
          "path":{"type":"string","description":"File path relative to the workspace root."},
          "old":{"type":"string","minLength":1,"description":"Text to replace. Include about 3 lines of context to make it unique."},
          "new":{"type":"string","description":"Replacement text."},
          "replace_all":{"type":"boolean","default":false,"description":"Replace every exact occurrence instead of exactly one."}}}
        """);

    public async Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ct.ThrowIfCancellationRequested();
        var raw = ToolArgs.Text(args, "path", required: true, out var err);
        var old = err is null ? ToolArgs.Text(args, "old", required: true, out err) : null;
        var replacement = err is null ? ToolArgs.Text(args, "new", required: true, out err) : null;
        var replaceAll = err is null && _allowReplaceAll && ToolArgs.Bool(args, "replace_all", false, out err);
        if (err is not null || old is null || replacement is null)
        {
            return ToolOutput.Error(err ?? "field `old` (string) is required");
        }
        return await RunAsync(ctx, raw, old, replacement, replaceAll, ct).ConfigureAwait(false);
    }

    private async Task<ToolOutput> RunAsync(ToolContext ctx, string? raw, string old, string replacement, bool replaceAll, CancellationToken ct)
    {
        var resolved = ctx.Sandbox.ResolveForWrite(raw);
        if (!resolved.TryGetValue(out var p))
        {
            return ToolOutput.Error(resolved.Error);
        }
        if (await FileChecks.CheckScopeAsync(ctx, Name, p, ct).ConfigureAwait(false) is { } outOfScope)
        {
            return outOfScope;
        }
        var refusal = FileChecks.RequireRegular(p) ?? ctx.Ledger.CheckBeforeChange(p.Real, requireRead: false);
        if (refusal is not null)
        {
            return ToolOutput.Error(refusal);
        }
        if (new FileInfo(p.Real).Length > TextFile.WholeFileCap)
        {
            return ToolOutput.Error($"`{p.Relative}` is larger than 1 MiB; patching is limited to 1 MiB");
        }
        // M1-20: ask before reading, so the patch applies to the file as it is after the human answered.
        if (await FileChecks.AskIfProtectedAsync(ctx, Name, p, ct).ConfigureAwait(false) is { } denied)
        {
            return denied;
        }
        if (p.Protected is not null && ctx.Ledger.CheckBeforeChange(p.Real, requireRead: false) is { } changed)
        {
            return ToolOutput.Error(changed);
        }
        var text = TextFile.DecodeStrict(TextFile.ReadAllBytes(p.Real));
        if (text is null)
        {
            return ToolOutput.Error($"`{p.Relative}` is not valid UTF-8; it cannot be patched safely");
        }
        var patched = PatchEngine.Apply(text, old, replacement, replaceAll, p.Relative);
        if (!patched.TryGetValue(out var result))
        {
            return ToolOutput.Error(patched.Error);
        }
        TextFile.WriteAllText(p.Real, result.Text);
        ctx.Ledger.Record(p.Real);
        return ToolOutput.Ok(Report(p.Relative, result));
    }

    /// <summary>LTP-048: header, numbered edited lines with ±4 lines of context, at most 60 lines.</summary>
    internal static string Report(string relative, PatchResult result)
    {
        var lines = PatchEngine.LineSpans(result.Text);
        var first = LineOf(lines, result.EditStart);
        var last = result.EditEnd > result.EditStart ? LineOf(lines, result.EditEnd - 1) : first;
        var from = Math.Max(1, first - ContextLines);
        var to = Math.Min(lines.Count, last + ContextLines);
        var shown = Math.Min(to - from + 1, MaxReportLines);
        var width = (from + shown - 1).ToString(CultureInfo.InvariantCulture).Length;
        var sb = new StringBuilder($"patch applied to {relative} (lines {first} to {last}):");
        for (var n = from; n < from + shown; n++)
        {
            var (s, contentEnd, _) = lines[n - 1];
            sb.Append('\n').Append(n.ToString(CultureInfo.InvariantCulture).PadLeft(width)).Append(" | ")
                .Append(result.Text, s, contentEnd - s);
        }
        var more = to - from + 1 - shown;
        if (more > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"\n[{more} more lines; use read_file with start_line]");
        }
        return sb.ToString();
    }

    /// <summary>1-based line holding char offset <paramref name="offset"/> (char offsets, so multibyte text is safe).</summary>
    private static int LineOf(List<(int Start, int ContentEnd, int LineEnd)> lines, int offset)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (offset < lines[i].LineEnd)
            {
                return i + 1;
            }
        }
        return Math.Max(1, lines.Count);
    }
}
