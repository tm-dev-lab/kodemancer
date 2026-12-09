using System.Globalization;
using System.Text;
using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tools.Files;

/// <summary>read_file (LTP-043, LTP-044). Workspace files are the user's own; no untrusted label (LTP-052 covers external content).</summary>
public sealed class ReadFileTool : ITool
{
    /// <summary>Budget for one read result, header and footer included (LTP-044).</summary>
    public const int ResultBudgetBytes = 16 * 1024;

    public string Name => "read_file";

    public bool IsReadOnly => true;

    public ToolDefinition Definition { get; } = new(
        "read_file",
        "Read a text file in the workspace. Without a range, small files come back verbatim; large files are cut at a line boundary "
        + "with a footer telling how to read the rest. With start_line/max_lines the output starts with 'lines A to B of N'. "
        + "Line endings are kept as they are.",
        ToolArgs.Schema("""
        {"type":"object","additionalProperties":false,"required":["path"],"properties":{
          "path":{"type":"string","description":"File path relative to the workspace root."},
          "start_line":{"type":"integer","minimum":1,"description":"First line to return (1-based)."},
          "max_lines":{"type":"integer","minimum":1,"description":"Maximum number of lines to return."}}}
        """));

    public Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ct.ThrowIfCancellationRequested();
        var raw = ToolArgs.Text(args, "path", required: true, out var err);
        var start = err is null ? ToolArgs.PositiveInt(args, "start_line", out err) : null;
        var max = err is null ? ToolArgs.PositiveInt(args, "max_lines", out err) : null;
        if (err is not null)
        {
            return Task.FromResult(ToolOutput.Error(err));
        }
        var resolved = ctx.Sandbox.Resolve(raw);
        if (!resolved.TryGetValue(out var p))
        {
            return Task.FromResult(ToolOutput.Error(resolved.Error));
        }
        var kindError = FileChecks.RequireRegular(p);
        if (kindError is not null)
        {
            return Task.FromResult(ToolOutput.Error(kindError));
        }
        var size = new FileInfo(p.Real).Length;
        if (size > TextFile.StreamCap)
        {
            return Task.FromResult(ToolOutput.Error($"`{p.Relative}` is larger than 64 MiB and cannot be read"));
        }
        ctx.Ledger.Record(p.Real); // LTP-045: any read, range reads included, records the stamp.
        var hasRange = start is not null || max is not null;
        if (!hasRange && size <= ResultBudgetBytes)
        {
            var text = Encoding.UTF8.GetString(TextFile.ReadAllBytes(p.Real));
            if (text.Length > 0 && text[0] == '﻿')
            {
                text = text[1..];
            }
            return Task.FromResult(ToolOutput.Ok(text.Length == 0 ? "(empty file)" : text));
        }
        return Task.FromResult(ToolOutput.Ok(ReadRange(p.Real, start ?? 1, max, hasRange, ct)));
    }

    private static string ReadRange(string path, int start, int? max, bool hasRange, CancellationToken ct)
    {
        var lastWanted = max is null ? long.MaxValue : (long)start + max.Value - 1;
        var wanted = new List<string>();
        long total = 0;
        long wantedBytes = 0;
        foreach (var line in TextFile.ReadLines(path))
        {
            total++;
            if ((total & 0xFFFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }
            // Keep only what could fit in the budget; the rest is just counted.
            if (total >= start && total <= lastWanted && wantedBytes <= ResultBudgetBytes)
            {
                wanted.Add(line);
                wantedBytes += Encoding.UTF8.GetByteCount(line);
            }
        }
        if (start > total)
        {
            return $"lines: none (start_line {start} is past the end; file has {total} lines)";
        }
        var end = Math.Min(total, lastWanted);
        var footer = $"[file has {total} lines; use start_line/max_lines to read the rest]";
        // Reserve room for the widest header and the footer first, so the footer always survives.
        var reserved = Encoding.UTF8.GetByteCount($"lines {start} to {end} of {total}\n") + Encoding.UTF8.GetByteCount(footer) + 1;
        var budget = ResultBudgetBytes - reserved;
        var body = new StringBuilder();
        var used = 0;
        var emitted = 0;
        foreach (var line in wanted)
        {
            var bytes = Encoding.UTF8.GetByteCount(line);
            if (used + bytes > budget)
            {
                if (emitted == 0)
                {
                    body.Append(CutToBytes(line, budget));
                    emitted = 1;
                }
                break;
            }
            body.Append(line);
            used += bytes;
            emitted++;
        }
        var cut = emitted < end - start + 1 || (emitted == 1 && body.Length < wanted[0].Length);
        var result = new StringBuilder();
        if (hasRange)
        {
            result.Append(CultureInfo.InvariantCulture, $"lines {start} to {start + emitted - 1} of {total}\n");
        }
        result.Append(body);
        if (cut)
        {
            if (body.Length > 0 && body[^1] != '\n')
            {
                result.Append('\n');
            }
            result.Append(footer);
        }
        return result.ToString();
    }

    private static string CutToBytes(string line, int budget)
    {
        var bytes = Encoding.UTF8.GetBytes(line);
        return Encoding.UTF8.GetString(bytes, 0, OutputCap.BackToBoundary(bytes, Math.Max(0, budget)));
    }
}
