using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Core.Tools;

/// <summary>
/// Name-to-tool map. Parses arguments, turns failures into error data (LTP-008), enforces the
/// read-only capability at execution (LTP-039) and caps each result (LTP-050, LTP-031/032).
/// </summary>
public sealed class ToolRegistry
{
    private readonly Dictionary<string, ITool> _tools;
    private readonly bool _readOnly;
    private readonly IReadOnlySet<string>? _permitted;

    public ToolRegistry(IEnumerable<ITool> tools)
        : this(tools.ToDictionary(t => t.Name, StringComparer.Ordinal), readOnly: false)
    {
    }

    private ToolRegistry(Dictionary<string, ITool> tools, bool readOnly, IReadOnlySet<string>? permitted = null)
    {
        _tools = tools;
        _readOnly = readOnly;
        _permitted = permitted;
    }

    /// <summary>Per-result cap before the loop's spill (LTP-031). The loop may replace this cut with a spill.</summary>
    public int PerResultCapBytes { get; init; } = OutputCap.PerResultCapBytes;

    /// <summary>Definitions offered to the model; a read-only view offers only read-only tools (LTP-039).</summary>
    public IReadOnlyList<ToolDefinition> Definitions =>
        _tools.Values.Where(Allowed).Select(t => t.Definition).ToList();

    /// <summary>A view for read-only roles: write tools are hidden and refused with "not permitted" (LTP-039).</summary>
    public ToolRegistry ReadOnlyView() =>
        new(_tools, readOnly: true, _permitted) { PerResultCapBytes = PerResultCapBytes, OnUnexpectedError = OnUnexpectedError };

    /// <summary>
    /// LTP-039: a view limited to the role's tool list; the Reviewer view is also read-only. Tools
    /// outside the list are hidden from the model and refused with "not permitted" at execution.
    /// </summary>
    public ToolRegistry ForRole(AgentRole role) =>
        new(_tools, readOnly: _readOnly || role == AgentRole.Reviewer, RoleToolMatrix.ToolsFor(role))
        {
            PerResultCapBytes = PerResultCapBytes, OnUnexpectedError = OnUnexpectedError,
        };

    /// <summary>
    /// A copy with another per-result cap. The agent loop raises it to the LTP-050 generic cap when it
    /// stores outputs, so its spill (LTP-031..LTP-033) sees the whole result before cutting it.
    /// </summary>
    public ToolRegistry WithResultCap(int bytes) =>
        new(_tools, _readOnly, _permitted) { PerResultCapBytes = bytes, OnUnexpectedError = OnUnexpectedError };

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

    private bool Allowed(ITool tool) => (!_readOnly || tool.IsReadOnly) && (_permitted is null || _permitted.Contains(tool.Name));
}
