namespace Kodemancer.Core.Permissions;

/// <summary>Why a proposed allowlist pattern is refused: a stable code and the program it names.</summary>
public sealed record ProposedCommandRefusal(string Code, string Pattern, string Program)
{
    /// <summary>The classifier's own reason, for <see cref="ProposedCommandCodes.Excluded"/>.</summary>
    public string? Detail { get; init; }
}

/// <summary>Stable codes of <see cref="ProposedCommands"/>.</summary>
public static class ProposedCommandCodes
{
    /// <summary>A wildcard in the program itself (<c>*</c>, <c>py*</c>): any program at all.</summary>
    public const string AnyProgram = "command_any_program";

    /// <summary>A wrapper, interpreter or code runner with a wildcard (<c>bash *</c>, <c>npm exec *</c>): any code.</summary>
    public const string RunsAnyCode = "command_runs_any_code";

    /// <summary>A privilege program anywhere in the pattern.</summary>
    public const string Privilege = "command_privilege";

    /// <summary>A package, build or version-control tool whose subcommand is a wildcard (<c>npm *</c>, <c>git *</c>).</summary>
    public const string AnySubcommand = "command_any_subcommand";

    /// <summary>A program that deletes files or erases disks (<c>rm</c>, <c>del</c>, <c>format</c>).</summary>
    public const string Deletes = "command_deletes";

    /// <summary>A program that reaches the network (<c>curl</c>, <c>ssh</c>).</summary>
    public const string Network = "command_network";

    /// <summary>A deploy, infrastructure or cloud tool told to deploy, apply or delete (<c>terraform apply</c>, <c>kubectl delete *</c>).</summary>
    public const string Deploys = "command_deploys";

    /// <summary>The fixed words already hit the classifier's exclusions (publish, push, global install...).</summary>
    public const string Excluded = "command_excluded";
}

/// <summary>
/// M3-23 review F-01: the one check for an allowlist pattern proposed by the project analysis, used where the analysis writes
/// it (<c>write_profile</c>) and where the person saves it (the summary page's Looks right), so a profile committed by someone
/// else meets the same rule. An allowlisted command runs without asking in Guided mode, before the dangerous-command classifier
/// (LTP-074), so the pattern itself must not cover anything that classifier would stop: a pattern is refused when its program
/// is a wildcard, a wrapper or interpreter takes a wildcard (LTP-072), a privilege program is named (LTP-058), the subcommand
/// of a tool that decides by subcommand is a wildcard, its program deletes or reaches the network, or its fixed words are
/// already an exclusion (<see cref="DangerClassifier.Exclusion"/>, LTP-081). Pure and text-level.
/// </summary>
public static class ProposedCommands
{
    /// <summary>Tools whose subcommand decides what runs, beyond the package tools (<see cref="DangerClassifier.PackageCliNames"/>).</summary>
    private static readonly HashSet<string> SubcommandTools = new(StringComparer.Ordinal)
    {
        "git", "go", "winget", "choco", "scoop", "reg", "docker", "podman", "kubectl", "helm", "gh", "az", "aws", "gcloud", "terraform",
    };

    /// <summary>Subcommands that run a package or code fetched or named at run time.</summary>
    private static readonly HashSet<string> CodeRunners = new(StringComparer.Ordinal) { "exec", "dlx", "x", "run", "script", "tool" };

    /// <summary>
    /// Round 2: deploy, infrastructure and cloud tools. A fixed word in <see cref="ChangeWords"/> (or a <c>delete-…</c>,
    /// <c>…:destroy</c> form) changes something outside the project, exact or with a wildcard; with a wildcard the subcommand
    /// must be written out (<see cref="Check"/>).
    /// </summary>
    private static readonly HashSet<string> DeployTools = new(StringComparer.Ordinal)
    {
        "firebase", "vercel", "netlify", "terraform", "tofu", "pulumi", "kubectl", "helm", "aws", "az", "gcloud", "gsutil", "docker",
        "podman", "heroku", "fly", "flyctl", "wrangler", "serverless", "sls", "cdk", "gh", "eb", "doctl", "railway",
    };

    private static readonly HashSet<string> ChangeWords = new(StringComparer.Ordinal)
    {
        "deploy", "destroy", "delete", "rm", "rmi", "remove", "uninstall", "apply", "terminate", "prune", "push", "publish", "login",
        "drain", "scale", "rollback", "release", "merge", "import", "taint", "replace", "patch", "exec", "create", "upgrade",
        "install", "set", "put", "cp", "mv", "sync", "invoke",
    };

    /// <summary>The tools that deploy when run with no subcommand at all.</summary>
    private static readonly HashSet<string> DeployBare = new(StringComparer.Ordinal) { "vercel", "netlify", "fly", "railway" };

    /// <summary>Subcommands that hand the rest of the line to another subcommand (a workspace, a filter).</summary>
    private static readonly HashSet<string> PassThrough = new(StringComparer.Ordinal) { "workspace", "workspaces", "recursive", "filter" };

    /// <summary>Subcommands that fetch and install packages, whose install scripts run.</summary>
    private static readonly HashSet<string> Installers = new(StringComparer.Ordinal) { "install", "i", "add", "update", "upgrade", "get" };

    private static readonly HashSet<string> Destructive = new(StringComparer.Ordinal)
    {
        "remove-item", "shred", "unlink", "srm", "wipe", "mkfs", "dd", "format", "diskpart", "shutdown", "reboot", "halt", "poweroff",
        "bcdedit", "vssadmin", "cipher", "clear-content", "clear-disk", "format-volume",
    };

    private static readonly HashSet<string> NetworkPrograms = new(StringComparer.Ordinal)
    {
        "curl", "wget", "invoke-webrequest", "iwr", "invoke-restmethod", "irm", "ssh", "scp", "sftp", "ftp", "tftp", "rsync", "nc",
        "ncat", "netcat", "telnet", "socat", "bitsadmin", "start-bitstransfer", "certutil", "aria2c", "httpie", "http", "xh",
    };

    /// <summary>The refusal for <paramref name="pattern"/>, or null when it may be offered (and saved).</summary>
    public static ProposedCommandRefusal? Check(string? pattern)
    {
        var text = GlobPattern.NormalizeWhitespace(pattern);
        if (text.Length == 0)
            return null;
        var tokens = text.Split(' ');
        var program = CommandShape.ProgramKey(tokens[0]);
        var wild = text.Contains('*', StringComparison.Ordinal);
        ProposedCommandRefusal Refuse(string code, string? detail = null) => new(code, text, program) { Detail = detail };
        if (tokens[0].Contains('*', StringComparison.Ordinal))
            return Refuse(ProposedCommandCodes.AnyProgram);
        if (tokens.Any(t => CommandLists.IsPrivilegeProgram(CommandShape.PlainName(t))))
            return Refuse(ProposedCommandCodes.Privilege);
        if (Destructive.Contains(program))
            return Refuse(ProposedCommandCodes.Deletes);
        if (NetworkPrograms.Contains(program))
            return Refuse(ProposedCommandCodes.Network);
        if (DeployTools.Contains(program) && ChangesOutside(program, tokens))
            return Refuse(ProposedCommandCodes.Deploys);
        // The fixed words, a wildcard's own characters removed: `npm publish*` still names publish.
        var fixedTokens = tokens.Select(t => t.Replace("*", "", StringComparison.Ordinal)).Where(t => t.Length > 0).ToList();
        if (DangerClassifier.Exclusion(fixedTokens) is { } reason)
            return Refuse(ProposedCommandCodes.Excluded, reason);
        if (!wild)
            return null; // an exact command the project names: what it runs is the project's own (tests, build)
        if (CommandLists.IsWrapperOrInterpreter(program) || CommandLists.IsWrapperCommand(fixedTokens))
            return Refuse(ProposedCommandCodes.RunsAnyCode);
        if (DangerClassifier.PackageCliNames.Contains(program) || SubcommandTools.Contains(program) || DeployTools.Contains(program))
        {
            // The subcommand comes right after the program, written out in full: a leading option may take a value
            // (`npm -w api *`, `pnpm --filter x *`) and would leave the wildcard in the subcommand's place.
            if (tokens.Length < 2 || tokens[1].Contains('*', StringComparison.Ordinal) || tokens[1].StartsWith('-'))
                return Refuse(ProposedCommandCodes.AnySubcommand);
            var sub = tokens[1].ToLowerInvariant();
            if (PassThrough.Contains(sub))
                return Refuse(ProposedCommandCodes.AnySubcommand); // `yarn workspace api *` names the subcommand in the wildcard
            if (CodeRunners.Contains(sub) && !IsProjectScript(program, sub))
                return Refuse(ProposedCommandCodes.RunsAnyCode);
            if (Installers.Contains(sub) && (DangerClassifier.PackageCliNames.Contains(program) || program == "go"))
                return Refuse(ProposedCommandCodes.RunsAnyCode); // `npm install *`: any package, and its install scripts
        }
        return null;
    }

    /// <summary>The patterns that pass <see cref="Check"/>, and the refusals of the others, in order, without duplicates.</summary>
    public static (IReadOnlyList<string> Offered, IReadOnlyList<ProposedCommandRefusal> Refused) Split(IEnumerable<string> patterns)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        var offered = new List<string>();
        var refused = new List<ProposedCommandRefusal>();
        foreach (var pattern in patterns.Select(GlobPattern.NormalizeWhitespace).Where(p => p.Length > 0).Distinct(StringComparer.Ordinal))
        {
            if (Check(pattern) is { } refusal)
                refused.Add(refusal);
            else
                offered.Add(pattern);
        }
        return (offered, refused);
    }

    /// <summary>A deploy tool's fixed words name a change outside the project, or it deploys with no subcommand.</summary>
    private static bool ChangesOutside(string program, string[] tokens)
    {
        var words = tokens.Skip(1).Where(t => !t.StartsWith('-')).Select(t => t.Replace("*", "", StringComparison.Ordinal).ToLowerInvariant())
            .Where(t => t.Length > 0).ToList();
        if (words.Count == 0)
            return DeployBare.Contains(program);
        if (program is "pulumi" or "railway" && words[0] == "up")
            return true; // their deploy verb; `docker compose up` (a local service for the tests) stays allowed
        return words.Any(w => ChangeWords.Contains(w) || ChangeWords.Contains(w[(w.LastIndexOf(':') + 1)..])
            || w.StartsWith("delete-", StringComparison.Ordinal) || w.StartsWith("terminate-", StringComparison.Ordinal)
            || w.StartsWith("remove-", StringComparison.Ordinal) || w.StartsWith("put-", StringComparison.Ordinal));
    }

    /// <summary><c>npm run *</c>, <c>yarn run *</c>, <c>pnpm run *</c>: the scripts the project's own manifest defines.</summary>
    private static bool IsProjectScript(string program, string sub) =>
        program is "npm" or "pnpm" or "yarn" && string.Equals(sub, "run", StringComparison.OrdinalIgnoreCase);
}
