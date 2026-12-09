using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tools;

/// <summary>
/// Name-to-tool map. Parses arguments, turns failures into error data (LTP-008), enforces the
/// read-only capability at execution (LTP-039) and caps each result (LTP-050, LTP-031/032).
/// </summary>
public sealed class ToolRegistry
{
    private readonly Dictionary<string, ITool> _tools;
    private readonly bool _readOnly;

    public ToolRegistry(IEnumerable<ITool> tools)
        : this(tools.ToDictionary(t => t.Name, StringComparer.Ordinal), readOnly: false)
    {
    }

    private ToolRegistry(Dictionary<string, ITool> tools, bool readOnly)
    {
        _tools = tools;
        _readOnly = readOnly;
    }

    /// <summary>Per-result cap before the loop's spill (LTP-031). The loop may replace this cut with a spill.</summary>
    public int PerResultCapBytes { get; init; } = OutputCap.PerResultCapBytes;

    /// <summary>Definitions offered to the model; a read-only view offers only read-only tools (LTP-039).</summary>
    public IReadOnlyList<ToolDefinition> Definitions =>
        _tools.Values.Where(Allowed).Select(t => t.Definition).ToList();

    /// <summary>A view for read-only roles: write tools are hidden and refused with "not permitted" (LTP-039).</summary>
    public ToolRegistry ReadOnlyView() =>
        new(_tools, readOnly: true) { PerResultCapBytes = PerResultCapBytes, OnUnexpectedError = OnUnexpectedError };

    /// <summary>Called once per unexpected tool exception before it becomes an error result (LTP-008).</summary>
    public Action<string, Exception> OnUnexpectedError { get; init; } =
        (tool, ex) => Trace.TraceError($"tool `{tool}` failed unexpectedly: {ex}");

    public bool TryGet(string name, out ITool? tool) => _tools.TryGetValue(name, out tool);

    public async Task<ToolOutput> ExecuteAsync(string name, string argumentsJson, ToolContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (!_tools.TryGetValue(name, out var tool))
        {
            return ToolOutput.Error($"unknown tool `{name}`");
        }
        if (!Allowed(tool))
        {
            return ToolOutput.Error($"tool `{name}` is not permitted");
        }
        var json = string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson;
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            return ToolOutput.Error("invalid arguments (JSON): " + ex.Message);
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return ToolOutput.Error("invalid arguments (JSON): expected an object");
            }
            ToolOutput output;
            try
            {
                output = await tool.ExecuteAsync(doc.RootElement, ctx, ct).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                output = ToolOutput.Error(ex.Message);
            }
            catch (UnauthorizedAccessException ex)
            {
                output = ToolOutput.Error(ex.Message);
            }
            catch (RegexMatchTimeoutException)
            {
                output = ToolOutput.Error("the pattern took too long to match; simplify it");
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // LTP-008: an unexpected tool failure is error data, logged once; only a cancellation
                // of this call's token propagates.
                OnUnexpectedError(name, ex);
                output = ToolOutput.Error($"tool `{name}` failed unexpectedly ({ex.GetType().Name}): {ex.Message}");
            }
            // LTP-031/032 head+tail cut; it never exceeds the LTP-050 cap, and cutting head-only first would drop the tail.
            var capped = OutputCap.HeadTail(output.Content, Math.Min(PerResultCapBytes, OutputCap.GenericCapBytes));
            return output with { Content = capped };
        }
    }

    private bool Allowed(ITool tool) => !_readOnly || tool.IsReadOnly;
}
