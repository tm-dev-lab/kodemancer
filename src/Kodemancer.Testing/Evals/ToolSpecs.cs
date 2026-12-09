using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kodemancer.Testing.Evals;

/// <summary>A scenario's <c>tools</c> entry as written in JSON.</summary>
internal sealed record ToolDto(string? Id, string? Expect, List<ProbeDto?>? Probes);

/// <summary>One probe as written in JSON.</summary>
internal sealed record ProbeDto(List<string?>? Run, List<string?>? Check, string? Os);

/// <summary>Validates a scenario's <c>tools</c> block and substitutes <c>{tool:&lt;id&gt;}</c> placeholders.</summary>
internal static partial class ToolSpecs
{
    /// <summary>The specs, or problems for every malformed entry (never throws on bad data).</summary>
    public static IReadOnlyList<ToolSpec> Validate(List<ToolDto?> declared, List<string> problems)
    {
        var specs = new List<ToolSpec>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in declared)
        {
            if (tool is null || string.IsNullOrWhiteSpace(tool.Id) || !IdShape().IsMatch(tool.Id))
            {
                problems.Add($"tool id is required (letters, digits, '.', '_' or '-'): {tool?.Id}");
                continue;
            }
            var id = tool.Id;
            if (!ids.Add(id))
            {
                problems.Add($"duplicate tool id: {id}");
            }
            if (string.IsNullOrEmpty(tool.Expect))
            {
                problems.Add($"tool {id}: expect is required");
            }
            else
            {
                try
                {
                    _ = new Regex(tool.Expect, RegexOptions.CultureInvariant);
                }
                catch (ArgumentException e)
                {
                    problems.Add($"tool {id}: invalid expect pattern: {e.Message}");
                }
            }
            if (tool.Probes is not { Count: > 0 })
            {
                problems.Add($"tool {id}: probes must not be empty");
                continue;
            }
            var probes = new List<ToolProbe>();
            foreach (var probe in tool.Probes)
            {
                if (probe?.Run is not { Count: > 0 } run || run.Any(string.IsNullOrWhiteSpace))
                {
                    problems.Add($"tool {id}: each probe needs a non-empty run");
                    continue;
                }
                if (probe.Check?.Any(c => c is null) == true)
                {
                    problems.Add($"tool {id}: check arguments must be strings");
                    continue;
                }
                if (probe.Os is { } os && !ToolResolver.KnownOs.Contains(os))
                {
                    problems.Add($"tool {id}: unknown os: {os} (use {string.Join(", ", ToolResolver.KnownOs)})");
                    continue;
                }
                probes.Add(new ToolProbe(run.Select(w => w!).ToArray(), (probe.Check ?? []).Select(w => w!).ToArray(), probe.Os));
            }
            specs.Add(new ToolSpec(id, tool.Expect ?? "", probes));
        }
        return specs;
    }

    /// <summary>
    /// Replaces each placeholder with the resolved launcher, JSON-escaped so the document stays valid. A missing
    /// tool gets its first probe's launcher (the scenario is skipped anyway). An undeclared id is a problem.
    /// </summary>
    public static string Substitute(string json, IReadOnlyList<ToolResolution> resolved, ToolResolver tools,
        IReadOnlyList<ToolSpec> specs, List<string> problems) =>
        Placeholder().Replace(json, m =>
        {
            var id = m.Groups[1].Value;
            if (resolved.FirstOrDefault(r => r.Id == id) is not { } tool)
            {
                problems.Add($"unknown tool placeholder: {m.Value} (declare it in tools)");
                return m.Value;
            }
            var text = tool.Display
                ?? tools.ProbesFor(specs.First(s => s.Id == id)).Concat(specs.First(s => s.Id == id).Probes)
                    .Select(p => string.Join(' ', p.Run)).FirstOrDefault()
                ?? id;
            return JsonEncodedText.Encode(text, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString();
        });

    [GeneratedRegex(@"\{tool:([^{}""]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex IdShape();
}
