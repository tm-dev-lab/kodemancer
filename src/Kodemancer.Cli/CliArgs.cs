using System.Globalization;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery.Plan;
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
    CatalogRefresh,
    KeySet,
    KeyList,
    KeyRemove,
    Plan,
    Approve,
    Deliver,
    Status,
    Unblock,
    Accept,
    Receipt,
    Report,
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

    /// <summary><c>setup-done</c> and the delivery commands: the spec and task ids.</summary>
    public string? SpecId { get; init; }

    public string? TaskId { get; init; }

    /// <summary><c>run --proof</c>, repeatable: the run's proof commands (BLUEPRINT principle 9, LTP-074 a).</summary>
    public IReadOnlyList<string> Proof { get; init; } = [];

    /// <summary><c>eval --loop-off</c>, repeatable (M1-17, Q6): the Nants-only loop extras switched off for the run.</summary>
    public LoopExtras LoopExtras { get; init; } = LoopExtras.AllOn;

    // M2-13 delivery commands (with SpecId and TaskId above).
    /// <summary>BLUEPRINT §4.1; null keeps Guided.</summary>
    public AutonomyMode? Autonomy { get; init; }

    /// <summary>Plain warnings about the arguments, printed before the command runs (M3-37: <c>--autonomy supervised</c>).</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public string? Option { get; init; }

    public string? Note { get; init; }

    /// <summary>M3-34 review F-01: <c>unblock --option allow_files --paths a,b</c>: grant only if the request still names these paths.</summary>
    public string? Paths { get; init; }

    /// <summary><c>plan --answer &lt;question&gt;=&lt;option&gt;</c>, repeatable (RPL-033).</summary>
    public IReadOnlyList<string> Answers { get; init; } = [];

    /// <summary>
    /// Value-less switches: <c>--decide</c>, <c>--plan-review</c> (M2-17), <c>--final-verification</c> (M2-18), <c>plan --restart</c> and
    /// <c>config check --test-keys</c> (M3-25) and <c>catalog refresh --accept-smaller</c> (M3-27); all off by default.
    /// </summary>
    public IReadOnlySet<string> Flags { get; init; } = new HashSet<string>();
}

/// <summary>A small hand-written parser (no dependency): <c>--name value</c> or <c>--name=value</c>.</summary>
public static class CliArgsParser
{
    private static readonly Dictionary<CliCommand, string[]> Allowed = new()
    {
        [CliCommand.Run] = ["--repo", "--proof", "--tier", "--mode", "--max-usd", "--max-steps", "--config"],
        [CliCommand.Eval] = ["--tier", "--scenario", "--scenarios-dir", "--max-steps", "--config", "--loop-off"],
        [CliCommand.Models] = ["--provider"],
        [CliCommand.ConfigCheck] = ["--config", "--test-keys"],
        [CliCommand.CatalogRefresh] = ["--accept-smaller"],
        [CliCommand.KeySet] = ["--config"],
        [CliCommand.KeyList] = ["--config"],
        [CliCommand.KeyRemove] = ["--config"],
        [CliCommand.SetupDone] = ["--repo"],
        [CliCommand.Plan] = ["--repo", "--config", "--answer", "--decide", "--plan-review", "--restart", "--autonomy", "--max-usd"],
        [CliCommand.Approve] = ["--repo"],
        [CliCommand.Deliver] = ["--repo", "--config", "--autonomy", "--mode", "--max-usd", "--final-verification"],
        [CliCommand.Status] = ["--repo"],
        [CliCommand.Unblock] = ["--repo", "--option", "--note", "--paths"],
        [CliCommand.Accept] = ["--repo", "--note"],
        [CliCommand.Receipt] = ["--repo"],
        [CliCommand.Report] = ["--repo"],
    };

    private static readonly string[] Switches = ["--decide", "--plan-review", "--restart", "--final-verification", "--test-keys", "--accept-smaller"];

    private static readonly Dictionary<string, CliCommand> DeliveryVerbs = new(StringComparer.Ordinal)
    {
        ["plan"] = CliCommand.Plan,
        ["approve"] = CliCommand.Approve,
        ["deliver"] = CliCommand.Deliver,
        ["status"] = CliCommand.Status,
        ["unblock"] = CliCommand.Unblock,
        ["accept"] = CliCommand.Accept,
        ["receipt"] = CliCommand.Receipt,
        ["report"] = CliCommand.Report,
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
            case "catalog" when rest.Count > 0 && rest[0] == "refresh":
                rest.RemoveAt(0);
                command = CliCommand.CatalogRefresh;
                break;
            case "catalog":
                return Fail("expected `catalog refresh`");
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
                if (!DeliveryVerbs.TryGetValue(args[0], out command))
                {
                    return Fail($"unknown command `{args[0]}`");
                }
                break;
        }
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var positional = new List<string>();
        var proof = new List<string>();
        var extras = LoopExtras.AllOn;
        var answers = new List<string>();
        var flags = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < rest.Count; i++)
        {
            var token = rest[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                positional.Add(token);
                continue;
            }
            if (Switches.Contains(token) && Allowed[command].Contains(token))
            {
                flags.Add(token);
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
            if (name == "--answer")
            {
                answers.Add(value.Trim());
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
        return Build(command, options, positional, proof).Map(a => a with { LoopExtras = extras, Answers = answers, Flags = flags });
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
        else if (DeliveryVerbs.ContainsValue(command))
        {
            var withTask = command is CliCommand.Unblock or CliCommand.Accept or CliCommand.Receipt;
            var max = withTask || command == CliCommand.Plan ? 2 : 1;
            if (positional.Count < (withTask ? 2 : 1) || positional.Count > max || parsed.Repo is null)
            {
                var verb = DeliveryVerbs.First(p => p.Value == command).Key;
                return Fail($"`{verb}` takes <spec>{(withTask ? " <task>" : command == CliCommand.Plan ? " [\"<request>\"]" : "")} and --repo <path>");
            }
            if (command == CliCommand.Unblock && !o.ContainsKey("--option"))
            {
                return Fail("`unblock` needs --option <id> (`status` lists the options)");
            }
            parsed = parsed with
            {
                SpecId = positional[0],
                TaskId = withTask ? positional[1] : null,
                Task = command == CliCommand.Plan && positional.Count == 2 ? positional[1] : null,
                Option = command == CliCommand.Accept ? "accept" : o.GetValueOrDefault("--option"),
                Note = o.GetValueOrDefault("--note"),
                Paths = o.GetValueOrDefault("--paths"),
            };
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
        if (o.TryGetValue("--autonomy", out var autonomy))
        {
            AutonomyMode? a = autonomy.ToLowerInvariant() switch
            {
                "guided" => AutonomyMode.Guided,
                "supervised" => AutonomyMode.Guided, // M3-37: Supervised left v1; the old value runs Guided, with a warning
                "autonomous" => AutonomyMode.Autonomous,
                _ => null,
            };
            if (a is null)
            {
                return Fail("--autonomy must be guided or autonomous");
            }
            parsed = parsed with
            {
                Autonomy = a,
                Warnings = autonomy.Equals("supervised", StringComparison.OrdinalIgnoreCase)
                    ? [.. parsed.Warnings, "Supervised mode is no longer available; this runs Guided."]
                    : parsed.Warnings,
            };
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
