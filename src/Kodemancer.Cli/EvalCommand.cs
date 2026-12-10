using System.Globalization;
using Kodemancer.Core.Models;
using Kodemancer.Testing.Evals;

namespace Kodemancer.Cli;

/// <summary>
/// <c>kodemancer eval</c>: the eval set with the real loop and tools against the configured real model (the M1 exit
/// criterion is checked by running it on two providers). Scenario scripts are ignored; their checks decide.
/// Scenarios declare the tools they need as data (<see cref="ToolResolver"/>); a scenario whose tool is missing is
/// skipped, naming the tool and the probes tried. A run where no scenario passed (all skipped, or all failed) is not evidence: exit 9.
/// </summary>
public static class EvalCommand
{
    public static async Task<int> ExecuteAsync(CliArgs cli, CliHost host, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        var dir = cli.ScenariosDir is { } given ? Path.GetFullPath(given, host.CurrentDirectory) : FindScenarios(host.CurrentDirectory) ?? FindScenarios(AppContext.BaseDirectory);
        if (dir is null || !Directory.Exists(dir))
        {
            host.Err.WriteLine("error: cannot find evals/scenarios; pass --scenarios-dir <dir>");
            return ExitCodes.Usage;
        }
        var loaded = ConfigFile.Load(host, cli.Config, repo: null);
        if (!loaded.TryGetValue(out var file))
        {
            host.Err.WriteLine("error: " + CliApp.Describe(loaded.Error));
            return ExitCodes.Usage;
        }
        var scenarios = ScenarioLoader.LoadDirectory(dir, host.Tools());
        if (!scenarios.TryGetValue(out var all))
        {
            host.Err.WriteLine("error: bad scenarios: " + string.Join("; ", scenarios.Error.Problems));
            return ExitCodes.Usage;
        }
        var selected = cli.Scenario is null ? all : all.Where(s => s.Id == cli.Scenario || s.Id.StartsWith(cli.Scenario + "-", StringComparison.Ordinal)).ToList();
        if (selected.Count == 0)
        {
            host.Err.WriteLine($"error: no scenario `{cli.Scenario}` in {dir}");
            return ExitCodes.Usage;
        }
        var catalog = CliApp.Catalog(host, warn: true);
        var observer = new RunObserver(TextWriter.Null, SessionLog.Disabled);
        var binder = new ModelBinder(file.Config, catalog, host, n => host.Err.WriteLine("  notice: " + n));
        var resolved = binder.Resolve(cli.Tier);
        if (!resolved.TryGetValue(out var model))
        {
            host.Err.WriteLine("error: " + CliApp.Describe(resolved.Error));
            return ExitCodes.Usage;
        }
        IModelBackend backend = new ObservedBackend(host.BackendOverride?.Invoke(model) ?? model.Backend, observer);
        var runner = new LoopAgentRunner(cli.MaxSteps ?? 30, backend,
            // M1-17 (Q6): --loop-off switches named Nants-only extras off for this eval run.
            o => (ModelBinder.Options(model, o, null).TryGetValue(out var applied) ? applied : o with { Model = model.Model }) with { Extras = cli.LoopExtras },
            // M1-16: the configured key variables never reach an agent command, whatever their name.
            scrubVariables: KeyResolver.EnvVariables(file.Config));
        host.Err.WriteLine($"kodemancer eval: {selected.Count} scenario(s) on {model.ConnectionId}/{model.Model} ({cli.Tier})");
        foreach (var tool in selected.SelectMany(s => s.Tools).DistinctBy(t => (t.Id, t.Display, t.TriedText)))
        {
            host.Err.WriteLine(tool.Found
                ? $"  tool {tool.Id}: `{tool.Display}`"
                : $"  tool {tool.Id}: not found (tried {tool.TriedText})");
        }
        var evals = new EvalRunner(runner);
        var failed = 0;
        var passed = 0;
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var missingTools = new SortedDictionary<string, (string Tried, List<string> Scenarios)>(StringComparer.Ordinal);
        foreach (var scenario in selected)
        {
            ct.ThrowIfCancellationRequested();
            var r = await evals.RunAsync(scenario, ct).ConfigureAwait(false);
            var line = r.Status switch
            {
                EvalStatus.Skipped => $"SKIP {r.Id} ({SkipReason(scenario, runner)})",
                EvalStatus.Passed => string.Create(CultureInfo.InvariantCulture, $"PASS {r.Id} ({r.Steps} steps, {r.Usage.PromptTokens}+{r.Usage.CompletionTokens} tokens, {r.DurationMs / 1000.0:0.0}s)"),
                _ => $"FAIL {r.Id}" + (r.RunError is { } e ? $" [stop: {e}]" : string.Empty)
                    + string.Concat(r.Checks.Where(c => !c.Passed).Select(c => $"\n     check {c.Kind} {c.Target}: {c.Detail}")),
            };
            switch (r.Status)
            {
                case EvalStatus.Failed:
                    failed++;
                    break;
                case EvalStatus.Passed:
                    passed++;
                    break;
                default:
                    missing.UnionWith(scenario.Requires.Where(c => !runner.Capabilities.Contains(c)));
                    foreach (var tool in scenario.MissingTools)
                    {
                        missing.Add("tool " + tool.Id);
                        if (!missingTools.TryGetValue(tool.Id, out var entry))
                        {
                            missingTools[tool.Id] = entry = (tool.TriedText, []);
                        }
                        entry.Scenarios.Add(scenario.Id);
                    }
                    break;
            }
            host.Out.WriteLine(line);
        }
        var skipped = selected.Count - passed - failed;
        host.Out.WriteLine($"{passed} passed, {failed} failed, {skipped} skipped");
        host.Out.WriteLine(LoopExtrasLine(cli.LoopExtras));
        foreach (var (id, (tried, ids)) in missingTools)
        {
            host.Err.WriteLine($"  missing tool {id}: skipped {string.Join(", ", ids)}; tried {tried}");
        }
        if (passed == 0)
        {
            // Nothing evaluated is not a pass: the exit criterion needs scenarios that actually ran.
            host.Err.WriteLine(failed > 0
                ? "error: no scenario passed"
                : $"error: no scenario was evaluated: {skipped} skipped for missing capabilities: {string.Join(", ", missing)}");
            return ExitCodes.EvalFailed;
        }
        return failed == 0 ? ExitCodes.Done : ExitCodes.EvalFailed;
    }

    /// <summary>M1-17: which loop extras were off, so a summary is never read as the default loop by mistake.</summary>
    public static string LoopExtrasLine(Kodemancer.Core.Agents.LoopExtras extras)
    {
        ArgumentNullException.ThrowIfNull(extras);
        var off = extras.OffNames();
        return off.Count == 0 ? "loop extras: all on" : "loop extras off: " + string.Join(", ", off);
    }

    private static string SkipReason(EvalScenario scenario, LoopAgentRunner runner) => string.Join("; ",
        scenario.Requires.Where(c => !runner.Capabilities.Contains(c)).Select(c => "needs " + c)
            .Concat(scenario.MissingTools.Select(t => $"missing tool {t.Id}; tried {t.TriedText}")));

    private static string? FindScenarios(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "evals", "scenarios");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }
}
