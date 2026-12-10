using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tools.Files;

/// <summary>list_dir (LTP-049): sorted entries, directories end in <c>/</c>; links are listed, never followed; the spill folder is hidden (LTP-034), and so are .git and gitignored entries (M1-17, Q8).</summary>
public sealed class ListDirTool : ITool
{
    public string Name => "list_dir";

    public bool IsReadOnly => true;

    public ToolDefinition Definition { get; } = new(
        "list_dir",
        "List the entries of a workspace directory, sorted; directories end in '/'. Entries ignored by the workspace's .gitignore files and .git are not listed. "
        + "The path defaults to the workspace root.",
        ToolArgs.Schema("""
        {"type":"object","additionalProperties":false,"properties":{
          "path":{"type":"string","description":"Directory relative to the workspace root. Defaults to '.'."}}}
        """));

    public Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ct.ThrowIfCancellationRequested();
        var raw = ToolArgs.Text(args, "path", required: false, out var err) ?? ".";
        if (err is not null)
        {
            return Task.FromResult(ToolOutput.Error(err));
        }
        var resolved = ctx.Sandbox.Resolve(raw);
        if (!resolved.TryGetValue(out var p))
        {
            return Task.FromResult(ToolOutput.Error(resolved.Error));
        }
        if (FileKind.Of(p.Real) != EntryKind.Directory)
        {
            return Task.FromResult(ToolOutput.Error($"`{p.Relative}` is not a directory"));
        }
        var ignore = new WorkspaceIgnore(ctx.Sandbox.Root, PathSandbox.IgnoreCase);
        var named = ctx.Sandbox.ToRelative(p.Real); // a named directory is listed even when ignored (M1-17 F-01)
        var entries = new DirectoryInfo(p.Real)
            .EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 })
            // LTP-034: stored outputs are read by path from cut markers, never listed.
            // M1-17: .git and gitignored entries below the named directory are hidden like the spill folder.
            .Where(e => !ignore.IsIgnored(ctx.Sandbox.ToRelative(e.FullName), e is DirectoryInfo && e.LinkTarget is null, named))
            .Select(e => e is DirectoryInfo && e.LinkTarget is null ? e.Name + "/" : e.Name)
            .Order(StringComparer.Ordinal)
            .ToList();
        return Task.FromResult(ToolOutput.Ok(entries.Count == 0 ? "(empty)" : string.Join('\n', entries)));
    }
}
