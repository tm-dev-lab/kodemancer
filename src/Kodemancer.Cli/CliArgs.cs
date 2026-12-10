using System.Globalization;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Cli;

public enum CliCommand
{
    Help,
    Version,
    Run,
    Eval,
    Models,
    ConfigCheck,
    KeySet,
    KeyList,
    KeyRemove,
    SetupDone,
}

/// <summary>Parsed command line. Options a command does not take are rejected by the parser.</summary>
public sealed record CliArgs(CliCommand Command)
{
    public string? Task { get; init; }

    public string? Repo { get; init; }

    public Tier Tier { get; init; } = Tier.Standard;

    /// <summary>Null keeps the mode of the project's command settings (Allowlist when there are none).</summary>
    public PermissionMode? Mode { get; init; }

    public decimal? MaxUsd { get; init; }

    public int? MaxSteps { get; init; }

    public string? Config { get; init; }

    public string? Scenario { get; init; }

    public string? ScenariosDir { get; init; }

    public string? Provider { get; init; }

    /// <summary><c>key set|remove &lt;connection&gt;</c>: the connection id.</summary>
    public string? Connection { get; init; }

    /// <summary><c>setup-done &lt;spec&gt; &lt;task&gt;</c>: the spec and task ids.</summary>
    public string? SpecId { get; init; }

    public string? TaskId { get; init; }

    /// <summary><c>run --proof</c>, repeatable: the run's proof commands (BLUEPRINT principle 9, LTP-074 a).</summary>
    public IReadOnlyList<string> Proof { get; init; } = [];

    /// <summary><c>eval --loop-off</c>, repeatable (M1-17, Q6): the Nants-only loop extras switched off for the run.</summary>
    public LoopExtras LoopExtras { get; init; } = LoopExtras.AllOn;
}

/// <summary>A small hand-written parser (no dependency): <c>--name value</c> or <c>--name=value</c>.</summary>
public static class CliArgsParser
{
    private static readonly Dictionary<CliCommand, string[]> Allowed = new()
    {
        [CliCommand.Run] = ["--repo", "--proof", "--tier", "--mode", "--max-usd", "--max-steps", "--config"],
        [CliCommand.Eval] = ["--tier", "--scenario", "--scenarios-dir", "--max-steps", "--config", "--loop-off"],
        [CliCommand.Models] = ["--provider"],
        [CliCommand.ConfigCheck] = ["--config"],
        [CliCommand.KeySet] = ["--config"],
        [CliCommand.KeyList] = ["--config"],
        [CliCommand.KeyRemove] = ["--config"],
        [CliCommand.SetupDone] = ["--repo"],
    };

    public static Result<CliArgs, string> Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0 || args[0] is "help" or "--help" or "-h" || args.Contains("--help") || args.Contains("-h"))
        {
            return new CliArgs(CliCommand.Help);
        }
        if (args[0] is "--version" or "version")
        {
            return new CliArgs(CliCommand.Version);
        }
        var rest = args.Skip(1).ToList();
        CliCommand command;
        switch (args[0])
        {
            case "run":
                command = CliCommand.Run;
                break;
            case "eval":
                command = CliCommand.Eval;
                break;
            case "setup-done":
                command = CliCommand.SetupDone;
                break;
            case "models":
                command = CliCommand.Models;
                break;
            case "config":
                if (rest.Count == 0 || rest[0] != "check")
                {
                    return Fail("expected `config check`");
                }
                rest.RemoveAt(0);
                command = CliCommand.ConfigCheck;
                break;
            case "key":
                CliCommand? sub = rest.Count == 0 ? null : rest[0] switch
                {
                    "set" => CliCommand.KeySet,
                    "list" => CliCommand.KeyList,
                    "remove" => CliCommand.KeyRemove,
                    _ => null,
                };
                if (sub is null)
                {
                    return Fail("expected `key set <connection>`, `key list` or `key remove <connection>`");
                }
                rest.RemoveAt(0);
                command = sub.Value;
                break;
            default:
                return Fail($"unknown command `{args[0]}`");
        }
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var positional = new List<string>();
        var proof = new List<string>();
        var extras = LoopExtras.AllOn;
        for (var i = 0; i < rest.Count; i++)
        {
            var token = rest[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                positional.Add(token);
                continue;
            }
            string name;
            string? value;
            var eq = token.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
            {
                name = token[..eq];
                value = token[(eq + 1)..];
            }
            else
            {
                name = token;
                value = i + 1 < rest.Count ? rest[++i] : null;
            }
            if (!Allowed[command].Contains(name))
            {
                return Fail($"unknown option `{name}` for `{args[0]}`");
            }
            if (value is null)
            {
                return Fail($"option `{name}` needs a value");
            }
            if (name == "--proof")
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    return Fail("--proof needs a command");
                }
                proof.Add(value.Trim());
                continue;
            }
            if (name == "--loop-off")
            {
                if (extras.Without(value.Trim()) is not { } off)
                {
                    return Fail($"--loop-off must be one of: {string.Join(", ", LoopExtras.Names)}");
                }
                extras = off;
                continue;
            }
            if (!options.TryAdd(name, value))
            {
                return Fail($"option `{name}` given twice");
            }
        }
        return Build(command, options, positional, proof).Map(a => a with { LoopExtras = extras });
    }

    private static Result<CliArgs, string> Build(CliCommand command, Dictionary<string, string> o, List<string> positional, List<string> proof)
    {
        var parsed = new CliArgs(command)
        {
            Repo = o.GetValueOrDefault("--repo"),
            Config = o.GetValueOrDefault("--config"),
            Scenario = o.GetValueOrDefault("--scenario"),
            ScenariosDir = o.GetValueOrDefault("--scenarios-dir"),
            Provider = o.GetValueOrDefault("--provider"),
            Proof = proof.Distinct(StringComparer.Ordinal).ToArray(),
        };
        if (command == CliCommand.Run)
        {
            if (positional.Count != 1 || string.IsNullOrWhiteSpace(positional[0]))
            {
                return Fail("`run` takes exactly one task text, quoted");
            }
            if (parsed.Repo is null)
            {
                return Fail("`run` needs --repo <path>");
            }
            parsed = parsed with { Task = positional[0] };
        }
        else if (command is CliCommand.KeySet or CliCommand.KeyRemove)
        {
            if (positional.Count != 1 || string.IsNullOrWhiteSpace(positional[0]))
            {
                return Fail("`key set` and `key remove` take exactly one connection id");
            }
            parsed = parsed with { Connection = positional[0] };
        }
        else if (command == CliCommand.SetupDone)
        {
            if (positional.Count != 2 || positional.Any(string.IsNullOrWhiteSpace))
            {
                return Fail("`setup-done` takes a spec id and a task id");
            }
            parsed = parsed with { SpecId = positional[0], TaskId = positional[1] };
        }
        else if (positional.Count > 0)
        {
            return Fail($"unexpected argument `{positional[0]}`");
        }
        if (o.TryGetValue("--tier", out var tier))
        {
            Tier? t = tier.ToLowerInvariant() switch
            {
                "deep" => Tier.Deep,
                "standard" => Tier.Standard,
                "fast" => Tier.Fast,
                _ => null,
            };
            if (t is null)
            {
                return Fail("--tier must be deep, standard or fast");
            }
            parsed = parsed with { Tier = t.Value };
        }
        if (o.TryGetValue("--mode", out var mode))
        {
            PermissionMode? m = mode.ToLowerInvariant() switch
            {
                "ask" => PermissionMode.Ask,
                "allowlist" => PermissionMode.Allowlist,
                "full-auto" or "full_auto" => PermissionMode.FullAuto,
                _ => null,
            };
            if (m is null)
            {
                return Fail("--mode must be ask, allowlist or full-auto");
            }
            parsed = parsed with { Mode = m };
        }
        if (o.TryGetValue("--max-usd", out var usd))
        {
            if (!decimal.TryParse(usd, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) || v <= 0)
            {
                return Fail("--max-usd must be a positive number (e.g. 1.50)");
            }
            parsed = parsed with { MaxUsd = v };
        }
        if (o.TryGetValue("--max-steps", out var steps))
        {
            if (!int.TryParse(steps, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n <= 0)
            {
                return Fail("--max-steps must be a positive whole number");
            }
            parsed = parsed with { MaxSteps = n };
        }
        return parsed;
    }

    private static Result<CliArgs, string> Fail(string message) => Result.Fail<CliArgs, string>(message);
}
