using System.Globalization;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-22j (gap5/WhoIsWorkingNarrow): the live block's form, chosen by the card's measured width, never the window's: 200 px and
/// wider, 140 to 199 px (the 1440 window's default), 110 to 139 px (the owner's "role and model"), under 110 px (the role only).
/// </summary>
public enum WorkingForm
{
    Wide,
    Default,
    Narrow,
    Smallest,
}

/// <summary>The block's three lines in one form: the first in two parts (the role semibold, then " · Haiku 5.5"), the second muted or not.</summary>
public sealed record WorkingLines(string Role, string? RoleRest, string? Second, bool SecondMuted, string? Third);

/// <summary>A flyout row: "Model", "Haiku 5.5", "high effort · Standard kind of work". Narrator reads label, value and sub.</summary>
public sealed record WorkingRow(string Label, string Value, string? Sub, bool Mono = false)
{
    public bool HasSub => Sub is not null;

    public string Name => ShellText.Join(new[] { Label, Value, Sub }.OfType<string>());
}

/// <summary>An earlier step in the flyout's live box: "10:44" (mono) and "Changed the code".</summary>
public sealed record EarlierStep(string Time, string Words)
{
    public string Name => Time + " " + Words;
}

/// <summary>
/// M3-22j (gap5/BoardWhoIsWorking): who is working on a card, as drawn. The block is one button on every width; its Narrator name is
/// always whole (<see cref="Name"/>). The flyout ("Building now", the Decided alone style) is in the same record so it updates in
/// place while open (the step, and "for 6 s" and "so far" once a second).
/// </summary>
public sealed record WorkingBlock(WorkingRole Role, string RoleWord, string? Model, string? Effort, string? KnowHow, string Step)
{
    /// <summary>"Building · Haiku 5.5" (the role alone without a model; Testing: "Testing · run by Kodemancer").</summary>
    public string Tooltip => ShellText.Join(new[] { RoleWord, Model ?? (Role == WorkingRole.Testing ? BoardText.RunByKodemancer : null) }.OfType<string>());

    /// <summary>"Building with Haiku 5.5, high effort. Running the checkout test. Show who is working".</summary>
    public string Name => Role == WorkingRole.Testing
        ? BoardText.WorkingName(RoleWord + ", " + BoardText.RunByKodemancer, null, null, Step)
        : BoardText.WorkingName(RoleWord, Model, Effort, Step);

    public string FlyoutTitle => BoardText.RoleNow(RoleWord);

    /// <summary>"Task 4 · Checkout with an order number and lower stock".</summary>
    public string Task { get; init; } = string.Empty;

    /// <summary>"for 6 s" after the current step; null without a live step (no event seen).</summary>
    public string? StepFor { get; init; }

    /// <summary>The three steps before the current one, newest first.</summary>
    public IReadOnlyList<EarlierStep> Earlier { get; init; } = [];

    /// <summary>Who, Extra know-how (only with skills), Model (not for Testing), Try, Spent so far.</summary>
    public IReadOnlyList<WorkingRow> Rows { get; init; } = [];

    /// <summary>The task's log folder ("Open the log"); it may not exist yet.</summary>
    public string? LogFolder { get; init; }

    public bool HasEarlier => Earlier.Count > 0;

    public bool HasStepFor => StepFor is not null;

    /// <summary>"· for 6 s", drawn muted after the step in the flyout's live box; null without a live step.</summary>
    public string? StepForTail => StepFor is null ? null : "· " + StepFor;

    /// <summary>The live box's line for Narrator: "Running the checkout test, for 6 s".</summary>
    public string StepName => StepFor is null ? Step : Step + ", " + StepFor;

    /// <summary>The form for a card of this measured width (px).</summary>
    public static WorkingForm FormFor(double width) => width >= 200 ? WorkingForm.Wide : width >= 140 ? WorkingForm.Default
        : width >= 110 ? WorkingForm.Narrow : WorkingForm.Smallest;

    /// <summary>Under 140 px the card's top row keeps only the spend (the try is in the tooltip and the flyout) and Decided alone shows its mark and count.</summary>
    public static bool Compact(double width) => width < 140;

    /// <summary>The lines of <paramref name="form"/>.</summary>
    public WorkingLines Lines(WorkingForm form)
    {
        var testing = Role == WorkingRole.Testing;
        var model = testing ? BoardText.RunByKodemancer : Model;
        return form switch
        {
            WorkingForm.Wide => new(RoleWord, model is null ? null : " · " + model,
                testing ? null : Join(Effort, KnowHow), true, Step),
            WorkingForm.Default => new(RoleWord, null, testing ? model : Join(Model, ShortEffort), false, Step),
            WorkingForm.Narrow => new(RoleWord, null, model, false, null),
            _ => new(RoleWord, null, null, false, null),
        };
    }

    /// <summary>"high" (the effort word alone, after the model on the default form).</summary>
    public string? ShortEffort { get; init; }

    /// <summary>Equal when every shown word is equal (a tick that changed nothing redraws nothing).</summary>
    public string Signature => string.Join('|', new[] { Name, Tooltip, KnowHow, StepFor, Task, LogFolder }.Select(s => s ?? "")
        .Concat(Earlier.Select(e => e.Name)).Concat(Rows.Select(r => r.Name)));

    private static string? Join(string? a, string? b) => (a, b) switch
    {
        (null, null) => null,
        (null, _) => b,
        (_, null) => a,
        _ => a + " · " + b,
    };
}

/// <summary>M3-22j: who is working on a card, from the state (the phase, the last attempt) and the live session when one was seen. Pure.</summary>
public static class WorkingDisplay
{
    /// <summary>The role the task's phase gives: building, the app's proof, or the review; null when none works on it now.</summary>
    public static WorkingRole? RoleOf(TaskPhase? phase) => phase switch
    {
        TaskPhase.Executing => WorkingRole.Builder,
        TaskPhase.Proving => WorkingRole.Testing,
        TaskPhase.Reviewing => WorkingRole.Reviewer,
        _ => null,
    };

    /// <param name="live">The task's live session; used only when its role is the phase's (an old one is never shown).</param>
    /// <param name="spend">The card's spend as drawn ("$0.31").</param>
    /// <param name="unpriced">The session's model has no price, so its spend reads $0.</param>
    public static WorkingBlock? For(TaskCard card, LiveSession? live, string? spend, bool unpriced, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (RoleOf(card.Phase) is not { } role)
            return null;
        zone ??= TimeZoneInfo.Local;
        // Only the phase's role, and (builder and reviewer) only the card's try: a session of an earlier try is never shown
        // (review N3: a run the command line resumed raises no events).
        live = live?.Role == role && (role == WorkingRole.Testing || card.Attempt <= 0 || live.Attempt == card.Attempt) ? live : null;
        var builder = role == WorkingRole.Builder;
        // Without live events (a reopen, a run the command line holds) only the state is shown: the builder's model from its try.
        var model = live is not null ? live.ModelName ?? live.Model : builder ? card.ModelName ?? card.Model : null;
        var effort = live is not null ? live.Effort : builder ? card.Effort : null;
        var skills = live?.Skills ?? [];
        var knowHow = skills.Count > 0 && role != WorkingRole.Testing ? string.Join(", ", skills) : null;
        var current = live?.Current;
        // Review F-01: no event, no step: every role says "Working on the code" (Proving starts before the proof runs: the setup
        // before it may reinstall packages), never a guessed one.
        var step = current is null ? BoardText.WorkingOnTheCode : Words(current, role, card.ProofName, done: false);
        var roleWord = role switch
        {
            WorkingRole.Builder => BoardText.RoleBuilding,
            WorkingRole.Testing => BoardText.RoleTesting,
            _ => BoardText.RoleReviewing,
        };
        return new WorkingBlock(role, roleWord, role == WorkingRole.Testing ? null : model, BoardText.EffortWords(effort), knowHow, step)
        {
            ShortEffort = effort is null ? null : Settings.ModelsText.EffortName(effort),
            Task = card.Number > 0 ? AutonomyText.TaskOf(card.Number, card.Title) : card.Title,
            StepFor = current is null ? null : BoardText.ForHowLong(now - current.At),
            Earlier = live?.Earlier(3).Select(s => new EarlierStep(Time(s.At, zone), Words(s, role, card.ProofName, done: true))).ToList() ?? [],
            Rows = Rows(card, live, role, model, effort, knowHow, spend, unpriced, now, zone),
            LogFolder = card.LogFolder,
        };
    }

    private static List<WorkingRow> Rows(TaskCard card, LiveSession? live, WorkingRole role, string? model, Core.Models.Effort? effort,
        string? knowHow, string? spend, bool unpriced, DateTimeOffset now, TimeZoneInfo zone)
    {
        var rows = new List<WorkingRow>
        {
            role switch
            {
                WorkingRole.Builder => new(BoardText.WhoLabel, BoardText.TheBuilder, BoardText.TheBuilderDoes),
                WorkingRole.Reviewer => new(BoardText.WhoLabel, BoardText.TheReviewer, BoardText.TheReviewerDoes),
                _ => new(BoardText.WhoLabel, BoardText.KodemancerItself, BoardText.KodemancerItselfDoes),
            },
        };
        if (knowHow is not null)
            rows.Add(new(ConversationText.ExtraKnowHow, knowHow, null));
        if (role != WorkingRole.Testing && model is not null)
        {
            var tier = live is not null ? live.Tier : role == WorkingRole.Builder && card.Tier is { } t ? TierPolicy.ModelTier(t) : null;
            var sub = ShellText.Join(new[] { BoardText.EffortWords(effort), tier is { } k ? BoardText.KindOfWork(k) : null }.OfType<string>());
            rows.Add(new(BoardText.ModelLabel, model, sub.Length == 0 ? null : sub));
        }
        var attempt = card.Attempt > 0 ? card.Attempt : live?.Attempt ?? 0;
        if (attempt > 0)
        {
            var started = card.AttemptStartedAt ?? live?.StartedAt;
            rows.Add(new(BoardText.TryLabel, BoardText.Try(attempt), started is { } at ? BoardText.StartedSoFar(Time(at, zone), now - at) : null));
        }
        // Never an estimate: the figure the spend log recorded, as the card shows it (M3-27: an unpriced model says so).
        if (spend is not null)
            rows.Add(new(BoardText.SpentSoFar, spend, unpriced ? BoardText.NoPriceForModel : BoardText.OnThisTask, Mono: true));
        return rows;
    }

    private static string Words(LiveStep step, WorkingRole role, string? proof, bool done) =>
        step.IsStart ? BoardText.StartedFrom(role == WorkingRole.Reviewer ? Core.Delivery.Events.SessionRole.Reviewer : Core.Delivery.Events.SessionRole.Builder, done)
        : BoardText.Step(step.Kind, proof, done);

    private static string Time(DateTimeOffset at, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(at, zone).ToString("HH:mm", CultureInfo.InvariantCulture);
}
