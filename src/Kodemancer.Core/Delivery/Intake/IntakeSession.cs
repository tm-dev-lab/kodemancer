using System.Text;
using System.Text.Json;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Delivery.Intake;

/// <summary>The five plain steps of gap2/Intake's progress, in order, derived from tool activity (never from model text).</summary>
public enum IntakeStep
{
    ListFiles,
    FindBuild,
    ReadNotes,
    ReadCode,
    Write,
    Done,
}

/// <summary>Where the analysis is: the step under way and the money spent so far.</summary>
public sealed record IntakeProgress(IntakeStep Step, decimal Usd);

/// <summary>
/// One analysis: the whole repository or one part (<see cref="Focus"/>, a top folder), under <see cref="CapUsd"/> when the
/// person set a limit (M3-35: none by default). With
/// <see cref="Change"/> it rewrites the current profile with the change the human asked for (owner Q4: only through chat).
/// </summary>
public sealed record IntakeRequest(string RepoRoot)
{
    public string? Focus { get; init; }

    public string? Change { get; init; }

    public decimal? CapUsd { get; init; }
}

public enum IntakeEnd
{
    Written,
    Stopped,
    LimitReached,
    Failed,
}

public sealed record IntakeOutcome(IntakeEnd End, string Code, string? Detail)
{
    public ProjectProfile? Profile { get; init; }

    public UsdCost Cost { get; init; } = UsdCost.Zero;

    /// <summary>Review F-03: false when the model has no price, so <see cref="Cost"/> is not what was spent.</summary>
    public bool Priced { get; init; } = true;
}

public sealed record IntakeOptions
{
    public int? MaxSteps { get; init; }

    public Action<IntakeProgress>? OnProgress { get; init; }

    public Action<LoopEvent>? OnEvent { get; init; }

    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.UtcNow;
}

/// <summary>
/// M3-23: the project analysis. One agent loop on the Deep tier with read-only tools (<c>read_file</c>, <c>list_dir</c>,
/// <c>search</c>) and <see cref="WriteProfileTool"/>, its only write (<c>.kodemancer/project.md</c>); no <c>run_command</c>,
/// no file writes (principle 1: the registry is the rule). The cap is the loop's budget; spend goes to
/// <see cref="DeliveryPaths.IntakeSpendFile"/>. A stopped or capped analysis keeps the list of what it read for the next.
/// </summary>
public sealed class IntakeSession(Func<Tier, Result<ResolvedModel, BindingError>> resolve, IntakeOptions? options = null)
{
    private readonly IntakeOptions _options = options ?? new();

    /// <summary>The tools of an analysis (a test holds that nothing here runs commands or edits files).</summary>
    public static ITool[] Tools(WriteProfileTool write) => [new ReadFileTool(), new ListDirTool(), new SearchTool(), write];

    public async Task<IntakeOutcome> RunAsync(IntakeRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var started = _options.Clock();
        var root = Path.GetFullPath(request.RepoRoot);
        var paths = new DeliveryPaths(root);
        var prepared = Prepare(root, request);
        if (!prepared.TryGetValue(out var survey))
            return prepared.Error;
        Report(IntakeStep.FindBuild, 0m);
        var scan = AgentNotes.Scan(root, request.Focus); // review F-02: a note leading outside the repository is skipped and named
        var notes = scan.Notes;
        var stopped = IntakeMemory.Load(paths);
        var current = request.Change is null ? null : ReadCurrent(paths);
        var resolved = resolve(ModelConfig.DefaultTier(AgentFunction.Plan)); // Deep, as the planner (RPL-012)
        if (!resolved.TryGetValue(out var model))
            return Fail(PlannerCodes.PlannerUnavailable, $"{resolved.Error.Code}: {resolved.Error.Subject}");
        var ignore = paths.EnsureGitIgnore(); // the spend log and the memory land in the ignored state folder
        if (!ignore.IsSuccess)
            return Fail(ignore.Error.Code, ignore.Error.Detail);
        var opening = new List<ChatMessage>
        {
            ChatMessage.System(IntakePrompt.Text),
            ChatMessage.User(IntakePrompt.Opening(new DirectoryInfo(root).Name, survey, request.Focus, notes, AgentNotes.Contents(root, notes),
                stopped, request.Change, current, scan.Skipped, redact: Redact)), // redacted piece by piece (review F-01)
        };
        var applied = model.Apply(new AgentLoopOptions
        {
            Role = AgentRole.Architect,
            Model = model.Model,
            MaxSteps = _options.MaxSteps,
            Budget = model.Pricing is null || request.CapUsd is not { } cap ? null : new RunBudget(MaxUsd: cap), // no limit or unpriced: the step limit bounds it (M3-27, M3-35)
            SessionId = "intake",
            CacheKey = PromptCacheKey.For(root, "intake", opening),
            OnEvent = _options.OnEvent,
        });
        if (!applied.TryGetValue(out var loopOptions))
            return Fail(PlannerCodes.PlannerUnavailable, $"{applied.Error.Code}: {applied.Error.Subject}");
        decimal spent = 0m;
        var step = IntakeStep.FindBuild;
        var spending = new SpendingBackend(model.Backend, paths.IntakeSpendFile, usage => new SpendEntry(_options.Clock(), "project", null, "intake",
            model.ConnectionId, model.Model, usage.PromptTokens, usage.CompletionTokens, loopOptions.Pricer?.Invoke(usage).Amount ?? 0m),
            e =>
            {
                spent += e.Usd;
                Report(step, spent);
            });
        var known = notes.SelectMany(n => n.Files.Append(n.Path)).ToHashSet(StringComparer.Ordinal);
        var write = new WriteProfileTool(paths, known, content => Facts(content, survey, request.Focus, notes, started, spent) with { Priced = model.Pricing is not null });
        var read = new List<string>(stopped);
        void Ran(string? path)
        {
            if (path is not null && !read.Contains(path, StringComparer.Ordinal))
                read.Add(path);
            if (step != IntakeStep.FindBuild)
                return;
            Report(IntakeStep.ReadNotes, spent); // the notes came with the opening: read once the first call ran
            step = IntakeStep.ReadCode;
            Report(step, spent);
        }
        var observed = Tools(write).Select(t => t is WriteProfileTool
            ? new ObservedTool(t, _ => { }, () => Report(step = IntakeStep.Write, spent))
            : new ObservedTool(t, Ran, () => { })).ToList<ITool>();
        var loop = await new AgentLoop(spending, new ToolRegistry(observed), ToolContext.ForWorkspace(root), loopOptions)
            .RunAsync(opening, ct).ConfigureAwait(false);
        return End(paths, loop, write, read, spending) with { Priced = model.Pricing is not null };
    }

    private IntakeOutcome End(DeliveryPaths paths, AgentLoopResult loop, WriteProfileTool write, List<string> read, SpendingBackend spending)
    {
        if (write.Latest is { } profile)
        {
            IntakeMemory.Clear(paths);
            Report(IntakeStep.Done, loop.Cost.Amount);
            return new IntakeOutcome(IntakeEnd.Written, "written", spending.Error?.ToString()) { Profile = profile, Cost = loop.Cost };
        }
        var kept = IntakeMemory.Save(paths, read);
        var detail = kept is null ? null : $"what was read is not kept: {kept}";
        return loop.Outcome switch
        {
            LoopOutcome.Cancelled => new IntakeOutcome(IntakeEnd.Stopped, IntakeCodes.Stopped, detail) { Cost = loop.Cost },
            LoopOutcome.BudgetExceeded => new IntakeOutcome(IntakeEnd.LimitReached, IntakeCodes.LimitReached, detail) { Cost = loop.Cost },
            LoopOutcome.ProviderFailed f => new IntakeOutcome(IntakeEnd.Failed, PlannerCodes.PlannerUnavailable, f.Error.ToString()) { Cost = loop.Cost },
            LoopOutcome.Final or LoopOutcome.Exhausted => new IntakeOutcome(IntakeEnd.Failed, IntakeCodes.ProfileNotWritten,
                "the analysis ended without writing the profile") { Cost = loop.Cost },
            _ => new IntakeOutcome(IntakeEnd.Failed, IntakeCodes.Failed, loop.Outcome.StopCode) { Cost = loop.Cost },
        };
    }

    /// <summary>The repository at HEAD (no commit: nothing to read) and the part, which must be one of its top folders.</summary>
    private static Result<RepoSurvey, IntakeOutcome> Prepare(string root, IntakeRequest request)
    {
        var opened = GitRepository.Open(root);
        if (!opened.TryGetValue(out var git))
            return Fail(GitCodes.NotARepository, opened.Error.ToString());
        using (git)
        {
            if (git.IsHeadUnborn() is { IsSuccess: true, Value: true })
                return Fail(GitHealthCodes.NoCommits, "this repository has no commits yet; commit the code first");
            var survey = RepoSurvey.Read(git);
            if (!survey.TryGetValue(out var s))
                return Fail(survey.Error.Code, survey.Error.Detail);
            if (request.Focus is { } focus && s.Parts.All(p => !string.Equals(p.Folder, focus.Trim('/'), StringComparison.Ordinal)))
                return Fail(IntakeCodes.FocusInvalid, $"`{focus}` is not a top folder of this repository");
            return s;
        }
    }

    private ProjectProfile Facts(ProfileContent c, RepoSurvey survey, string? focus, IReadOnlyList<AgentNote> found, DateTimeOffset started, decimal spent)
    {
        // Every notes file found is listed as read, described or not (gap2/IntakeEdges D).
        var notes = found.Select(n => c.Notes.FirstOrDefault(x => x.Path == n.Path) ?? new ProfileNote(n.Path, ""))
            .Concat(c.Notes.Where(x => found.All(n => n.Path != x.Path))).DistinctBy(n => n.Path, StringComparer.Ordinal).ToList();
        var now = _options.Clock();
        return new ProjectProfile
        {
            AnalyzedCommit = survey.Head,
            AnalyzedAt = now,
            Files = survey.FilesIn(focus),
            Focus = focus?.Trim('/'),
            Seconds = (int)Math.Max(0, (now - started).TotalSeconds),
            Usd = spent,
            WhatItIs = c.WhatItIs,
            Layout = c.Layout,
            Steps = c.Steps,
            BuildNotes = c.BuildNotes,
            Conventions = c.Conventions,
            Commands = c.Commands,
            Notes = notes,
            Question = c.Question,
        };
    }

    private static string? ReadCurrent(DeliveryPaths paths)
    {
        var read = AtomicFile.Read(paths.ProfileFile);
        return read.TryGetValue(out var file) && file.Exists ? Encoding.UTF8.GetString(file.Bytes) : null;
    }

    private void Report(IntakeStep step, decimal usd) => _options.OnProgress?.Invoke(new IntakeProgress(step, usd));

    private static IntakeOutcome Fail(string code, string detail) => new(IntakeEnd.Failed, code, detail);

    private static string Redact(string text) => Proof.ProofRunner.RedactOrWithhold(SecretRedactor.Redact, text);
}

/// <summary>A tool that tells the session it ran (the progress steps) and which path it was given, then runs the tool itself.</summary>
internal sealed class ObservedTool(ITool inner, Action<string?> ran, Action before) : ITool
{
    public string Name => inner.Name;

    public ToolDefinition Definition => inner.Definition;

    public bool IsReadOnly => inner.IsReadOnly;

    public async Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        before();
        var output = await inner.ExecuteAsync(args, ctx, ct).ConfigureAwait(false);
        ran(args.ValueKind == JsonValueKind.Object && args.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null);
        return output;
    }
}
