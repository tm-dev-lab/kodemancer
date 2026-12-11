using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Delivery.Plan;

/// <summary>A coded plan check result; <see cref="TaskId"/> is null for spec-level issues.</summary>
public sealed record PlanIssue(string Code, string Detail, string? TaskId = null);

/// <summary>The deterministic plan checks (RPL-030): execution order, blocking errors, advisory warnings.</summary>
public sealed record PlanReport(IReadOnlyList<string> Order, IReadOnlyList<PlanIssue> Errors, IReadOnlyList<PlanIssue> Warnings)
{
    public bool CanApprove => Errors.Count == 0;
}

/// <summary>Stable codes of <see cref="PlanIssue"/>.</summary>
public static class PlanCodes
{
    public const string DependencyMissing = "dependency_missing";
    public const string DependencyCycle = "dependency_cycle";
    public const string TooLarge = "too_large";
    public const string ScopeReserved = "scope_reserved";
    public const string NoTasks = "no_tasks";
    public const string ProofShellOperator = "proof_shell_operator";
    public const string ProofInvalid = "proof_invalid";
    public const string ProofTooComplex = "proof_too_complex";
    public const string ProofDenied = "proof_denied";
    public const string ProofShellWrapper = "proof_shell_wrapper";

    /// <summary>M3-22a: a <c>setup_inputs</c> entry that is not a plain relative file path inside the project.</summary>
    public const string SetupInputInvalid = "setup_input_invalid";

    /// <summary>M3-22a: <c>setup_inputs</c> without any <c>setup</c> command.</summary>
    public const string SetupInputsWithoutSetup = "setup_inputs_without_setup";

    // Warnings (never block: RPL-030/031, DLV-091).
    public const string ScopeCite = "scope_cite";
    public const string Uncovered = "criterion_uncovered";
    public const string UnknownCover = "unknown_cover";
}

/// <summary>
/// M2-05 plan checks. Pure: parsed spec and tasks in, ordered ids plus coded errors and warnings out. A task file that
/// failed to parse is an error with its parse code. Proof entries go through <see cref="ProofEntryCheck"/>, the same
/// checks the proof runner enforces, so plan approval and the runner agree (M2-06/M2-22).
/// </summary>
public static class PlanCheck
{
    /// <summary>RPL-018: 6 or more counted criteria make a task too large.</summary>
    public const int MaxCriteria = 5;

    /// <summary>RPL-018: a criterion longer than this many words counts as more than one.</summary>
    public const int WordsPerCriterion = 60;

    /// <summary>Top-level folders no scope may cover: the app's state and Git's.</summary>
    private static readonly string[] Reserved = [DeliveryPaths.FolderName, ".git"];

    public static PlanReport Run(SpecDocument spec, TaskSet tasks)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(tasks);
        var errors = tasks.Problems.Select(p => new PlanIssue(p.Error.Code, $"{p.FileName}: {p.Error.Detail}")).ToList();
        var warnings = new List<PlanIssue>();
        if (tasks.Tasks.Count == 0 && tasks.Problems.Count == 0)
            errors.Add(new(PlanCodes.NoTasks, "the plan has no task"));
        var (order, graph) = PlanOrder.Compute(tasks.Tasks);
        errors.AddRange(graph);
        foreach (var task in tasks.Tasks.OrderBy(t => t.Id, Comparer<string>.Create(PlanOrder.CompareIds)))
        {
            var counted = task.Criteria.Sum(CountCriterion);
            if (counted > MaxCriteria)
                errors.Add(new(PlanCodes.TooLarge, $"{task.Id} has {counted} counted criteria; split it (RPL-018)", task.Id));
            foreach (var glob in task.Scope.Where(CoversReserved))
                errors.Add(new(PlanCodes.ScopeReserved, $"{task.Id} scope `{glob}` covers `.kodemancer/` or `.git/`", task.Id));
            errors.AddRange(task.Proof.Select(p => ProofEntry(task.Id, p)).OfType<PlanIssue>());
            errors.AddRange(SetupIssues(task));
            warnings.AddRange(ScopeCites(task));
            var known = spec.GlobalCriteria.Select(g => g.Ref).ToHashSet(StringComparer.Ordinal);
            warnings.AddRange(task.Covers.Where(c => !known.Contains(c))
                .Select(c => new PlanIssue(PlanCodes.UnknownCover, $"{task.Id} covers unknown criterion {c} (DLV-091)", task.Id)));
        }
        var covered = tasks.Tasks.SelectMany(t => t.Covers).ToHashSet(StringComparer.Ordinal);
        warnings.AddRange(spec.GlobalCriteria.Where(g => !covered.Contains(g.Ref))
            .Select(g => new PlanIssue(PlanCodes.Uncovered, $"global criterion {g.Ref} is covered by no task (DLV-091)")));
        return new PlanReport(errors.Count == 0 ? order : [], errors, warnings);
    }

    /// <summary>RPL-018: one per criterion, one more for every started block of <see cref="WordsPerCriterion"/> words past the first.</summary>
    public static int CountCriterion(string criterion)
    {
        var words = criterion.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return Math.Max(1, (words + WordsPerCriterion - 1) / WordsPerCriterion);
    }

    /// <summary>The first error of one proof entry, in the proof runner's order, or null (M2-06 <c>Prepare</c>).</summary>
    public static PlanIssue? ProofEntry(string taskId, string entry) => CommandEntry(taskId, entry, "proof");

    /// <summary>
    /// M3-22a: the setup commands run through the proof runner, so each entry passes the same checks as a proof entry (one
    /// command, no shell operator, no denial, no inline shell code); each <c>setup_inputs</c> entry is a plain relative file path
    /// inside the project, never in <c>.kodemancer/</c> or <c>.git/</c>, and inputs need a setup to belong to.
    /// </summary>
    public static IEnumerable<PlanIssue> SetupIssues(TaskDocument task)
    {
        ArgumentNullException.ThrowIfNull(task);
        foreach (var issue in task.Setup.Select(s => CommandEntry(task.Id, s, "setup")).OfType<PlanIssue>())
            yield return issue;
        if (task.Setup.Count == 0 && task.SetupInputs.Count > 0)
            yield return new(PlanCodes.SetupInputsWithoutSetup, $"{task.Id} lists setup_inputs but no setup command", task.Id);
        foreach (var input in task.SetupInputs.Where(i => SetupInputProblem(i) is not null))
            yield return new(PlanCodes.SetupInputInvalid, $"{task.Id} setup input `{input}`: {SetupInputProblem(input)}", task.Id);
    }

    /// <summary>Null when <paramref name="input"/> is a plain relative file path inside the project; otherwise why not.</summary>
    public static string? SetupInputProblem(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var p = input.Replace('\\', '/');
        if (p.Length == 0 || p.Any(char.IsControl) || p.IndexOfAny(['*', '?', '[', ']']) >= 0)
            return "it must be one file path, not a glob";
        if (p.StartsWith('/') || p.StartsWith('~') || (p.Length >= 2 && p[1] == ':'))
            return "it must be relative to the project folder";
        if (p.Split('/').Any(s => s == ".."))
            return "it must not leave the project folder (`..`)";
        return CoversReserved(p) ? "it is in `.kodemancer/` or `.git/`" : null;
    }

    private static PlanIssue? CommandEntry(string taskId, string entry, string kind)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (ProofEntryCheck.ShellOperator(entry) is { } op)
            return new(PlanCodes.ProofShellOperator, $"{taskId} {kind} `{entry}` uses the shell operator `{op}`; one entry is one command", taskId);
        var tokenized = CommandTokenizer.Tokenize(entry);
        if (!tokenized.TryGetValue(out var tokens))
            return new(PlanCodes.ProofInvalid, $"{taskId} {kind} `{entry}`: {tokenized.Error}", taskId);
        if (ProofEntryCheck.TooComplex(tokens) is { } complex)
            return new(PlanCodes.ProofTooComplex, $"{taskId} {kind} `{entry}`: {complex}", taskId);
        if (ProofEntryCheck.DeniedCommand(tokens) is { } denied)
            return new(PlanCodes.ProofDenied, $"{taskId} {kind} `{entry}`: {denied}", taskId);
        return ProofEntryCheck.ShellWrapper(tokens) is { } wrapper
            ? new(PlanCodes.ProofShellWrapper, $"{taskId} {kind} `{entry}`: {wrapper}", taskId)
            : null;
    }

    /// <summary>
    /// A scope glob covers a reserved folder when any segment that is not purely <c>*</c>/<c>**</c> matches it as a glob
    /// (<c>*.git</c>, <c>*kodemancer</c> included, N-01). <c>**</c> and <c>*</c> alone are read as
    /// "the project's files": the write gate never lets them reach either folder, so only a glob naming one is refused.
    /// </summary>
    public static bool CoversReserved(string glob)
    {
        ArgumentNullException.ThrowIfNull(glob);
        var g = glob.Replace('\\', '/');
        while (g.StartsWith("./", StringComparison.Ordinal))
            g = g[2..];
        var segments = g.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return false;
        // Folder segments match as globs; the last one may name a file (`*.*`), so only a literal reserved name counts.
        return segments[..^1].Where(s => s.Any(c => c != '*')).Any(s => Reserved.Any(r => Permissions.GlobPattern.IsMatch(s, r, ignoreCase: true)))
            || Reserved.Contains(segments[^1], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// RPL-030 scope check with RPL-031 path tokens: an objective or criterion citing a path no scope glob matches is a
    /// warning, never an error. A token is a path only when it ends in <c>/</c> or has a short lowercase extension; URLs,
    /// globs, package coordinates and MIME types (no extension) never count.
    /// </summary>
    public static IEnumerable<PlanIssue> ScopeCites(TaskDocument task)
    {
        ArgumentNullException.ThrowIfNull(task);
        var cited = new[] { task.Objective }.Concat(task.Criteria).SelectMany(PathTokens).Distinct(StringComparer.Ordinal);
        foreach (var path in cited)
        {
            var probe = path.EndsWith('/') ? path + "x" : path;
            if (!task.Scope.Any(s => Glob.IsMatch(s, probe, ignoreCase: OperatingSystem.IsWindows())))
                yield return new(PlanCodes.ScopeCite, $"{task.Id} cites `{path}`, outside its scope (RPL-030)", task.Id);
        }
    }

    private static IEnumerable<string> PathTokens(string text)
    {
        foreach (var raw in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = raw.Trim('`', '"', '\'', '(', ')', '[', ']', ',', ';', ':', '!', '?').TrimEnd('.').Replace('\\', '/');
            while (t.StartsWith("./", StringComparison.Ordinal))
                t = t[2..];
            if (t.Length == 0 || t.Contains("://", StringComparison.Ordinal) || t.IndexOfAny(['*', '?', '@', ':', '<', '>', '{', '=']) >= 0)
                continue;
            if (t.EndsWith('/') ? t.Length > 1 : HasExtension(t) && !IsProductName(t))
                yield return t;
        }
    }

    /// <summary>
    /// M3-25: a bare word that names a tool or library (`Node.js`, `Vue.js`, `socket.io`), not a file. Without a slash, a
    /// well-known library name or a capitalized <c>Name.js</c> is a product; bare files such as <c>Program.cs</c> or
    /// <c>README.md</c> and any path with a folder still count.
    /// </summary>
    private static bool IsProductName(string token) =>
        !token.Contains('/', StringComparison.Ordinal)
        && (ProductNames.Contains(token) || (char.IsAsciiLetterUpper(token[0]) && token.EndsWith(".js", StringComparison.Ordinal)));

    private static readonly HashSet<string> ProductNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "node.js", "vue.js", "next.js", "nuxt.js", "nest.js", "express.js", "react.js", "three.js", "d3.js", "chart.js",
        "ember.js", "backbone.js", "alpine.js", "solid.js", "svelte.js", "deno.js", "bun.js", "socket.io",
    };

    private static bool HasExtension(string token)
    {
        var name = token[(token.LastIndexOf('/') + 1)..];
        var dot = name.LastIndexOf('.');
        if (dot <= 0 || dot == name.Length - 1)
            return false;
        var ext = name[(dot + 1)..];
        return ext.Length <= 5 && ext.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c)) && ext.Any(char.IsAsciiLetterLower);
    }
}
