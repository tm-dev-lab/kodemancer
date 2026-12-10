using System.Globalization;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Hosting;

namespace Kodemancer.Cli;

/// <summary><c>kodemancer models</c>: the catalog, with limits, prices (USD per million tokens) and lab.</summary>
public static class ModelsCommand
{
    public static int Execute(CliArgs cli, CliHost host)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        var catalog = CliApp.Catalog(host, warn: true);
        var models = catalog.Models
            .Where(m => cli.Provider is null || string.Equals(m.Provider, cli.Provider, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.Provider, StringComparer.Ordinal).ThenBy(m => m.Id, StringComparer.Ordinal)
            .ToList();
        if (models.Count == 0)
        {
            host.Err.WriteLine(cli.Provider is null ? "the catalog is empty" : $"no models for provider `{cli.Provider}`");
            return ExitCodes.Usage;
        }
        host.Out.WriteLine($"{"PROVIDER",-12} {"MODEL",-34} {"LAB",-10} {"CONTEXT",9} {"MAX OUT",8} {"IN $/M",8} {"OUT $/M",8}");
        foreach (var m in models)
        {
            host.Out.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{m.Provider,-12} {m.Id,-34} {m.Lab ?? "?",-10} {N(m.ContextWindow),9} {N(m.MaxOutputTokens),8} {P(m.Pricing?.InputPerMTok),8} {P(m.Pricing?.OutputPerMTok),8}"));
        }
        return ExitCodes.Done;
    }

    private static string N(int? n) => n?.ToString(CultureInfo.InvariantCulture) ?? "?";

    private static string P(decimal? p) => p?.ToString("0.###", CultureInfo.InvariantCulture) ?? "?";
}

/// <summary>
/// <c>kodemancer config check</c>: validates the config, reports key availability per connection (never a key),
/// resolves every tier and the reviewer (cross-lab rule).
/// </summary>
public static class ConfigCheckCommand
{
    public static int Execute(CliArgs cli, CliHost host)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        var loaded = ConfigFile.Load(host.Context, cli.Config, repo: null);
        if (!loaded.TryGetValue(out var file))
        {
            host.Err.WriteLine("error: " + CliApp.Describe(loaded.Error));
            return ExitCodes.Usage;
        }
        var config = file.Config;
        host.Out.WriteLine("config: " + file.Path);
        var catalog = CliApp.Catalog(host, warn: true);
        var binder = new ModelBinder(config, catalog, host.Context, onNotice: null);
        var ok = true;
        host.Out.WriteLine("connections:");
        foreach (var c in config.Connections)
        {
            var problem = binder.KeyProblem(c);
            var key = c.KeyRef is null ? "no key (keyRef none)" : problem is null ? $"key available ({c.KeyRef})" : $"KEY MISSING ({c.KeyRef}): {KeyResolver.Describe(problem)}";
            ok &= problem is null;
            host.Out.WriteLine($"  {c.Id}: {c.Protocol}, {c.BaseUrl ?? "default URL"}, {key}");
        }
        host.Out.WriteLine("tiers:");
        foreach (var tier in Enum.GetValues<Tier>())
        {
            if (!config.Tiers.ContainsKey(tier))
            {
                host.Out.WriteLine($"  {Name(tier)}: not configured");
                continue;
            }
            var r = binder.Resolve(tier);
            ok &= r.IsSuccess;
            host.Out.WriteLine($"  {Name(tier)}: " + (r.TryGetValue(out var m) ? Describe(m) : "ERROR " + CliApp.Describe(r.Error)));
        }
        if (config.Tiers.ContainsKey(Tier.Standard))
        {
            var reviewer = binder.Resolver.ResolveReviewer(Tier.Standard);
            ok &= reviewer.IsSuccess;
            var rule = config.Review.RequireDifferentLab ? "different lab required" : "same lab allowed";
            host.Out.WriteLine($"reviewer (executor standard, {rule}): "
                + (reviewer.TryGetValue(out var rm) ? $"{Name(rm.Tier)} {Describe(rm)}" : "ERROR " + CliApp.Describe(reviewer.Error)));
        }
        host.Out.WriteLine(ok ? "config OK" : "config has problems");
        return ok ? ExitCodes.Done : ExitCodes.Usage;
    }

    private static string Name(Tier tier) => tier.ToString().ToLowerInvariant();

    private static string Describe(ResolvedModel m) =>
        $"{m.ConnectionId}/{m.Model}, lab {m.Lab ?? "unknown"}, effort {m.Effort?.ToString() ?? "default"}, "
        + (m.Entry is null ? "not in catalog (limits and prices unknown)" : m.Pricing is null ? "in catalog, pricing unknown" : "in catalog with prices");
}
