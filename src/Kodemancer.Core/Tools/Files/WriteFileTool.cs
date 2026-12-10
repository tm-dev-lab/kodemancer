using System.Text;
using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tools.Files;

/// <summary>write_file: create or replace a whole file (LTP-041, LTP-043, LTP-045, DLV-089).</summary>
public sealed class WriteFileTool : ITool
{
    public string Name => "write_file";

    public bool IsReadOnly => false;

    public ToolDefinition Definition { get; } = new(
        "write_file",
        "Create a file or replace its whole content. Parent directories are created. An existing file must have been read "
        + "in this session first, and must not have changed since. Content is written byte for byte (no line-ending conversion). "
        + "For small edits prefer str_replace or apply_patch.",
        ToolArgs.Schema("""
        {"type":"object","additionalProperties":false,"required":["path","content"],"properties":{
          "path":{"type":"string","description":"File path relative to the workspace root."},
          "content":{"type":"string","description":"The complete new content of the file."}}}
        """));

    public async Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ct.ThrowIfCancellationRequested();
        var raw = ToolArgs.Text(args, "path", required: true, out var err);
        var content = err is null ? ToolArgs.Text(args, "content", required: true, out err) : null;
        if (err is not null || content is null)
        {
            return ToolOutput.Error(err ?? "field `content` (string) is required");
        }
        if (Encoding.UTF8.GetByteCount(content) > TextFile.WholeFileCap)
        {
            return ToolOutput.Error("content is larger than 1 MiB");
        }
        var resolved = ctx.Sandbox.ResolveForWrite(raw);
        if (!resolved.TryGetValue(out var p))
        {
            return ToolOutput.Error(resolved.Error);
        }
        // M2-07: scope first, so an out-of-scope file is never "read it first" and then refused.
        if (await FileChecks.CheckScopeAsync(ctx, Name, p, ct).ConfigureAwait(false) is { } outOfScope)
        {
            return outOfScope;
        }
        var refusal = FileChecks.RequireWritable(p) ?? ctx.Ledger.CheckBeforeChange(p.Real, requireRead: true);
        if (refusal is not null)
        {
            return ToolOutput.Error(refusal);
        }
        if (p.Protected is not null)
        {
            if (await FileChecks.AskIfProtectedAsync(ctx, Name, p, ct).ConfigureAwait(false) is { } denied)
            {
                return denied;
            }
            // The human may have taken a while: the file must still be as it was read (LTP-045).
            if (ctx.Ledger.CheckBeforeChange(p.Real, requireRead: true) is { } changed)
            {
                return ToolOutput.Error(changed);
            }
        }
        var existed = File.Exists(p.Real);
        var parent = Path.GetDirectoryName(p.Real);
        if (parent is not null)
        {
            Directory.CreateDirectory(parent);
        }
        TextFile.WriteAllText(p.Real, content);
        ctx.Ledger.Record(p.Real);
        var bytes = Encoding.UTF8.GetByteCount(content);
        return ToolOutput.Ok($"{(existed ? "wrote" : "created")} {p.Relative} ({bytes} bytes)");
    }
}
