using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Intake;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Intake;

namespace Kodemancer.Presentation.Tests.Intake;

/// <summary>
/// M3-23 test seam: the offer is the scenes' (read from the repository with a fixed price list, never a model), optionally
/// changed; each run is recorded and ends when the test says so, after the progress it was given.
/// </summary>
internal sealed class FakeIntake(string script = ScriptedIntake.Hold) : IIntake
{
    private readonly ScriptedIntake _scripted = new(script);
    private TaskCompletionSource<IntakeRunResult> _end = NewEnd();

    public Func<IntakeOffer, IntakeOffer> Change { get; set; } = o => o;

    public List<IntakeRun> Runs { get; } = [];

    public int Reads { get; private set; }

    public IReadOnlyList<IntakeProgress> Progress { get; set; } = [];

    /// <summary>Writes the profile when the run ends as written (what the analysis would have written).</summary>
    public ProjectProfile? Writes { get; set; }

    public InMemoryPolicyStore Store { get; } = new(CommandPolicy.Empty);

    public async Task<Result<IntakeOffer, PresentationError>> ReadAsync(string root)
    {
        Reads++;
        var read = await _scripted.ReadAsync(root).ConfigureAwait(false);
        return read.TryGetValue(out var offer) ? Result.Ok<IntakeOffer, PresentationError>(Change(offer)) : read;
    }

    public async Task<IntakeRunResult> RunAsync(IntakeRun run, Action<IntakeProgress> progress, CancellationToken ct)
    {
        Runs.Add(run);
        foreach (var p in Progress)
            progress(p);
        var end = _end;
        using (ct.Register(() => end.TrySetResult(new IntakeRunResult(IntakeEnd.Stopped, IntakeCodes.Stopped, null, 0.41m))))
        {
            var result = await end.Task.ConfigureAwait(false);
            _end = NewEnd();
            if (result.End == IntakeEnd.Written && Writes is { } profile)
            {
                var paths = new DeliveryPaths(run.Root);
                Directory.CreateDirectory(paths.Root);
                File.WriteAllText(paths.ProfileFile, profile.Render());
            }
            return result;
        }
    }

    public void End(IntakeEnd end, string code = "", decimal usd = 0.84m) => _end.TrySetResult(new IntakeRunResult(end, code, null, usd));

    /// <summary>Ends the run with exactly this result (review F-03: unknown spend, an unpriced model).</summary>
    public void End(IntakeRunResult result) => _end.TrySetResult(result);

    public Task<RebuildReport> RebuildAsync(string root, DateTimeOffset now) => _scripted.RebuildAsync(root, now);

    public IPolicyStore Commands(string root) => Store;

    private static TaskCompletionSource<IntakeRunResult> NewEnd() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The profile the result page shows in the tests (the mockup's, with its question and four commands plus one refused).</summary>
    public static ProjectProfile Profile(params string[] commands) => new()
    {
        AnalyzedCommit = new string('a', 40),
        AnalyzedAt = new DateTimeOffset(2026, 12, 10, 14, 0, 0, TimeSpan.Zero),
        Files = 22,
        Seconds = 190,
        Usd = 0.84m,
        WhatItIs = "A web app for small businesses to send invoices and track payments.",
        Steps = [new ProfileStep("Install", "yarn install --frozen-lockfile"), new ProfileStep("Run the tests", "yarn test")],
        BuildNotes = "The database tests need Docker running on this PC.",
        Conventions = "Uses yarn, never npm.",
        Commands = commands.Length > 0 ? commands : ["yarn install --frozen-lockfile", "yarn test", "yarn lint", "git status"],
        Notes = [new ProfileNote("AGENTS.md", "overview and tests"), new ProfileNote("CLAUDE.md", "code style")],
        Question = new ProfileQuestion("Your notes say the project uses yarn, but there is also a file that npm creates. Which one should the AI use?",
            ["yarn, as the notes say", "npm"], 0),
    };
}
