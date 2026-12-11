using Kodemancer.Core;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Catalog;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Catalog;

namespace Kodemancer.Cli;

/// <summary>Entry point: parses the command line and dispatches. Every expected failure is an exit code, not an exception.</summary>
public static class CliApp
{
    public const string Usage =
        """
        Usage:
          kodemancer run "<task>" --repo <path> [--tier deep|standard|fast] [--mode ask|allowlist|full-auto]
                                  [--max-usd N] [--max-steps N] [--config <file>] [--proof "<command>"]...
          kodemancer eval [--tier ...] [--scenario <id>] [--scenarios-dir <dir>] [--max-steps N] [--config <file>]
                          [--loop-off <extra>]...
          kodemancer models [--provider <id>]
          kodemancer config check [--test-keys] [--config <file>]
          kodemancer catalog refresh [--accept-smaller]
          kodemancer key set <connection> | key list | key remove <connection>   [--config <file>]
          kodemancer plan <spec> ["<request>"] --repo <path> [--answer <question>=<option>]... [--decide] [--restart] [--plan-review]
                          [--autonomy guided|autonomous] [--max-usd N] [--config <file>]
          kodemancer approve <spec> --repo <path>
          kodemancer deliver <spec> --repo <path> [--autonomy ...] [--mode ...] [--max-usd N] [--final-verification] [--config <file>]
          kodemancer status <spec> --repo <path> | report <spec> --repo <path> | receipt <spec> <task> --repo <path>
          kodemancer unblock <spec> <task> --option <id> [--note "<text>"] [--paths a,b] --repo <path>
          kodemancer accept <spec> <task> [--note "<text>"] --repo <path>
          kodemancer setup-done <spec> <task> [--repo <path>]
          kodemancer --help | --version

        Config: JSON (see docs/config.sample.json). Default location: Windows %APPDATA%\Kodemancer\config.json,
        else $XDG_CONFIG_HOME/kodemancer/config.json or ~/.config/kodemancer/config.json. A config inside the
        target repository is refused. Keys are never in the file: they live only in Windows Credential Manager.
        key set <connection>: asks for the key with hidden input (a redirected stdin gives one line) and stores it as
        the generic credential Kodemancer/<connection>; key list: each connection's target and set/missing (never
        values); key remove <connection>: deletes it. A connection needs no keyRef (default credman:Kodemancer/<id>);
        keyRef "none" marks a keyless local server; an explicit credman:TARGET is read as written.
        Model catalog (prices and limits): models.dev, fetched with one GET of https://models.dev/api.json (no keys) and kept at
        %LOCALAPPDATA%\Kodemancer\catalog.json or ~/.local/share/kodemancer/catalog.json; refreshed when older than 24 h and at
        once when a configured model is not in it; offline, the copy (else the embedded snapshot) is used, and after a
        failed fetch the automatic refresh waits up to 1 h. `catalog refresh`
        forces a fetch (--accept-smaller: take a document with far fewer models than the copy, refused otherwise as
        catalog_suspicious). A model with no price found counts as $0, and the CLI says so (price_unknown).
        Session logs (JSONL, secrets redacted): %LOCALAPPDATA%\Kodemancer\sessions or ~/.local/share/kodemancer/sessions.
        run --proof "<command>" (repeatable): the run's proof commands; each exact command runs without a prompt.
        setup-done: after you ran a task's host setup commands, refreshes the environment from the registry, runs the
        request's verify command (never elevated) and, when it passes, resumes the same attempt; nothing is counted.
        Progress goes to stderr; the final answer goes to stdout. Ctrl+C stops the run.
        eval: scenarios declare the tools they need and how to find them; a scenario whose tool is not found is
        skipped, naming the tool and the probes tried. The summary is "P passed, F failed, S skipped"; a run where no scenario passed exits 9.
        eval --loop-off <extra> (repeatable) switches a Nants-only loop extra off for the run, to measure it:
        alternation, explore-streak, late-stall, reread-cache, final-check, reminder. The summary names the extras that were off.
        Delivery: `plan` writes .kodemancer/specs/<spec>/ (questions exit 11; answer with --answer or --decide on the next
        `plan`). `approve` commits the plan to kodemancer/<spec> and records each task file's hash. `deliver` reconciles
        with Git, then runs the tasks one at a time; running it again resumes. `status` lists each waiting task's
        options; `unblock` applies one (`confirm_final_fix`/`complete_with_failure` answer a proposed final-fix task);
        `accept` = `unblock --option accept` (a delivery waiting for your OK). A final check that fails or cannot run never moves your
        branch: the work stays on kodemancer/<spec> and `deliver` prints the command to bring it in by hand. `receipt` and `report` read the committed receipts, the state
        and the spend log. --plan-review and --final-verification are off by default. Session logs per task:
        .kodemancer/logs/<spec>/<task>/ (git-ignored, secrets redacted).
        """;

    public static async Task<int> RunAsync(IReadOnlyList<string> args, CliHost host, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(host);
        var parsed = CliArgsParser.Parse(args);
        if (!parsed.TryGetValue(out var cli))
        {
            host.Err.WriteLine("error: " + parsed.Error);
            host.Err.WriteLine("Run `kodemancer --help` for usage.");
            return ExitCodes.Usage;
        }
        foreach (var warning in cli.Warnings)
            host.Err.WriteLine("warning: " + warning);
        try
        {
            return cli.Command switch
            {
                CliCommand.Help => Help(host),
                CliCommand.Version => Version(host),
                CliCommand.Run => await RunCommand.ExecuteAsync(cli, host, ct).ConfigureAwait(false),
                CliCommand.Eval => await EvalCommand.ExecuteAsync(cli, host, ct).ConfigureAwait(false),
                CliCommand.Models => await ModelsCommand.ExecuteAsync(cli, host, ct).ConfigureAwait(false),
                CliCommand.ConfigCheck => await ConfigCheckCommand.ExecuteAsync(cli, host, ct).ConfigureAwait(false),
                CliCommand.CatalogRefresh => await CatalogCommand.RefreshAsync(cli, host, ct).ConfigureAwait(false),
                CliCommand.KeySet => KeyCommand.Set(cli, host),
                CliCommand.KeyList => KeyCommand.List(cli, host),
                CliCommand.KeyRemove => KeyCommand.Remove(cli, host),
                CliCommand.Plan => await PlanCommand.ExecuteAsync(cli, host, ct).ConfigureAwait(false),
                CliCommand.Approve => DeliveryCommands.Approve(cli, host),
                CliCommand.Deliver => await DeliverCommand.ExecuteAsync(cli, host, ct).ConfigureAwait(false),
                CliCommand.Status => DeliveryCommands.Status(cli, host),
                CliCommand.Unblock or CliCommand.Accept => DeliverCommand.Unblock(cli, host),
                CliCommand.Receipt => DeliveryCommands.Receipt(cli, host),
                CliCommand.Report => DeliveryCommands.Report(cli, host),
                CliCommand.SetupDone => await SetupDoneCommand.ExecuteAsync(cli, host, ct).ConfigureAwait(false),
                _ => ExitCodes.Usage,
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            host.Err.WriteLine("cancelled");
            return ExitCodes.Cancelled;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            host.Err.WriteLine($"internal error: {e.GetType().Name}: {Kodemancer.Core.Permissions.SecretRedactor.Redact(e.Message)}");
            return ExitCodes.Internal;
        }
    }

    private static int Help(CliHost host)
    {
        host.Out.WriteLine(ProductInfo.Banner);
        host.Out.WriteLine();
        host.Out.WriteLine(Usage);
        host.Out.WriteLine(ExitCodes.Table);
        return ExitCodes.Done;
    }

    private static int Version(CliHost host)
    {
        host.Out.WriteLine(ProductInfo.Banner);
        return ExitCodes.Done;
    }

    /// <summary>
    /// M3-27: the catalog in force: the local copy of models.dev, refreshed when older than 24 h and fetched at once when a
    /// model of <paramref name="config"/> is not in it; else the embedded snapshot. A failed fetch never stops the command:
    /// it is one warning on stderr naming the code and the catalog used instead. With <paramref name="spendCap"/> (commands
    /// that spend under a cap: <c>deliver</c> and <c>plan</c> always, as Autonomous caps at the consent's limit even without
    /// <c>--max-usd</c>), each configured model priced from the unverified snapshot fallback is named (review F-03, F-04).
    /// </summary>
    internal static async Task<ModelCatalog> CatalogAsync(CliHost host, ModelConfig? config, CancellationToken ct, bool spendCap = false)
    {
        var service = CatalogService.For(host.Context);
        var refreshed = await service.EnsureFreshAsync(ct).ConfigureAwait(false);
        if (config is not null && !refreshed.Fetched && refreshed.Error is null)
            refreshed = await service.EnsureConfiguredAsync(config, ct).ConfigureAwait(false);
        var catalog = service.Current;
        var described = PriceNotes.Describe(catalog.Provenance, host.Time.GetUtcNow());
        if (refreshed.Error == "catalog_save_failed")
            host.Err.WriteLine($"warning: the fresh model catalog is in use but could not be saved (catalog_save_failed); the next command fetches it again");
        else if (refreshed.Error is { } code && code != "catalog_no_data_folder")
            host.Err.WriteLine($"warning: the model catalog could not be refreshed ({code}); using {described}"
                + (refreshed.BackedOff ? $"; the automatic refresh waits up to {CatalogService.FailureBackoff.TotalHours:0} h after a failure (`kodemancer catalog refresh` tries now)" : ""));
        if (catalog.Models.Count == 0)
            host.Err.WriteLine("warning: the model catalog could not be loaded; limits and prices are unknown");
        else if (IsUnverified(catalog))
            host.Err.WriteLine("warning: the model catalog snapshot is unverified: " + catalog.Source);
        if (spendCap && config is not null)
            WarnUnverifiedFallbacks(host, config, catalog);
        return catalog;
    }

    /// <summary>
    /// M3-27 review F-03: one <c>price_unverified</c> line per configured model whose entry is a fallback from the unverified
    /// snapshot (models.dev no longer lists it), as the live catalog itself is not unverified and its warning does not show.
    /// </summary>
    internal static void WarnUnverifiedFallbacks(CliHost host, ModelConfig config, ModelCatalog catalog)
    {
        var bound = config.Tiers.Values
            .Select(b => (Connection: config.Connection(b.Connection), b.Model))
            .Where(x => x.Connection is not null)
            .Select(x => (x.Connection!.Id, Provider: TierResolver.CatalogProvider(x.Connection), x.Model)).Distinct();
        foreach (var (connection, provider, model) in bound)
            if (provider is not null && catalog.Find(provider, model) is { } entry && catalog.IsFallback(entry) && catalog.IsUnverified(entry))
                host.Err.WriteLine("warning: " + PriceNotes.UnverifiedFallback(model, connection));
    }

    /// <summary>The config of a command, when it loads (catalog lookups only; the command reports its own errors).</summary>
    internal static ModelConfig? ConfigOrNull(CliHost host, string? path, string? repo) =>
        ConfigFile.Load(host.Context, path, repo).TryGetValue(out var file) ? file.Config : null;

    internal static bool IsUnverified(ModelCatalog catalog) => ModelCatalog.IsUnverifiedSource(catalog.Source);

    /// <summary>A plain-language message for a config or binding error (names only, never a key).</summary>
    public static string Describe(BindingError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var s = error.Subject;
        return error.Code switch
        {
            "credman_unsupported" or "credman_missing" or "credman_failed" => "missing key: " + KeyResolver.Describe(error),
            "key_env_removed" => $"key_env_removed: connection {s} uses an env: keyRef, which is no longer supported (keys live only in Windows Credential Manager); remove its keyRef and run `kodemancer key set {s}`",
            "key_unavailable" => $"missing key: the key of connection {s} cannot be read (run `kodemancer config check`)",
            "config_not_found" => $"no config file at {s} (pass --config <file> or create it; see docs/config.sample.json)",
            "config_in_repo" => $"refusing the config file {s}: it is inside the target repository, and keys must never live in the repo",
            "config_location_unknown" => "cannot find the default config location (APPDATA / XDG_CONFIG_HOME / HOME not set); pass --config",
            "config_unreadable" => $"cannot read the config file {s}",
            "pricing_unknown" => $"pricing_unknown: --max-usd needs prices, and the catalog lists none for model {s}",
            "lab_unknown" => $"lab_unknown: the lab of connection {s} is unknown, so cross-lab review cannot be checked; set \"lab\" on the connection",
            "review_same_lab" => $"review_same_lab: no review tier has a lab different from the executor's ({s})",
            "lab_invalid" => $"lab_invalid: connection {s} has a lab outside the known set",
            "invalid_connection_id" => $"invalid_connection_id: connection id {Printable(s)} cannot name a Windows Credential Manager target (control characters, or longer than {ModelConfigLoader.MaxTargetChars - ModelConfigLoader.DefaultTarget(string.Empty).Length} characters); rename the connection",
            "invalid_key_ref" => $"invalid_key_ref: connection {s} must omit keyRef (default credman:Kodemancer/{s}), or use credman:TARGET or none",
            "tier_unbound" => $"tier_unbound: tier {s} is not configured",
            _ => s is null ? $"config error: {error.Code}" : $"config error: {error.Code} ({s})",
        };
    }

    /// <summary>An id fit for one terminal line: control characters escaped, long ids cut.</summary>
    private static string Printable(string? id)
    {
        var text = string.Concat((id ?? string.Empty).Select(ch => char.IsControl(ch) ? $"\\u{(int)ch:x4}" : ch.ToString()));
        return text.Length > 64 ? text[..64] + "..." : text;
    }
}
