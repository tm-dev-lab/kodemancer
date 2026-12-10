using System.Globalization;
using System.Text;
using System.Text.Json;
using Kodemancer.Core.Git;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools;

namespace Kodemancer.Core.Delivery.Review;

/// <summary>
/// <c>diff_file</c> (LTP-039 reviewer list, DLV-050): the patch of one changed file from the reviewed diff the app
/// computed, never the live worktree. Paged by lines so a large omitted file stays under the result cap.
/// </summary>
public sealed class DiffFileTool(IReadOnlyList<FileDiff> diff) : ITool
{
    /// <summary>Under the registry's per-result cap (16 KiB) so a page is never cut.</summary>
    public const int PageBytes = 12 * 1024;

    public string Name => "diff_file";

    public bool IsReadOnly => true;

    public ToolDefinition Definition { get; } = new(
        "diff_file",
        "Show the reviewed diff of one changed file (unified format). Long patches come in pages; pass start_line to continue.",
        ToolArgs.Schema("""
        {"type":"object","additionalProperties":false,"required":["path"],"properties":{
          "path":{"type":"string","description":"The changed file, as listed in the diff."},
          "start_line":{"type":"integer","description":"First patch line to show, from 1. Defaults to 1."}}}
        """));

    public Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var path = ToolArgs.Text(args, "path", required: true, out var err);
        var start = err is null ? ToolArgs.PositiveInt(args, "start_line", out err) ?? 1 : 1;
        if (err is not null || path is null)
        {
            return Task.FromResult(ToolOutput.Error(err ?? "path is required"));
        }
        var wanted = ReviewPaths.Normalize(path);
        // M2-09 review F-02: an exact path always wins, ordinal first, then ignoring case, then the suffix match.
        var matches = diff.Where(f => string.Equals(f.Path, wanted, StringComparison.Ordinal)).ToList();
        if (matches.Count == 0)
        {
            matches = diff.Where(f => string.Equals(f.Path, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (matches.Count == 0)
        {
            matches = diff.Where(f => ReviewPaths.EndsWithSegments(f.Path, wanted)).ToList();
        }
        if (matches.Count != 1)
        {
            var reason = matches.Count == 0 ? "is not a changed file" : "matches several changed files; give the full path";
            return Task.FromResult(ToolOutput.Error($"`{path}` {reason}"));
        }
        var file = matches[0];
        if (file.Binary)
        {
            return Task.FromResult(ToolOutput.Ok($"{file.Path}: binary file, no text diff"));
        }
        var lines = file.Patch.Split('\n');
        if (start > lines.Length)
        {
            return Task.FromResult(ToolOutput.Error($"start_line {start} is past the end ({lines.Length} lines)"));
        }
        var page = new StringBuilder();
        var next = start - 1;
        var bytes = 0;
        while (next < lines.Length && (bytes == 0 || bytes + Encoding.UTF8.GetByteCount(lines[next]) + 1 <= PageBytes))
        {
            bytes += Encoding.UTF8.GetByteCount(lines[next]) + 1;
            page.Append(lines[next]).Append('\n');
            next++;
        }
        if (next < lines.Length)
        {
            page.Append(CultureInfo.InvariantCulture, $"[more: call diff_file with start_line {next + 1}; {lines.Length} lines in all]\n");
        }
        return Task.FromResult(ToolOutput.Ok(page.ToString()));
    }
}
